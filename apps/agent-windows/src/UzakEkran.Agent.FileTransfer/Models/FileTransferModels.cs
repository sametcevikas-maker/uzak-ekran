using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.FileTransfer.Models;

/// <summary>
/// File transfer configuration
/// </summary>
public class FileTransferConfig
{
    /// <summary>
    /// Whether file transfer is enabled
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Maximum file size in bytes (0 = unlimited)
    /// </summary>
    public long MaxFileSize { get; set; } = 0;

    /// <summary>
    /// Chunk size for streaming (default: 1MB)
    /// </summary>
    public int ChunkSize { get; set; } = 1024 * 1024;

    /// <summary>
    /// Temporary directory for incoming transfers
    /// </summary>
    public string TempDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "UzakEkran_FileTransfers");

    /// <summary>
    /// Default download directory for completed transfers
    /// </summary>
    public string DownloadDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\Downloads\UzakEkran";

    /// <summary>
    /// Enable resume capability
    /// </summary>
    public bool EnableResume { get; set; } = true;

    /// <summary>
    /// Enable BLAKE3 checksum verification
    /// </summary>
    public bool EnableChecksum { get; set; } = true;

    /// <summary>
    /// Enable encryption at rest (age/rage)
    /// </summary>
    public bool EnableEncryption { get; set; } = false;

    /// <summary>
    /// Cleanup temporary files after completion (hours)
    /// </summary>
    public int CleanupAfterHours { get; set; } = 24;

    /// <summary>
    /// Maximum concurrent transfers
    /// </summary>
    public int MaxConcurrentTransfers { get; set; } = 4;

    /// <summary>
    /// Buffer size for file I/O
    /// </summary>
    public int BufferSize { get; set; } = 64 * 1024;

    /// <summary>
    /// Transfer timeout in seconds
    /// </summary>
    public int TransferTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Allowed file extensions (empty = all)
    /// </summary>
    public List<string> AllowedExtensions { get; set; } = new();

    /// <summary>
    /// Blocked file extensions
    /// </summary>
    public List<string> BlockedExtensions { get; set; } = new() { ".exe", ".bat", ".cmd", ".scr", ".msi", ".ps1", ".vbs", ".jar" };
}

/// <summary>
/// File transfer direction
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransferDirection
{
    /// <summary>
    /// Upload: panel -> agent
    /// </summary>
    Upload,

    /// <summary>
    /// Download: agent -> panel
    /// </summary>
    Download
}

/// <summary>
/// File transfer status
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransferStatus
{
    /// <summary>
    /// Waiting to start
    /// </summary>
    Pending,

    /// <summary>
    /// Initializing (handshake)
    /// </summary>
    Initializing,

    /// <summary>
    /// Actively transferring
    /// </summary>
    Transferring,

    /// <summary>
    /// Paused by user
    /// </summary>
    Paused,

    /// <summary>
    /// Completed successfully
    /// </summary>
    Completed,

    /// <summary>
    /// Failed with error
    /// </summary>
    Failed,

    /// <summary>
    /// Cancelled by user
    /// </summary>
    Cancelled,

    /// <summary>
    /// Waiting for resume
    /// </summary>
    WaitingForResume
}

/// <summary>
/// File transfer metadata
/// </summary>
public class FileTransferMetadata
{
    /// <summary>
    /// Unique transfer ID
    /// </summary>
    public string TransferId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Original file name
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// File size in bytes
    /// </summary>
    public long FileSize { get; set; }

    /// <summary>
    /// File MIME type
    /// </summary>
    public string MimeType { get; set; } = string.Empty;

    /// <summary>
    /// File extension
    /// </summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>
    /// BLAKE3 checksum of the file
    /// </summary>
    public string? Checksum { get; set; }

    /// <summary>
    /// Creation timestamp (UTC)
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Last modified timestamp (UTC)
    /// </summary>
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Custom metadata
    /// </summary>
    public Dictionary<string, string> CustomMetadata { get; set; } = new();
}

/// <summary>
/// File transfer session state
/// </summary>
public class FileTransferSession
{
    /// <summary>
    /// Transfer ID
    /// </summary>
    public string TransferId { get; set; } = string.Empty;

