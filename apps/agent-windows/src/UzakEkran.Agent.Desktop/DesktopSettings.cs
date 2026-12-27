using System.Text.Json;

namespace UzakEkran.Agent.Desktop;

/// <summary>What the window remembers for this Windows user.</summary>
internal sealed class DesktopSettings
{
    public string PanelUrl { get; set; } = "";
    public bool StartWithWindows { get; set; } = true;
    /// <summary>Colours of the page the last time, for the moment before it loads.</summary>
    public bool Dark { get; set; } = true;
    /// <summary>Once told that closing the window leaves it running.</summary>
    public bool TrayExplained { get; set; }
    /// <summary>The program runs. Still set at the start if it was stopped from outside, by an update for example.</summary>
    public bool Running { get; set; }
    /// <summary>The window was open, not only the icon.</summary>
    public bool Open { get; set; }
    public int[]? Bounds { get; set; }
    public bool Maximized { get; set; }

    private string _path = "";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UzakEkran");

    public static DesktopSettings Load(string path)
    {
        DesktopSettings? settings = null;
        try
        {
            settings = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // The first start, or a file that was cut off: begin again.
        }
        settings ??= new DesktopSettings();
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var next = _path + ".yeni";
            File.WriteAllText(next, JsonSerializer.Serialize(this));
            File.Move(next, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not worth stopping a call for: the next change tries again.
        }
    }

    /// <summary>The control plane that kur.ps1 noted beside the program; "" if it did not.</summary>
    public static string InstalledServer(string programFolder)
    {
        try
        {
            using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(programFolder, "pencere.json")));
            return file.RootElement.GetProperty("ControlPlaneUrl").GetString() ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "";
        }
    }
}
