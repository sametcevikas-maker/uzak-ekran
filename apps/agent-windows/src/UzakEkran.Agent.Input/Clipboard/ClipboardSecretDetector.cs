namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Recognizes clipboard content that its source application marked as sensitive.
/// </summary>
/// <remarks>
/// Password managers on Windows mark copied passwords with registered clipboard
/// formats instead of a separate API. The formats checked here are the ones
/// Microsoft documents for clipboard history and cloud clipboard
/// (ExcludeClipboardContentFromMonitorProcessing, CanIncludeInClipboardHistory,
/// CanUploadToCloudClipboard) and the older "Clipboard Viewer Ignore" convention
/// that KeePass and clipboard managers use. Whether a given password manager sets
/// them depends on that application and its settings.
/// </remarks>
public static class ClipboardSecretDetector
{
    /// <summary>Its presence alone means "do not monitor or sync this content".</summary>
    public const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>Legacy marker used by KeePass and clipboard viewers.</summary>
    public const string ViewerIgnore = "Clipboard Viewer Ignore";

    /// <summary>DWORD 0 means "keep out of clipboard history".</summary>
    public const string CanIncludeInHistory = "CanIncludeInClipboardHistory";

    /// <summary>DWORD 0 means "do not upload to the cloud clipboard".</summary>
    public const string CanUploadToCloud = "CanUploadToCloudClipboard";

    /// <summary>
    /// Returns true when the clipboard holds content marked as sensitive.
    /// </summary>
    /// <param name="formatNames">Names of the registered formats currently on the clipboard.</param>
    /// <param name="readFormat">Reads the bytes of a named format, or null if unavailable.</param>
    public static bool IsSecret(IEnumerable<string> formatNames, Func<string, byte[]?> readFormat)
    {
        var names = new HashSet<string>(formatNames, StringComparer.OrdinalIgnoreCase);
        if (names.Contains(ExcludeFromMonitor) || names.Contains(ViewerIgnore)) return true;

        return IsZeroDword(names, CanIncludeInHistory, readFormat)
            || IsZeroDword(names, CanUploadToCloud, readFormat);
    }

    private static bool IsZeroDword(HashSet<string> names, string name, Func<string, byte[]?> read)
    {
        if (!names.Contains(name)) return false;
        var data = read(name);
        return data != null && data.Length >= 4 && BitConverter.ToUInt32(data, 0) == 0;
    }
}
