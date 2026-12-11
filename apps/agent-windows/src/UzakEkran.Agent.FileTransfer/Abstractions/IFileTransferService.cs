using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.FileTransfer.Models;

namespace UzakEkran.Agent.FileTransfer.Abstractions;

/// <summary>
/// Interface for file transfer service
/// </summary>
public interface IFileTransferService
{
    /// <summary>
    /// Starts a file upload (panel -> agent)
    /// </summary>
    Task<FileTransferSession> StartUploadAsync(FileTransferRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a file download (agent -> panel)
    /// </summary>
    Task<FileTransferSession> StartDownloadAsync(FileTransferRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resumes an interrupted transfer
    /// </summary>
    Task<FileTransferSession> ResumeTransferAsync(string transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses an active transfer
    /// </summary>
    Task<bool> PauseTransferAsync(string transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancels a transfer
    /// </summary>
    Task<bool> CancelTransferAsync(string transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the status of a transfer
    /// </summary>
    Task<FileTransferSession?> GetTransferAsync(string transferId);

    /// <summary>
    /// Gets all active transfers
    /// </summary>
    Task<IReadOnlyList<FileTransferSession>> GetActiveTransfersAsync();

    /// <summary>
    /// Gets transfer history
    /// </summary>
    Task<IReadOnlyList<FileTransferSession>> GetHistoryAsync(int limit = 100);

    /// <summary>
    /// Lists remote directory contents
    /// </summary>
    Task<DirectoryListingResponse> ListDirectoryAsync(DirectoryListingRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Performs a file operation (delete, rename, move, copy, mkdir)
    /// </summary>
    Task<FileOperationResponse> ExecuteOperationAsync(FileOperationRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a file info
    /// </summary>
    Task<FileTransferMetadata?> GetFileInfoAsync(string peerId, string remotePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Event fired when transfer progress updates
    /// </summary>
    event Action<FileTransferProgress>? ProgressChanged;

    /// <summary>
    /// Event fired when transfer completes
    /// </summary>
    event Action<FileTransferSession>? TransferCompleted;

    /// <summary>
    /// Event fired when transfer fails
    /// </summary>
    event Action<FileTransferSession>? TransferFailed;

    /// <summary>
    /// Event fired when directory listing is received
    /// </summary>
    event Action<DirectoryListingResponse>? DirectoryListed;

    /// <summary>
    /// Cleans up completed/failed transfers older than specified hours
    /// </summary>
    Task<int> CleanupAsync(int olderThanHours = 24);

    /// <summary>
    /// Validates a file path for security
    /// </summary>
    bool ValidatePath(string path, bool allowDirectoryTraversal = false);
}

/// <summary>
/// Interface for file transfer protocol handler
/// </summary>
public interface IFileTransferProtocol
{
    /// <summary>
    /// Message types for file transfer
    /// </summary>
    byte FileStart { get; }
    byte FileChunk { get; }
    byte FileEnd { get; }
    byte FileRequest { get; }
    byte FileAck { get; }
    byte FileResume { get; }
    byte FileResumeResponse { get; }
    byte DirectoryList { get; }
    byte DirectoryListResponse { get; }
    byte FileOperation { get; }
    byte FileOperationResponse { get; }
    byte FileInfo { get; }
    byte FileInfoResponse { get; }
    byte ChunkRequest { get; }
    byte ChunkResponse { get; }
    byte Error { get; }

    /// <summary>
    /// Creates a FileStart message
    /// </summary>
    byte[] CreateFileStart(string fileName, long fileSize, string? checksum = null, string? resumeToken = null, bool encrypted = false, string? encryptionKeyId = null, Dictionary<string, string>? metadata = null);

    /// <summary>
    /// Creates a FileChunk message
    /// </summary>
    byte[] CreateFileChunk(long offset, ReadOnlySpan<byte> data, int chunkIndex, int totalChunks);

    /// <summary>
    /// Creates a FileEnd message
    /// </summary>
    byte[] CreateFileEnd(string checksum, bool success, string? error = null);

    /// <summary>
    /// Creates a FileRequest message
    /// </summary>
    byte[] CreateFileRequest(string remotePath, long offset = 0, long? length = null);

    /// <summary>
    /// Creates a FileAck message
    /// </summary>
    byte[] CreateFileAck(long acknowledgedOffset, int chunkIndex);

    /// <summary>
    /// Creates a FileResume message
    /// </summary>
    byte[] CreateFileResume(string transferId, long offset, string resumeToken);

    /// <summary>
    /// Creates a FileResumeResponse message
    /// </summary>
    byte[] CreateFileResumeResponse(string transferId, bool accepted, long offset, string? newResumeToken = null, string? error = null);

    /// <summary>
    /// Creates a DirectoryList message
    /// </summary>
    byte[] CreateDirectoryList(string requestId, string remotePath, bool includeHidden, bool recursive, string? filter);

    /// <summary>
    /// Creates a DirectoryListResponse message
    /// </summary>
    byte[] CreateDirectoryListResponse(string requestId, string remotePath, List<DirectoryEntry> entries, string? error = null);

    /// <summary>
    /// Creates a FileOperation message
    /// </summary>
    byte[] CreateFileOperation(string requestId, FileOperationType type, string sourcePath, string? destinationPath, bool overwrite, bool recursive);

    /// <summary>
    /// Creates a FileOperationResponse message
    /// </summary>
    byte[] CreateFileOperationResponse(string requestId, bool success, object? result = null, string? error = null);

    /// <summary>
    /// Creates a FileInfo message
    /// </summary>
    byte[] CreateFileInfo(string requestId, string remotePath);

    /// <summary>
    /// Creates a FileInfoResponse message
    /// </summary>
    byte[] CreateFileInfoResponse(string requestId, FileTransferMetadata? metadata, string? error = null);

    /// <summary>
    /// Creates a ChunkRequest message (for resume)
    /// </summary>
    byte[] CreateChunkRequest(string transferId, int startChunk, int endChunk);

    /// <summary>
    /// Creates a ChunkResponse message
    /// </summary>
    byte[] CreateChunkResponse(string transferId, int chunkIndex, ReadOnlySpan<byte> data, bool isLast);

    /// <summary>
    /// Creates an Error message
    /// </summary>
    byte[] CreateError(string code, string message, string? transferId = null);

    /// <summary>
    /// Parses a FileStart message
    /// </summary>
    (string FileName, long FileSize, string? Checksum, string? ResumeToken, bool Encrypted, string? EncryptionKeyId, Dictionary<string, string> Metadata) ParseFileStart(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileChunk message
    /// </summary>
    (long Offset, ReadOnlyMemory<byte> Data, int ChunkIndex, int TotalChunks) ParseFileChunk(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileEnd message
    /// </summary>
    (string Checksum, bool Success, string? Error) ParseFileEnd(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileRequest message
    /// </summary>
    (string RemotePath, long Offset, long? Length) ParseFileRequest(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileAck message
    /// </summary>
    (long AcknowledgedOffset, int ChunkIndex) ParseFileAck(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileResume message
    /// </summary>
    (string TransferId, long Offset, string ResumeToken) ParseFileResume(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileResumeResponse message
    /// </summary>
    (string TransferId, bool Accepted, long Offset, string? NewResumeToken, string? Error) ParseFileResumeResponse(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a DirectoryList message
    /// </summary>
    (string RequestId, string RemotePath, bool IncludeHidden, bool Recursive, string? Filter) ParseDirectoryList(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a DirectoryListResponse message
    /// </summary>
    (string RequestId, string RemotePath, List<DirectoryEntry> Entries, string? Error) ParseDirectoryListResponse(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileOperation message
    /// </summary>
    (string RequestId, FileOperationType Type, string SourcePath, string? DestinationPath, bool Overwrite, bool Recursive) ParseFileOperation(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileOperationResponse message
    /// </summary>
    (string RequestId, bool Success, object? Result, string? Error) ParseFileOperationResponse(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileInfo message
    /// </summary>
    (string RequestId, string RemotePath) ParseFileInfo(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a FileInfoResponse message
    /// </summary>
    (string RequestId, FileTransferMetadata? Metadata, string? Error) ParseFileInfoResponse(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a ChunkRequest message
    /// </summary>
    (string TransferId, int StartChunk, int EndChunk) ParseChunkRequest(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses a ChunkResponse message
    /// </summary>
    (string TransferId, int ChunkIndex, ReadOnlyMemory<byte> Data, bool IsLast) ParseChunkResponse(ReadOnlySpan<byte> payload);

    /// <summary>
    /// Parses an Error message
    /// </summary>
    (string Code, string Message, string? TransferId) ParseError(ReadOnlySpan<byte> payload);
}

/// <summary>
/// Interface for file transfer transport
/// </summary>
public interface IFileTransferTransport
{
    /// <summary>
    /// Sends file transfer data to the remote peer
    /// </summary>
    void Send(string peerId, byte[] data);

    /// <summary>
    /// Sends file transfer data to the remote peer (async)
    /// </summary>
    Task SendAsync(string peerId, byte[] data, CancellationToken cancellationToken = default);

    /// <summary>
    /// Event fired when data is received from a peer
    /// </summary>
    event Action<string, byte[]>? DataReceived;

    /// <summary>
    /// Gets the maximum chunk size for this transport
    /// </summary>
    int MaxChunkSize { get; }
}

/// <summary>
/// Interface for checksum calculation
/// </summary>
public interface IChecksumCalculator
{
    /// <summary>
    /// Algorithm name
    /// </summary>
    string AlgorithmName { get; }

    /// <summary>
    /// Calculates checksum for a file
    /// </summary>
    Task<string> CalculateAsync(Stream stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calculates checksum for a byte array
    /// </summary>
    string Calculate(ReadOnlySpan<byte> data);

    /// <summary>
    /// Calculates checksum incrementally
    /// </summary>
    IChecksumContext CreateContext();
}

/// <summary>
/// Context for incremental checksum calculation
/// </summary>
public interface IChecksumContext : IDisposable
{
    /// <summary>
    /// Updates the checksum with new data
    /// </summary>
    void Update(ReadOnlySpan<byte> data);

    /// <summary>
    /// Gets the final checksum
    /// </summary>
    string Finalize();
}