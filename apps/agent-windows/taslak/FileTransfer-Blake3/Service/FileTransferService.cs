using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.FileTransfer.Abstractions;
using UzakEkran.Agent.FileTransfer.Models;
using UzakEkran.Agent.FileTransfer.Protocol;

namespace UzakEkran.Agent.FileTransfer.Service;

public sealed class FileTransferService : IFileTransferService
{
    private readonly IFileTransferProtocol _protocol;
    private readonly IFileTransferTransport _transport;
    private readonly IChecksumCalculator _checksum;
    private readonly ILogger<FileTransferService> _logger;

    private readonly ConcurrentDictionary<string, FileTransferSession> _activeSessions = new();
    private readonly ConcurrentDictionary<string, FileTransferSession> _completedTransfers = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<DirectoryListingResponse>> _pendingDirectoryList = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<FileOperationResponse>> _pendingFileOperation = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<FileTransferMetadata?>> _pendingFileInfo = new();

    public FileTransferService(
        IFileTransferProtocol protocol,
        IFileTransferTransport transport,
        IChecksumCalculator checksum,
        ILogger<FileTransferService> logger)
    {
        _protocol = protocol;
        _transport = transport;
        _checksum = checksum;
        _logger = logger;

        _transport.DataReceived += OnDataReceived;
    }

    public async Task<FileTransferSession> StartUploadAsync(FileTransferRequest request, CancellationToken ct = default)
    {
        var fileInfo = new FileInfo(request.LocalPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("Local file not found", request.LocalPath);

        var fileSize = fileInfo.Length;

        var tempDir = Path.Combine(Path.GetTempPath(), "UzakEkran_FileTransfers");
        Directory.CreateDirectory(tempDir);
        var tempPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + "_" + Path.GetFileName(request.LocalPath));

        string? checksum = null;
        if (request.EnableChecksum)
        {
            using var fs = File.OpenRead(request.LocalPath);
            checksum = await _checksum.CalculateAsync(fs, ct);
        }

        var resumeToken = Guid.NewGuid().ToString("N");
        var chunkSize = request.ChunkSize > 0 ? request.ChunkSize : 1024 * 1024;

        var session = new FileTransferSession
        {
            TransferId = Guid.NewGuid().ToString("N"),
            PeerId = request.PeerId,
            Direction = TransferDirection.Upload,
            Metadata = new FileTransferMetadata
            {
                FileName = Path.GetFileName(request.LocalPath),
                FileSize = fileSize,
                Checksum = checksum,
                CreatedAt = DateTime.UtcNow,
            },
            LocalPath = request.LocalPath,
            TempPath = tempPath,
            ResumeToken = resumeToken,
            ChunkSize = chunkSize
        };

        var fileStartData = _protocol.CreateFileStart(
            session.Metadata.FileName,
            session.Metadata.FileSize,
            session.Metadata.Checksum,
            session.ResumeToken,
            false,
            null,
            request.CustomMetadata
        );
        await _transport.SendAsync(session.PeerId, fileStartData, ct);

        session.Status = TransferStatus.Transferring;
        session.BytesTransferred = 0;
        session.LastUpdatedAt = DateTime.UtcNow;
        _activeSessions[session.TransferId] = session;

        _ = Task.Run(async () =>
        {
            try
            {
                await SendChunksAsync(session, ct);
                session.Complete();
                _logger.LogInformation("Upload completed: {TransferId} ({FileName}, {Size} bytes)", session.TransferId, session.Metadata.FileName, session.Metadata.FileSize);
                TransferCompleted?.Invoke(session);
            }
            catch (Exception ex)
            {
                session.Fail(ex.Message);
                _logger.LogError(ex, "Upload failed: {TransferId}", session.TransferId);
                TransferFailed?.Invoke(session);
            }
            finally
            {
                _activeSessions.TryRemove(session.TransferId, out _);
                _completedTransfers[session.TransferId] = session;
            }
        }, ct);

        return session;
    }

