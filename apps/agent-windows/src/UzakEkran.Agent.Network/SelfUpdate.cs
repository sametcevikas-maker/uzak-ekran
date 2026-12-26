using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace UzakEkran.Agent.Network;

/// <summary>Tells the control plane which version runs here and whether the panel can update it.</summary>
public sealed record AgentInfo(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("updatable")] bool Updatable,
    [property: JsonPropertyName("reason")] string Reason)
{
    [JsonPropertyName("type")]
    public string Type => "agent-info";
}

/// <summary>How an update the panel asked for went.</summary>
public sealed record UpdateStatus(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("message")] string Message)
{
    [JsonPropertyName("type")]
    public string Type => "update-status";
}

/// <summary>
/// The agent's side of updating itself from the panel (docs/adr/008). The agent only writes the
/// wanted version number and starts the "UzakEkran Guncelle" task; guncelle.ps1 downloads,
/// verifies, installs and, if the new agent does not connect, rolls back. Where to download
/// from is fixed in that script: nothing the server sends can change it.
/// </summary>
public sealed class SelfUpdate
{
    public const string TaskName = "UzakEkran Guncelle";

    private static readonly Regex VersionPattern = new(@"^1\.0\.([1-9][0-9]{0,4})$", RegexOptions.CultureInvariant);

    private readonly string _installDir;
    private readonly int _build;
    private readonly string _reason;
    private readonly Func<bool> _startTask;
    private readonly object _lock = new();

    public SelfUpdate()
        : this(
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory,
            BuildNumber(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion),
            IsElevated(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UzakEkran"),
            StartUpdaterTask)
    {
    }

    public SelfUpdate(string installDir, int build, bool elevated, string expectedDir, Func<bool> startTask)
    {
        _installDir = installDir.TrimEnd('\\', '/');
        _build = build;
        _startTask = startTask;
        // The task runs the script installed in Program Files: an agent started from elsewhere
        // would ask for an update of another copy than the one running.
        if (!string.Equals(_installDir, expectedDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            _reason = "not_installed";
        }
        else if (!elevated)
        {
            _reason = "not_elevated";
        }
        else if (!File.Exists(Path.Combine(_installDir, "guncelle.ps1")) || !Directory.Exists(Folder))
        {
            _reason = "no_updater";
        }
        else
        {
            _reason = string.Empty;
        }
    }

    public string Version => $"1.0.{_build}";

    private string Folder => Path.Combine(_installDir, "guncelleme");

    public AgentInfo Info() => new(Version, _reason.Length == 0, _reason);

    /// <summary>N of "1.0.N" or "1.0.N+commit"; 0 for a package built without a number.</summary>
    public static int BuildNumber(string? informationalVersion)
    {
        var text = (informationalVersion ?? string.Empty).Split('+')[0];
        var match = VersionPattern.Match(text);
        return match.Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    /// <summary>Starts an update to <paramref name="version"/>, newer than the running one only.</summary>
    public UpdateStatus Request(string? version)
    {
        var match = VersionPattern.Match(version ?? string.Empty);
        if (!match.Success)
        {
            return new UpdateStatus("refused", string.Empty, "bad_version");
        }
        if (_reason.Length > 0)
        {
            return new UpdateStatus("refused", version!, _reason);
        }
        if (int.Parse(match.Groups[1].Value) <= _build)
        {
            return new UpdateStatus("refused", version!, "not_newer");
        }
        try
        {
            lock (_lock)
            {
                WriteJson("istek.json", new
                {
                    id = Guid.NewGuid().ToString("N"),
                    version,
                    time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                });
                return _startTask()
                    ? new UpdateStatus("started", version!, string.Empty)
                    : new UpdateStatus("refused", version!, "no_updater");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new UpdateStatus("refused", version!, ex.Message);
        }
    }

    /// <summary>
    /// The new agent reached the server: guncelle.ps1 waits for this and otherwise puts the
    /// previous version back.
    /// </summary>
    public void MarkHealthy()
    {
        if (_reason.Length > 0)
        {
            return;
        }
        try
        {
            WriteJson("saglik.json", new { version = Version, pid = Environment.ProcessId });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read by guncelle.ps1 at the same moment: the next message writes it.
        }
    }

    /// <summary>What guncelle.ps1 last reported, or null.</summary>
    public UpdateStatus? LastResult()
    {
        try
        {
            var path = Path.Combine(Folder, "sonuc.json");
            if (_reason.Length > 0 || !File.Exists(path))
            {
                return null;
            }
            using var json = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF'));
            string Text(string name) =>
                json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? string.Empty
                    : string.Empty;
            var state = Text("state") switch
            {
                "tamam" => "done",
                "geri-alindi" => "rolled_back",
                "hata" => "failed",
                _ => null,
            };
            return state == null ? null : new UpdateStatus(state, Text("version"), Text("message"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void WriteJson(string name, object value)
    {
        var path = Path.Combine(Folder, name);
        var temp = path + ".ajan";
        File.WriteAllText(temp, JsonSerializer.Serialize(value), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool StartUpdaterTask()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), $"/run /tn \"{TaskName}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start);
        return process != null && process.WaitForExit(30_000) && process.ExitCode == 0;
    }
}
