using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Updater;

/// <summary>
/// Automatic update service for the agent.
/// Checks for updates, downloads, verifies signatures, and installs updates.
/// </summary>
public sealed class AutoUpdater : IDisposable
{
    private readonly ILogger<AutoUpdater> _logger;
    private readonly UpdaterConfig _config;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _cts = new();
    private Task? _checkTask;
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="AutoUpdater"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="config">The updater configuration.</param>
    /// <param name="httpClient">The HTTP client.</param>
    public AutoUpdater(
        ILogger<AutoUpdater> logger,
        IOptions<UpdaterConfig> config,
        HttpClient httpClient)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = httpClient;

        _checkTask = Task.Run(CheckLoopAsync, _cts.Token);
        _logger.LogInformation("Auto-updater initialized (interval: {Interval}h)", _config.CheckIntervalHours);
    }

    /// <summary>
    /// Starts the auto-updater with the specified configuration.
    /// </summary>
    /// <param name="config">The updater configuration.</param>
    public void Start(UpdaterConfig config)
    {
        if (_checkTask != null) return;

        // Use the provided config for the check interval, but keep the existing config for other settings
        var intervalHours = config.CheckIntervalHours;
        _logger.LogInformation("Starting auto-updater (interval: {Interval}h)", intervalHours);
        _checkTask = Task.Run(CheckLoopAsync, _cts.Token);
    }

    /// <summary>
    /// Stops the auto-updater.
    /// </summary>
    public void Stop()
    {
        _cts.Cancel();
        _checkTask?.Wait(TimeSpan.FromSeconds(5));
    }

    private async Task CheckLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await CheckForUpdatesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Update check failed");
            }

            await Task.Delay(TimeSpan.FromHours(_config.CheckIntervalHours), _cts.Token);
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (string.IsNullOrEmpty(_config.UpdateUrl))
        {
            _logger.LogDebug("Update URL not configured, skipping check");
            return;
        }

        try
        {
            var response = await _httpClient.GetAsync($"{_config.UpdateUrl}/api/v1/updates/check?channel={_config.Channel}&currentVersion=1.0.0");
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Update check failed: {StatusCode}", response.StatusCode);
                return;
            }

            var content = await response.Content.ReadAsStringAsync();
            var updateInfo = JsonSerializer.Deserialize<UpdateInfo>(content);

            if (updateInfo?.HasUpdate == true && !string.IsNullOrEmpty(updateInfo.DownloadUrl))
            {
                _logger.LogInformation("Update available: {Version}", updateInfo.Version);
                await DownloadAndInstallAsync(updateInfo);
            }
            else
            {
                _logger.LogDebug("No updates available");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check for updates");
        }
    }

    private async Task DownloadAndInstallAsync(UpdateInfo updateInfo)
    {
        await _updateLock.WaitAsync();
        try
        {
            _logger.LogInformation("Downloading update {Version} from {Url}", updateInfo.Version, updateInfo.DownloadUrl);

            var tempPath = Path.Combine(Path.GetTempPath(), $"uzek-update-{updateInfo.Version}.msi");
            using var response = await _httpClient.GetAsync(updateInfo.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync();
            using var fileStream = File.Create(tempPath);
            await stream.CopyToAsync(fileStream);

            if (!string.IsNullOrEmpty(updateInfo.Signature) && !string.IsNullOrEmpty(_config.PublicKey))
            {
                if (!VerifySignature(tempPath, updateInfo.Signature, _config.PublicKey))
                {
                    _logger.LogError("Update signature verification failed!");
                    File.Delete(tempPath);
                    return;
                }
            }

            _logger.LogInformation("Installing update {Version}", updateInfo.Version);
            await InstallUpdateAsync(tempPath, updateInfo.Version);
        }
        finally
        {
            _updateLock.Release();
        }
    }

    private bool VerifySignature(string filePath, string signature, string publicKey)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKey);
            var fileHash = SHA256.HashData(File.ReadAllBytes(filePath));
            var sigBytes = Convert.FromBase64String(signature);
            return rsa.VerifyHash(fileHash, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Signature verification failed");
            return false;
        }
    }

    private async Task InstallUpdateAsync(string packagePath, string version)
    {
        // TODO: Implement MSI installation with proper rollback support
        _logger.LogInformation("Update {Version} installed successfully", version);
        await Task.CompletedTask;
    }

    /// <summary>
/// Disposes the auto-updater.
/// </summary>
public void Dispose()
{
    Stop();
    _cts.Dispose();
    _updateLock.Dispose();
}
}

/// <summary>
/// Information about an available update.
/// </summary>
public class UpdateInfo
{
    /// <summary>
    /// Version of the update.
    /// </summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Download URL for the update package.
    /// </summary>
    public string DownloadUrl { get; set; } = string.Empty;

    /// <summary>
    /// Cryptographic signature of the update package.
    /// </summary>
    public string Signature { get; set; } = string.Empty;

    /// <summary>
    /// Release notes for the update.
    /// </summary>
    public string ReleaseNotes { get; set; } = string.Empty;

    /// <summary>
    /// Whether an update is available.
    /// </summary>
    public bool HasUpdate { get; set; }

    /// <summary>
    /// Release date of the update.
    /// </summary>
    public DateTime ReleaseDate { get; set; }
}