    private async Task SendChunksAsync(FileTransferSession session, CancellationToken ct)
    {
        using var fs = File.OpenRead(session.LocalPath);
        var buffer = ArrayPool<byte>.Shared.Rent(session.ChunkSize);
        int bytesRead;
        long totalChunks = (long)Math.Ceiling((double)session.Metadata.FileSize / session.ChunkSize);

        while ((bytesRead = await fs.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
        {
            ct.ThrowIfCancellationRequested();

            var offset = session.BytesTransferred;
            var chunkIndex = (int)(offset / session.ChunkSize);

            var chunkData = _protocol.CreateFileChunk(offset, buffer.AsSpan(0, bytesRead), chunkIndex, (int)totalChunks);
            await _transport.SendAsync(session.PeerId, chunkData, ct);

            var ackData = _protocol.CreateFileAck(offset + bytesRead, chunkIndex);
            await _transport.SendAsync(session.PeerId, ackData, ct);

            session.BytesTransferred += bytesRead;
            session.LastUpdatedAt = DateTime.UtcNow;

            ProgressChanged?.Invoke(new FileTransferProgress
            {
                TransferId = session.TransferId,
                PeerId = session.PeerId,
                FileName = session.Metadata.FileName,
                FileSize = session.Metadata.FileSize,
                BytesTransferred = session.BytesTransferred,
                ProgressPercent = session.ProgressPercent,
                SpeedBytesPerSecond = session.SpeedBytesPerSecond,
                EtaSeconds = session.EtaSeconds,
                Status = session.Status,
                Direction = session.Direction
            });
        }

        ArrayPool<byte>.Shared.Return(buffer);
    }

    public async Task<FileTransferSession> StartDownloadAsync(FileTransferRequest request, CancellationToken ct = default)
    {
        var downloadDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads", "UzakEkran");
        Directory.CreateDirectory(downloadDir);

        var resumeToken = Guid.NewGuid().ToString("N");
        var chunkSize = request.ChunkSize > 0 ? request.ChunkSize : 1024 * 1024;
        var remotePath = request.RemoteDirectory != null ? Path.Combine(request.RemoteDirectory, request.RemoteFileName ?? "") : request.RemoteFileName;

        var session = new FileTransferSession
        {
            TransferId = Guid.NewGuid().ToString("N"),
            PeerId = request.PeerId,
            Direction = TransferDirection.Download,
            Metadata = new FileTransferMetadata
            {
                FileName = request.RemoteFileName ?? Path.GetFileName(remotePath ?? ""),
                FileSize = request.FileSize,
                CreatedAt = DateTime.UtcNow,
            },
            ResumeToken = resumeToken,
            ChunkSize = chunkSize
        };

        var fileStartData = _protocol.CreateFileStart(
            session.Metadata.FileName,
            session.Metadata.FileSize,
            null,
            session.ResumeToken,
            request.EnableResume,
            null,
            request.CustomMetadata
        );
        await _transport.SendAsync(session.PeerId, fileStartData, ct);

        session.Status = TransferStatus.Transferring;
        session.BytesTransferred = 0;
        session.LastUpdatedAt = DateTime.UtcNow;
        _activeSessions[session.TransferId] = session;

        return session;
    }

    public async Task<FileTransferSession> ResumeTransferAsync(string transferId, CancellationToken ct = default)
    {
        if (_activeSessions.TryGetValue(transferId, out var session))
        {
            if (string.IsNullOrEmpty(session.ResumeToken))
                throw new InvalidOperationException("Resume not allowed for this transfer");

            var resumeData = _protocol.CreateFileResume(
                session.TransferId,
                session.BytesTransferred,
                session.ResumeToken
            );
            await _transport.SendAsync(session.PeerId, resumeData, ct);
            session.Status = TransferStatus.WaitingForResume;
            session.LastUpdatedAt = DateTime.UtcNow;
            return session;
        }

        throw new KeyNotFoundException($"Transfer {transferId} not found");
    }

    public async Task<bool> PauseTransferAsync(string transferId, CancellationToken ct = default)
    {
        if (_activeSessions.TryGetValue(transferId, out var session))
        {
            session.Pause();
            session.LastUpdatedAt = DateTime.UtcNow;
            return true;
        }
        return false;
    }

    public async Task<bool> CancelTransferAsync(string transferId, CancellationToken ct = default)
    {
        if (_activeSessions.TryRemove(transferId, out var session))
        {
            session.Cancel();
            session.LastUpdatedAt = DateTime.UtcNow;
            _completedTransfers[session.TransferId] = session;
            return true;
        }
        return false;
    }

    public Task<FileTransferSession?> GetTransferAsync(string transferId)
    {
        if (_activeSessions.TryGetValue(transferId, out var session))
            return Task.FromResult<FileTransferSession?>(session);
        if (_completedTransfers.TryGetValue(transferId, out session))
            return Task.FromResult<FileTransferSession?>(session);
        return Task.FromResult<FileTransferSession?>(null);
    }

    public Task<IReadOnlyList<FileTransferSession>> GetActiveTransfersAsync()
    {
        return Task.FromResult<IReadOnlyList<FileTransferSession>>(_activeSessions.Values.ToList());
    }

    public async Task<DirectoryListingResponse> ListDirectoryAsync(DirectoryListingRequest request, CancellationToken ct = default)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var listData = _protocol.CreateDirectoryList(
            requestId, request.RemotePath, request.IncludeHidden, request.Recursive, request.Filter);
        await _transport.SendAsync(request.PeerId, listData, ct);

        var tcs = new TaskCompletionSource<DirectoryListingResponse>();
        _pendingDirectoryList[requestId] = tcs;

        using (ct.Register(() => tcs.TrySetCanceled(ct)))
        {
            return await tcs.Task;
        }
    }

    public async Task<FileOperationResponse> ExecuteOperationAsync(FileOperationRequest request, CancellationToken ct = default)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var opData = _protocol.CreateFileOperation(
            requestId, request.Type, request.SourcePath, request.DestinationPath, request.Overwrite, request.Recursive);
        await _transport.SendAsync(request.PeerId, opData, ct);

        var tcs = new TaskCompletionSource<FileOperationResponse>();
        _pendingFileOperation[requestId] = tcs;

        using (ct.Register(() => tcs.TrySetCanceled(ct)))
        {
            return await tcs.Task;
        }
    }

