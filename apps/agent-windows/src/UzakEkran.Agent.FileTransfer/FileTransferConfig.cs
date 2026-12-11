namespace UzakEkran.Agent.FileTransfer;

/// <summary>Settings for file transfer, bound from Agent:FileTransfer.</summary>
public sealed class FileTransferConfig
{
    /// <summary>Accept files sent from the panel.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Folder for received files. Empty means "Downloads\Uzak Ekran" in the profile
    /// of the user the agent runs as.
    /// </summary>
    public string IncomingDirectory { get; set; } = string.Empty;

    /// <summary>Let the panel list folders on this machine.</summary>
    public bool AllowBrowse { get; set; } = true;

    /// <summary>Let the panel download files from this machine.</summary>
    public bool AllowDownload { get; set; } = true;

    /// <summary>
    /// Folders the panel may list and download from. Empty means every local drive.
    /// Network (UNC) and device paths are never allowed.
    /// </summary>
    public List<string> AllowedRoots { get; set; } = new();

    /// <summary>Largest file accepted from the panel, in bytes; 0 for no limit.</summary>
    public long MaxIncomingBytes { get; set; }

    /// <summary>File bytes per data-channel message.</summary>
    public int ChunkSize { get; set; } = 16 * 1024;

    /// <summary>Most unacknowledged bytes in flight when sending.</summary>
    public int WindowBytes { get; set; } = 1024 * 1024;

    /// <summary>Acknowledge received data at least this often, in bytes.</summary>
    public int AckEveryBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// Add "Send to → Uzak Ekran paneline gönder" and a right-click verb in Explorer
    /// for the signed-in user when the agent starts interactively (roadmap 4.3).
    /// </summary>
    public bool ShellIntegration { get; set; } = true;

    /// <summary>Most entries returned for one folder.</summary>
    public int MaxListEntries { get; set; } = 5000;

    /// <summary>The incoming folder with the default applied.</summary>
    public string ResolveIncomingDirectory() =>
        string.IsNullOrWhiteSpace(IncomingDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Uzak Ekran")
            : Environment.ExpandEnvironmentVariables(IncomingDirectory);
}