    /// <summary>
    /// Peer computer ID
    /// </summary>
    public string PeerId { get; set; } = string.Empty;

    /// <summary>
    /// Transfer direction
    /// </summary>
    public TransferDirection Direction { get; set; }

    /// <summary>
    /// Current status
    /// </summary>
    public TransferStatus Status { get; set; } = TransferStatus.Pending;

    /// <summary>
    /// File metadata
    /// </summary>
    public FileTransferMetadata Metadata { get; set; } = new();

    /// <summary>
    /// Bytes transferred so far
    /// </summary>
    public long BytesTransferred { get; set; }

    /// <summary>
    /// Current transfer speed (bytes/sec)
    /// </summary>
    public double SpeedBytesPerSecond { get; set; }

    /// <summary>
    /// Progress percentage (0-100)
    /// </summary>
    public double ProgressPercent => Metadata.FileSize > 0 ? (double)BytesTransferred / Metadata.FileSize * 100 : 0;

    /// <summary>
    /// Estimated time remaining (seconds)
    /// </summary>
    public double? EtaSeconds => SpeedBytesPerSecond > 0 && BytesTransferred < Metadata.FileSize
        ? (Metadata.FileSize - BytesTransferred) / SpeedBytesPerSecond
        : null;

    /// <summary>
    /// Creation time (UTC)
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Start time (UTC)
    /// </summary>
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Last update time (UTC)
    /// </summary>
    public DateTime LastUpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Completion time (UTC)
    /// </summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Error message if failed
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Resume token for interrupted transfers
    /// </summary>
    public string? ResumeToken { get; set; }

    /// <summary>
    /// Local file path (for completed downloads or source for uploads)
    /// </summary>
    public string? LocalPath { get; set; }

    /// <summary>
    /// Temporary file path (during transfer)
    /// </summary>
    public string? TempPath { get; set; }

    /// <summary>
    /// Checksum algorithm used
    /// </summary>
    public string ChecksumAlgorithm { get; set; } = "BLAKE3";

    /// <summary>
    /// Whether encryption is enabled
    /// </summary>
    public bool IsEncrypted { get; set; }

    /// <summary>
    /// Encryption key ID (if encrypted)
    /// </summary>
    public string? EncryptionKeyId { get; set; }

    /// <summary>
    /// Chunk size used
    /// </summary>
    public int ChunkSize { get; set; } = 1024 * 1024;

    /// <summary>
    /// Number of chunks total
    /// </summary>
    public int TotalChunks => Metadata.FileSize > 0 ? (int)Math.Ceiling((double)Metadata.FileSize / ChunkSize) : 0;

    /// <summary>
    /// Chunks received/sent
    /// </summary>
    public int ChunksTransferred { get; set; }

    /// <summary>
    /// Chunk statuses (for resume capability)
    /// </summary>
    public bool[]? ChunkStatus { get; set; }

    /// <summary>
    /// Cancellation token source
    /// </summary>
    [JsonIgnore]
    public CancellationTokenSource? CancellationTokenSource { get; set; }

    /// <summary>
    /// Updates the transfer speed based on recent progress
    /// </summary>
    public void UpdateSpeed(long newBytesTransferred, DateTime now)
    {
        var elapsed = (now - LastUpdatedAt).TotalSeconds;
        if (elapsed > 0)
        {
            var delta = newBytesTransferred - BytesTransferred;
            SpeedBytesPerSecond = delta / elapsed;
        }
        BytesTransferred = newBytesTransferred;
        LastUpdatedAt = now;
    }

    /// <summary>
    /// Marks the transfer as completed
    /// </summary>
    public void Complete()
    {
        Status = TransferStatus.Completed;
        CompletedAt = DateTime.UtcNow;
        ProgressPercent.Equals(100);
        BytesTransferred = Metadata.FileSize;
    }