    public async Task<FileTransferMetadata?> GetFileInfoAsync(string peerId, string remotePath, CancellationToken ct = default)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var infoData = _protocol.CreateFileInfo(requestId, remotePath);
        await _transport.SendAsync(peerId, infoData, ct);

        var tcs = new TaskCompletionSource<FileTransferMetadata?>();
        _pendingFileInfo[requestId] = tcs;

        using (ct.Register(() => tcs.TrySetCanceled(ct)))
        {
            return await tcs.Task;
        }
    }

    private void OnDataReceived(string peerId, byte[] data)
    {
        if (data == null || data.Length < 1)
            return;

        var msgType = data[0];
        var payload = data.Length > 1 ? data[1..] : Array.Empty<byte>();

        switch (msgType)
        {
            case var t when t == _protocol.FileStart:
                HandleFileStart(peerId, payload);
                break;
            case var t when t == _protocol.FileChunk:
                HandleFileChunk(peerId, payload);
                break;
            case var t when t == _protocol.FileEnd:
                HandleFileEnd(peerId, payload);
                break;
            case var t when t == _protocol.FileAck:
                HandleFileAck(peerId, payload);
                break;
            case var t when t == _protocol.FileResumeResponse:
                HandleFileResumeResponse(peerId, payload);
                break;
            case var t when t == _protocol.DirectoryListResponse:
                HandleDirectoryListResponse(peerId, payload);
                break;
            case var t when t == _protocol.FileOperationResponse:
                HandleFileOperationResponse(peerId, payload);
                break;
            case var t when t == _protocol.FileInfoResponse:
                HandleFileInfoResponse(peerId, payload);
                break;
            case var t when t == _protocol.ChunkResponse:
                HandleChunkResponse(peerId, payload);
                break;
            case var t when t == _protocol.Error:
                HandleError(peerId, payload);
                break;
        }
    }

    private void HandleFileStart(string peerId, byte[] payload)
    {
        try
        {
            var (fileName, fileSize, checksum, resumeToken, encrypted, encryptionKeyId, metadata) = _protocol.ParseFileStart(payload);

            var session = new FileTransferSession
            {
                TransferId = Guid.NewGuid().ToString("N"),
                PeerId = peerId,
                Direction = TransferDirection.Download,
                Metadata = new FileTransferMetadata
                {
                    FileName = fileName,
                    FileSize = fileSize,
                    Checksum = checksum,
                    CreatedAt = DateTime.UtcNow,
                },
                TempPath = Path.Combine(Path.GetTempPath(), "UzakEkran_FileTransfers", Guid.NewGuid().ToString("N") + "_" + fileName),
                ResumeToken = resumeToken ?? string.Empty,
                ChunkSize = metadata.TryGetValue("chunkSize", out var cs) && int.TryParse(cs, out var csVal) ? csVal : 1024 * 1024
            };

            session.Status = TransferStatus.Initializing;
            _activeSessions[session.TransferId] = session;

            // Send ACK for FileStart
            var ackData = _protocol.CreateFileAck(0, 0);
            _ = _transport.SendAsync(peerId, ackData, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileStart from {PeerId}", peerId);
        }
    }

    private void HandleFileChunk(string peerId, byte[] payload)
    {
        try
        {
            var (offset, data, chunkIndex, totalChunks) = _protocol.ParseFileChunk(payload);

            // Find session by matching peerId and offset (simplified)
            var session = _activeSessions.Values.FirstOrDefault(s => s.PeerId == peerId && s.Direction == TransferDirection.Download);
            if (session == null)
            {
                _logger.LogWarning("No active download session for {PeerId} at offset {Offset}", peerId, offset);
                return;
            }

            // Write chunk to temp file
            using var fs = new FileStream(session.TempPath!, FileMode.OpenOrCreate, FileAccess.Write);
            fs.Seek(offset, SeekOrigin.Begin);
            fs.Write(data.Span);

            session.BytesTransferred += data.Length;
            session.LastUpdatedAt = DateTime.UtcNow;

            // Send ACK
            var ackData = _protocol.CreateFileAck(offset + data.Length, chunkIndex);
            _ = _transport.SendAsync(peerId, ackData, CancellationToken.None);

            ProgressChanged?.Invoke(new FileTransferProgress
            {
                TransferId = session.TransferId,
                PeerId = session.PeerId,
                FileName = session.Metadata.FileName,
                FileSize = session.Metadata.FileSize,
                BytesTransferred = session.BytesTransferred,
                ProgressPercent = session.ProgressPercent,
                SpeedBytesPerSecond = session.SpeedBytesPerSecond,
                EtaSeconds = session.EtaSeconds,
                Status = session.Status,
                Direction = session.Direction
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileChunk from {PeerId}", peerId);
        }
    }

    private void HandleFileEnd(string peerId, byte[] payload)
    {
        try
        {
            var (checksum, success, error) = _protocol.ParseFileEnd(payload);

            var session = _activeSessions.Values.FirstOrDefault(s => s.PeerId == peerId && s.Direction == TransferDirection.Download);
            if (session == null)
                return;

            if (!success)
            {
                session.Fail(error ?? "Remote transfer failed");
                return;
            }

            if (!string.IsNullOrEmpty(checksum))
            {
                session.Metadata.Checksum = checksum;
            }

            session.Complete();
            _activeSessions.TryRemove(session.TransferId, out _);
            _completedTransfers[session.TransferId] = session;

            _logger.LogInformation("Download completed: {TransferId} ({FileName})", session.TransferId, session.Metadata.FileName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileEnd from {PeerId}", peerId);
        }
    }

    private void HandleFileAck(string peerId, byte[] payload)
    {
        try
        {
            var (ackOffset, chunkIndex) = _protocol.ParseFileAck(payload);
            _logger.LogDebug("File ACK from {PeerId}: offset={Offset}, chunk={Chunk}", peerId, ackOffset, chunkIndex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileAck from {PeerId}", peerId);
        }
    }

    private void HandleFileResumeResponse(string peerId, byte[] payload)
    {
        try
        {
            var (transferId, accepted, offset, newResumeToken, error) = _protocol.ParseFileResumeResponse(payload);

            if (_activeSessions.TryGetValue(transferId, out var session))
            {
                if (accepted)
                {
                    session.Resume();
                    session.BytesTransferred = offset;
                    if (!string.IsNullOrEmpty(newResumeToken))
                        session.ResumeToken = newResumeToken;
                }
                else
                {
                    session.Fail(error ?? "Resume rejected by peer");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileResumeResponse from {PeerId}", peerId);
        }
    }

    private void HandleDirectoryListResponse(string peerId, byte[] payload)
    {
        try
        {
            var (requestId, remotePath, entries, error) = _protocol.ParseDirectoryListResponse(payload);

            if (_pendingDirectoryList.TryRemove(requestId, out var tcs))
            {
                var response = new DirectoryListingResponse
                {
                    RequestId = requestId,
                    RemotePath = remotePath,
                    Entries = entries,
                    Error = error
                };
                tcs.TrySetResult(response);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle DirectoryListResponse from {PeerId}", peerId);
        }
    }

    private void HandleFileOperationResponse(string peerId, byte[] payload)
    {
        try
        {
            var (requestId, success, result, error) = _protocol.ParseFileOperationResponse(payload);

            if (_pendingFileOperation.TryRemove(requestId, out var tcs))
            {
                var response = new FileOperationResponse
                {
                    RequestId = requestId,
                    Success = success,
                    Result = result,
                    Error = error
                };
                tcs.TrySetResult(response);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileOperationResponse from {PeerId}", peerId);
        }
    }

    private void HandleFileInfoResponse(string peerId, byte[] payload)
    {
        try
        {
            var (requestId, metadata, error) = _protocol.ParseFileInfoResponse(payload);

            if (_pendingFileInfo.TryRemove(requestId, out var tcs))
            {
                tcs.TrySetResult(metadata);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle FileInfoResponse from {PeerId}", peerId);
        }
    }

    private void HandleChunkResponse(string peerId, byte[] payload)
    {
        // For resume - chunk data returned
    }

    private void HandleError(string peerId, byte[] payload)
    {
        try
        {
            var (code, message, transferId) = _protocol.ParseError(payload);
            _logger.LogError("File transfer error from {PeerId}: {Code} - {Message} (Transfer: {TransferId})", peerId, code, message, transferId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle Error from {PeerId}", peerId);
        }
    }

    public Task<IReadOnlyList<FileTransferSession>> GetHistoryAsync(int limit = 100)
    {
        var history = _completedTransfers.Values
            .OrderByDescending(s => s.CreatedAt)
            .Take(limit)
            .ToList();
        return Task.FromResult<IReadOnlyList<FileTransferSession>>(history);
    }

    public event Action<FileTransferProgress>? ProgressChanged;
    public event Action<FileTransferSession>? TransferCompleted;
    public event Action<FileTransferSession>? TransferFailed;
    public event Action<DirectoryListingResponse>? DirectoryListed;

    public async Task<int> CleanupAsync(int olderThanHours = 24)
    {
        var cutoff = DateTime.UtcNow.AddHours(-olderThanHours);
        var toRemove = _completedTransfers
            .Where(kvp => kvp.Value.CompletedAt < cutoff)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var key in toRemove)
        {
            _completedTransfers.TryRemove(key, out _);
        }
        return toRemove.Count;
    }

    public bool ValidatePath(string path, bool allowDirectoryTraversal = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            var fullPath = Path.GetFullPath(path);

            if (!allowDirectoryTraversal)
            {
                // Check for directory traversal attempts
                if (fullPath.Contains("..") || path.Contains(".."))
                    return false;
            }

            // Check if path is within allowed directories
            var tempDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "UzakEkran_FileTransfers"));
            var downloadDir = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "UzakEkran"));

            return fullPath.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(downloadDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _transport.DataReceived -= OnDataReceived;
    }
}