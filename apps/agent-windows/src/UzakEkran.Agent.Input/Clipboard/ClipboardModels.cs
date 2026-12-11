namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>MIME types carried by the clipboard sync protocol.</summary>
public static class ClipboardMime
{
    /// <summary>UTF-8 plain text.</summary>
    public const string Text = "text/plain";

    /// <summary>UTF-8 HTML fragment (no CF_HTML header).</summary>
    public const string Html = "text/html";

    /// <summary>Rich Text Format bytes.</summary>
    public const string Rtf = "text/rtf";

    /// <summary>PNG image bytes.</summary>
    public const string Png = "image/png";

    /// <summary>
    /// Files copied in Explorer: UTF-8 RFC 2483 list of file:/// URIs, one per line.
    /// Sent so the panel can offer them for download; never written back.
    /// </summary>
    public const string FileList = "text/uri-list";
}

/// <summary>One representation of the clipboard content.</summary>
/// <param name="Mime">MIME type, one of <see cref="ClipboardMime"/>.</param>
/// <param name="Data">Raw bytes of this representation.</param>
public sealed record ClipboardFormatData(string Mime, byte[] Data);

/// <summary>Clipboard content read from or written to a machine.</summary>
public sealed class ClipboardSnapshot
{
    /// <summary>Representations of the same content, richest first.</summary>
    public List<ClipboardFormatData> Formats { get; } = new();

    /// <summary>
    /// True when the source application marked the content as sensitive
    /// (a password manager, for example).
    /// </summary>
    public bool IsSecret { get; set; }

    /// <summary>True when no representation is present.</summary>
    public bool IsEmpty => Formats.Count == 0;

    /// <summary>Returns the representation with the given MIME type, if any.</summary>
    public ClipboardFormatData? Get(string mime) =>
        Formats.FirstOrDefault(f => string.Equals(f.Mime, mime, StringComparison.OrdinalIgnoreCase));

    /// <summary>Total byte size of all representations.</summary>
    public long TotalBytes => Formats.Sum(f => (long)f.Data.Length);
}

/// <summary>A clipboard snapshot with the sync metadata that travels with it.</summary>
public sealed class ClipboardEnvelope
{
    /// <summary>Random id of the machine or browser tab that copied the content.</summary>
    public string Origin { get; set; } = string.Empty;

    /// <summary>Per-origin sequence number; increases with every copy.</summary>
    public long Sequence { get; set; }

    /// <summary>The content.</summary>
    public ClipboardSnapshot Snapshot { get; set; } = new();
}

/// <summary>Settings for clipboard sync, bound from Agent:Clipboard.</summary>
public sealed class ClipboardSyncConfig
{
    /// <summary>Send local copies to connected peers and apply theirs.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Also sync content that a password manager marked as sensitive.
    /// Off by default: such content stays on this machine.
    /// </summary>
    public bool SyncSecrets { get; set; }

    /// <summary>Sync images (sent as PNG).</summary>
    public bool IncludeImages { get; set; } = true;

    /// <summary>Announce files copied in Explorer so the panel can download them (Faz 4).</summary>
    public bool IncludeFiles { get; set; } = true;

    /// <summary>Sync HTML and RTF alongside plain text.</summary>
    public bool IncludeRichText { get; set; } = true;

    /// <summary>Largest clipboard payload sent or accepted, in bytes.</summary>
    public int MaxPayloadBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Data-channel message size used when splitting large payloads.</summary>
    public int ChunkSize { get; set; } = 16 * 1024;

    /// <summary>Wait this long after a clipboard change before reading it, in milliseconds.</summary>
    public int DebounceMs { get; set; } = 150;
}