    /// <summary>
    /// Marks the transfer as failed
    /// </summary>
    public void Fail(string error)
    {
        Status = TransferStatus.Failed;
        Error = error;
        CompletedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Pauses the transfer
    /// </summary>
    public void Pause()
    {
        Status = TransferStatus.Paused;
    }

    /// <summary>
    /// Resumes the transfer
    /// </summary>
    public void Resume()
    {
        Status = TransferStatus.Transferring;
        StartedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Cancels the transfer
    /// </summary>
    public void Cancel()
    {
        Status = TransferStatus.Cancelled;
        CompletedAt = DateTime.UtcNow;
        CancellationTokenSource?.Cancel();
    }
}

/// <summary>
/// File transfer request (for initiating transfers)
/// </summary>
public class FileTransferRequest
{
    /// <summary>
    /// Target peer computer ID
    /// </summary>
    public string PeerId { get; set; } = string.Empty;

    /// <summary>
    /// Local file path to upload
    /// </summary>
    public string LocalPath { get; set; } = string.Empty;

    /// <summary>
    /// Remote file name (optional, defaults to local file name)
    /// </summary>
    public string? RemoteFileName { get; set; }

    /// <summary>
    /// Remote directory path (optional)
    /// </summary>
    public string? RemoteDirectory { get; set; }

    /// <summary>
    /// Remote file path (for downloads)
    /// </summary>
    public string? RemotePath { get; set; }

    /// <summary>
    /// File size in bytes (for downloads, if known)
    /// </summary>
    public long FileSize { get; set; }

    /// <summary>
    /// Transfer direction
    /// </summary>
    public TransferDirection Direction { get; set; } = TransferDirection.Upload;

    /// <summary>
    /// Chunk size for streaming (default: 1MB)
    /// </summary>
    public int ChunkSize { get; set; } = 1024 * 1024;

    /// <summary>
    /// Maximum concurrent transfers
    /// </summary>
    public int MaxConcurrentTransfers { get; set; } = 4;

    /// <summary>
    /// Enable resume capability
    /// </summary>
    public bool EnableResume { get; set; } = true;

    /// <summary>
    /// Enable checksum verification
    /// </summary>
    public bool EnableChecksum { get; set; } = true;

    /// <summary>
    /// Enable encryption
    /// </summary>
    public bool EnableEncryption { get; set; } = false;

    /// <summary>
    /// Custom metadata
    /// </summary>
    public Dictionary<string, string> CustomMetadata { get; set; } = new();

    /// <summary>
    /// Overwrite existing file
    /// </summary>
    public bool Overwrite { get; set; } = false;
}

/// <summary>
/// File transfer progress event
/// </summary>
public class FileTransferProgress
{
    /// <summary>
    /// Transfer ID
    /// </summary>
    public string TransferId { get; set; } = string.Empty;

    /// <summary>
    /// Peer computer ID
    /// </summary>
    public string PeerId { get; set; } = string.Empty;

    /// <summary>
    /// File name
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// File size
    /// </summary>
    public long FileSize { get; set; }

    /// <summary>
    /// Bytes transferred
    /// </summary>
    public long BytesTransferred { get; set; }

    /// <summary>
    /// Progress percentage (0-100)
    /// </summary>
    public double ProgressPercent { get; set; }

    /// <summary>
    /// Transfer speed (bytes/sec)
    /// </summary>
    public double SpeedBytesPerSecond { get; set; }

    /// <summary>
    /// Estimated time remaining (seconds)
    /// </summary>
    public double? EtaSeconds { get; set; }

    /// <summary>
    /// Current status
    /// </summary>
    public TransferStatus Status { get; set; }

    /// <summary>
    /// Direction
    /// </summary>
    public TransferDirection Direction { get; set; }

    /// <summary>
    /// Error message if any
    /// </summary>
    public string? Error { get; set; }
}

/// <summary>
/// Directory listing entry
/// </summary>
public class DirectoryEntry
{
    /// <summary>
    /// Entry name
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Full path
    /// </summary>
    public string FullPath { get; set; } = string.Empty;

    /// <summary>
    /// Whether it's a directory
    /// </summary>
    public bool IsDirectory { get; set; }

    /// <summary>
    /// File size (for files)
    /// </summary>
    public long Size { get; set; }

    /// <summary>
    /// Last modified time (UTC)
    /// </summary>
    public DateTime ModifiedAt { get; set; }

    /// <summary>
    /// File extension
    /// </summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>
    /// MIME type
    /// </summary>
    public string MimeType { get; set; } = string.Empty;

    /// <summary>
    /// Permissions (Unix-style)
    /// </summary>
    public string? Permissions { get; set; }
}

/// <summary>
/// Directory listing request
/// </summary>
public class DirectoryListingRequest
{
    /// <summary>
    /// Target peer computer ID
    /// </summary>
    public string PeerId { get; set; } = string.Empty;

    /// <summary>
    /// Remote directory path
    /// </summary>
    public string RemotePath { get; set; } = string.Empty;

    /// <summary>
    /// Include hidden files
    /// </summary>
    public bool IncludeHidden { get; set; } = false;

    /// <summary>
    /// Recursive listing
    /// </summary>
    public bool Recursive { get; set; } = false;

    /// <summary>
    /// Filter pattern (glob)
    /// </summary>
    public string? Filter { get; set; }
}

/// <summary>
/// Directory listing response
/// </summary>
public class DirectoryListingResponse
{
    /// <summary>
    /// Request ID
    /// </summary>
    public string RequestId { get; set; } = string.Empty;

    /// <summary>
    /// Remote path
    /// </summary>
    public string RemotePath { get; set; } = string.Empty;

    /// <summary>
    /// Entries
    /// </summary>
    public List<DirectoryEntry> Entries { get; set; } = new();

    /// <summary>
    /// Error message if any
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Timestamp (UTC)
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// File operation request (delete, rename, mkdir, etc.)
/// </summary>
public class FileOperationRequest
{
    /// <summary>
    /// Operation type
    /// </summary>
    public FileOperationType Type { get; set; }

    /// <summary>
    /// Target peer computer ID
    /// </summary>
    public string PeerId { get; set; } = string.Empty;

    /// <summary>
    /// Source path
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Destination path (for move/copy/rename)
    /// </summary>
    public string? DestinationPath { get; set; }

    /// <summary>
    /// Overwrite existing
    /// </summary>
    public bool Overwrite { get; set; } = false;

    /// <summary>
    /// Recursive (for directories)
    /// </summary>
    public bool Recursive { get; set; } = false;
}

/// <summary>
/// File operation types
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileOperationType
{
    /// <summary>
    /// Delete file or directory
    /// </summary>
    Delete,

    /// <summary>
    /// Rename file or directory
    /// </summary>
    Rename,

    /// <summary>
    /// Move file or directory
    /// </summary>
    Move,

    /// <summary>
    /// Copy file or directory
    /// </summary>
    Copy,

    /// <summary>
    /// Create directory
    /// </summary>
    CreateDirectory,

    /// <summary>
    /// Get file info
    /// </summary>
    GetInfo
}

/// <summary>
/// File operation response
/// </summary>
public class FileOperationResponse
{
    /// <summary>
    /// Request ID
    /// </summary>
    public string RequestId { get; set; } = string.Empty;

    /// <summary>
    /// Whether operation succeeded
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Error message if failed
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Result data (varies by operation)
    /// </summary>
    public object? Result { get; set; }

    /// <summary>
    /// Timestamp (UTC)
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Default file transfer configuration
/// </summary>
public static class FileTransferDefaults
{
    public static readonly FileTransferConfig DefaultConfig = new()
    {
        Enabled = true,
        MaxFileSize = 0,
        ChunkSize = 1024 * 1024,
        TempDirectory = Path.Combine(Path.GetTempPath(), "UzakEkran_FileTransfers"),
        DownloadDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "UzakEkran"),
        EnableResume = true,
        EnableChecksum = true,
        EnableEncryption = false,
        CleanupAfterHours = 24,
        MaxConcurrentTransfers = 4,
        BufferSize = 64 * 1024,
        TransferTimeoutSeconds = 300,
        AllowedExtensions = new List<string>(),
        BlockedExtensions = new List<string> { ".exe", ".bat", ".cmd", ".scr", ".msi", ".ps1", ".vbs", ".jar" }
    };
}