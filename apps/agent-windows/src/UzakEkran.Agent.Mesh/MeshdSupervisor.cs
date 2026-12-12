using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace UzakEkran.Agent.Mesh;

/// <summary>What the supervisor is doing.</summary>
public enum MeshdState
{
    Disabled,
    Starting,
    WaitingForToken,
    Running,
    Restarting,
    Failed,
    Stopped,
}

/// <summary>
/// Runs meshd for the agent: writes its configuration and the node token into the
/// state folder, keeps the token fresh, and restarts meshd with backoff when it exits.
/// </summary>
public sealed class MeshdSupervisor : BackgroundService
{
    private readonly MeshConfig _config;
    private readonly Func<string> _controlPlaneUrl;
    private readonly IMeshTokenSource _tokens;
    private readonly IMeshdLauncher _launcher;
    private readonly ILogger<MeshdSupervisor> _logger;

    /// <summary>First restart delay (doubles up to <see cref="MaxBackoff"/>).</summary>
    internal TimeSpan InitialBackoff { get; set; } = TimeSpan.FromSeconds(1);

    internal TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How often the token file is refreshed.</summary>
    internal TimeSpan TokenRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The supervisor's state, for diagnostics.</summary>
    public MeshdState State { get; private set; } = MeshdState.Stopped;

    /// <summary>How many times meshd was started.</summary>
    public int Starts { get; private set; }

    public MeshdSupervisor(
        IOptions<MeshConfig> config,
        Func<string> controlPlaneUrl,
        IMeshTokenSource tokens,
        ILogger<MeshdSupervisor> logger,
        IMeshdLauncher? launcher = null)
    {
        _config = config.Value;
        _controlPlaneUrl = controlPlaneUrl;
        _tokens = tokens;
        _logger = logger;
        _launcher = launcher ?? new ProcessMeshdLauncher();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.Enabled)
        {
            State = MeshdState.Disabled;
            _logger.LogInformation("Mesh VPN is off (Agent:Mesh:Enabled)");
            return;
        }
        State = MeshdState.Starting;
        var controlUrl = _controlPlaneUrl();
        var meshd = _config.ResolveMeshdPath();
        if (string.IsNullOrWhiteSpace(controlUrl))
        {
            Fail("Mesh VPN needs Agent:ControlPlaneUrl");
            return;
        }
        if (!File.Exists(meshd))
        {
            Fail($"Mesh VPN: {meshd} not found (meshd.exe and wintun.dll must be next to the agent)");
            return;
        }

        string stateDir, tokenFile, configFile;
        try
        {
            stateDir = _config.ResolveStateDirectory();
            StateDirectorySecurity.Prepare(stateDir);
            tokenFile = Path.Combine(stateDir, "node.token");
            configFile = Path.Combine(stateDir, "meshd.json");
            File.WriteAllText(configFile, MeshdConfigFile.Build(_config, controlUrl, stateDir, tokenFile, Environment.MachineName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Fail($"Mesh VPN: preparing the state folder failed: {ex.Message}");
            return;
        }

        try
        {
            State = MeshdState.WaitingForToken;
            await WriteFirstTokenAsync(tokenFile, stoppingToken).ConfigureAwait(false);

            using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var refresh = RefreshTokenAsync(tokenFile, refreshCts.Token);
            try
            {
                await RunMeshdAsync(meshd, configFile, stoppingToken).ConfigureAwait(false);
            }
            finally
            {
                refreshCts.Cancel();
                try { await refresh.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        State = MeshdState.Stopped;
    }

    private void Fail(string message)
    {
        State = MeshdState.Failed;
        _logger.LogError("{Message}", message);
    }

    private async Task WriteFirstTokenAsync(string tokenFile, CancellationToken ct)
    {
        var delay = InitialBackoff;
        while (true)
        {
            var token = await GetTokenAsync(ct).ConfigureAwait(false);
            if (token != null)
            {
                TokenFile.Write(tokenFile, token);
                return;
            }
            _logger.LogWarning("Mesh VPN waits for a node token (registration with the control plane); retrying in {Delay}s", (int)delay.TotalSeconds);
            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = Next(delay);
        }
    }

    private async Task RefreshTokenAsync(string tokenFile, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TokenRefreshInterval, ct).ConfigureAwait(false);
            var token = await GetTokenAsync(ct).ConfigureAwait(false);
            if (token == null)
            {
                continue;
            }
            try
            {
                if (TokenFile.Write(tokenFile, token))
                {
                    _logger.LogDebug("Mesh VPN node token renewed");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Mesh VPN: writing the node token failed: {Message}", ex.Message);
            }
        }
    }

    private async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        try
        {
            var token = await _tokens.GetTokenAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Mesh VPN: getting a node token failed: {Message}", ex.Message);
            return null;
        }
    }

    private async Task RunMeshdAsync(string meshd, string configFile, CancellationToken ct)
    {
        var args = new List<string> { "-config", configFile };
        if (_config.Verbose)
        {
            args.Add("-v");
        }
        var delay = InitialBackoff;
        while (!ct.IsCancellationRequested)
        {
            State = MeshdState.Running;
            Starts++;
            var started = DateTime.UtcNow;
            _logger.LogInformation("Starting meshd ({Interface}, status http://{Status}/status)", _config.InterfaceName, _config.StatusAddress);
            int code;
            try
            {
                code = await _launcher.RunAsync(meshd, args, line => _logger.LogInformation("meshd: {Line}", line), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Starting meshd failed");
                code = int.MinValue;
            }
            if (ct.IsCancellationRequested)
            {
                return;
            }
            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(1))
            {
                delay = InitialBackoff;
            }
            State = MeshdState.Restarting;
            _logger.LogWarning("meshd exited (code {Code}); restarting in {Delay}s", code, delay.TotalSeconds);
            await Task.Delay(delay, ct).ConfigureAwait(false);
            delay = Next(delay);
        }
    }

    private TimeSpan Next(TimeSpan d) => TimeSpan.FromTicks(Math.Min(d.Ticks * 2, MaxBackoff.Ticks));
}
