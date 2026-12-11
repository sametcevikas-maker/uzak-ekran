using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using UzakEkran.Agent.FileTransfer.Abstractions;
using UzakEkran.Agent.FileTransfer.Models;

namespace UzakEkran.Agent.FileTransfer.Protocol;

/// <summary>
/// File transfer protocol implementation
/// Protocol format: [MessageType(1)] [Payload...]
/// All multi-byte integers are little-endian
/// </summary>
public sealed class FileTransferProtocol : IFileTransferProtocol
{
    public byte FileStart => 0x10;
    public byte FileChunk => 0x11;
    public byte FileEnd => 0x12;
    public byte FileRequest => 0x13;
    public byte FileAck => 0x14;
    public byte FileResume => 0x15;
    public byte FileResumeResponse => 0x16;
    public byte DirectoryList => 0x17;
    public byte DirectoryListResponse => 0x18;
    public byte FileOperation => 0x19;
    public byte FileOperationResponse => 0x1A;
    public byte FileInfo => 0x1B;
    public byte FileInfoResponse => 0x1C;
    public byte ChunkRequest => 0x1D;
    public byte ChunkResponse => 0x1E;
    public byte Error => 0xFF;

    private const int HEADER_SIZE = 1;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public byte[] CreateFileStart(string fileName, long fileSize, string? checksum = null, string? resumeToken = null, bool encrypted = false, string? encryptionKeyId = null, Dictionary<string, string>? metadata = null)
    {
        var payload = new
        {
            fileName,
            fileSize,
            checksum,
            resumeToken,
            encrypted,
            encryptionKeyId,
            metadata = metadata ?? new Dictionary<string, string>()
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileStart;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileChunk(long offset, ReadOnlySpan<byte> data, int chunkIndex, int totalChunks)
    {
        // Format: [Type(1)] [Offset(8)] [ChunkIndex(4)] [TotalChunks(4)] [DataLength(4)] [Data...]
        var headerSize = 1 + 8 + 4 + 4 + 4;
        var buffer = new byte[headerSize + data.Length];
        var offsetPos = 0;

        buffer[offsetPos++] = FileChunk;
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(offsetPos), offset);
        offsetPos += 8;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offsetPos), chunkIndex);
        offsetPos += 4;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offsetPos), totalChunks);
        offsetPos += 4;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offsetPos), data.Length);
        offsetPos += 4;
        data.CopyTo(buffer.AsSpan(offsetPos));

        return buffer;
    }

    public byte[] CreateFileEnd(string checksum, bool success, string? error = null)
    {
        var payload = new
        {
            checksum,
            success,
            error
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileEnd;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileRequest(string remotePath, long offset = 0, long? length = null)
    {
        var payload = new
        {
            remotePath,
            offset,
            length
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileRequest;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileAck(long acknowledgedOffset, int chunkIndex)
    {
        var payload = new
        {
            acknowledgedOffset,
            chunkIndex
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileAck;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileResume(string transferId, long offset, string resumeToken)
    {
        var payload = new
        {
            transferId,
            offset,
            resumeToken
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileResume;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileResumeResponse(string transferId, bool accepted, long offset, string? newResumeToken = null, string? error = null)
    {
        var payload = new
        {
            transferId,
            accepted,
            offset,
            newResumeToken,
            error
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileResumeResponse;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateDirectoryList(string requestId, string remotePath, bool includeHidden, bool recursive, string? filter)
    {
        var payload = new
        {
            requestId,
            remotePath,
            includeHidden,
            recursive,
            filter
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = DirectoryList;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateDirectoryListResponse(string requestId, string remotePath, List<DirectoryEntry> entries, string? error = null)
    {
        var payload = new
        {
            requestId,
            remotePath,
            entries,
            error
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = DirectoryListResponse;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileOperation(string requestId, FileOperationType type, string sourcePath, string? destinationPath, bool overwrite, bool recursive)
    {
        var payload = new
        {
            requestId,
            type = type.ToString(),
            sourcePath,
            destinationPath,
            overwrite,
            recursive
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileOperation;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileOperationResponse(string requestId, bool success, object? result = null, string? error = null)
    {
        var payload = new
        {
            requestId,
            success,
            result,
            error
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileOperationResponse;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileInfo(string requestId, string remotePath)
    {
        var payload = new
        {
            requestId,
            remotePath
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileInfo;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateFileInfoResponse(string requestId, FileTransferMetadata? metadata, string? error = null)
    {
        var payload = new
        {
            requestId,
            metadata,
            error
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = FileInfoResponse;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateChunkRequest(string transferId, int startChunk, int endChunk)
    {
        var payload = new
        {
            transferId,
            startChunk,
            endChunk
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = ChunkRequest;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    public byte[] CreateChunkResponse(string transferId, int chunkIndex, ReadOnlySpan<byte> data, bool isLast)
    {
        // Format: [Type(1)] [TransferIdLength(2)] [TransferId] [ChunkIndex(4)] [IsLast(1)] [DataLength(4)] [Data...]
        var transferIdBytes = Encoding.UTF8.GetBytes(transferId);
        var headerSize = 1 + 2 + transferIdBytes.Length + 4 + 1 + 4;
        var buffer = new byte[headerSize + data.Length];
        var pos = 0;

        buffer[pos++] = ChunkResponse;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(pos), (ushort)transferIdBytes.Length);
        pos += 2;
        transferIdBytes.CopyTo(buffer.AsSpan(pos));
        pos += transferIdBytes.Length;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), chunkIndex);
        pos += 4;
        buffer[pos++] = isLast ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), data.Length);
        pos += 4;
        data.CopyTo(buffer.AsSpan(pos));

        return buffer;
    }

    public byte[] CreateError(string code, string message, string? transferId = null)
    {
        var payload = new
        {
            code,
            message,
            transferId
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var jsonBytes = Encoding.UTF8.GetBytes(json);

        var buffer = new byte[HEADER_SIZE + jsonBytes.Length];
        buffer[0] = Error;
        jsonBytes.CopyTo(buffer, HEADER_SIZE);
        return buffer;
    }

    // Parsers

    public (string FileName, long FileSize, string? Checksum, string? ResumeToken, bool Encrypted, string? EncryptionKeyId, Dictionary<string, string> Metadata) ParseFileStart(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileStartPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileStart payload");

        return (obj.FileName, obj.FileSize, obj.Checksum, obj.ResumeToken, obj.Encrypted, obj.EncryptionKeyId, obj.Metadata ?? new());
    }

    public (long Offset, ReadOnlyMemory<byte> Data, int ChunkIndex, int TotalChunks) ParseFileChunk(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 20) // 8+4+4+4 = 20 bytes minimum header
            throw new InvalidDataException("FileChunk payload too short");

        var offset = BinaryPrimitives.ReadInt64LittleEndian(payload);
        var chunkIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8));
        var totalChunks = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(12));
        var dataLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(16));

        if (payload.Length < 20 + dataLength)
            throw new InvalidDataException("FileChunk payload truncated");

        var data = payload.Slice(20, dataLength).ToArray();

        return (offset, data, chunkIndex, totalChunks);
    }

    public (string Checksum, bool Success, string? Error) ParseFileEnd(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileEndPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileEnd payload");

        return (obj.Checksum ?? string.Empty, obj.Success, obj.Error);
    }

    public (string RemotePath, long Offset, long? Length) ParseFileRequest(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileRequestPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileRequest payload");

        return (obj.RemotePath, obj.Offset, obj.Length);
    }

    public (long AcknowledgedOffset, int ChunkIndex) ParseFileAck(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileAckPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileAck payload");

        return (obj.AcknowledgedOffset, obj.ChunkIndex);
    }

    public (string TransferId, long Offset, string ResumeToken) ParseFileResume(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileResumePayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileResume payload");

        return (obj.TransferId, obj.Offset, obj.ResumeToken);
    }

    public (string TransferId, bool Accepted, long Offset, string? NewResumeToken, string? Error) ParseFileResumeResponse(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileResumeResponsePayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileResumeResponse payload");

        return (obj.TransferId, obj.Accepted, obj.Offset, obj.NewResumeToken, obj.Error);
    }

    public (string RequestId, string RemotePath, bool IncludeHidden, bool Recursive, string? Filter) ParseDirectoryList(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<DirectoryListPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid DirectoryList payload");

        return (obj.RequestId, obj.RemotePath, obj.IncludeHidden, obj.Recursive, obj.Filter);
    }

    public (string RequestId, string RemotePath, List<DirectoryEntry> Entries, string? Error) ParseDirectoryListResponse(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<DirectoryListResponsePayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid DirectoryListResponse payload");

        return (obj.RequestId, obj.RemotePath, obj.Entries ?? new(), obj.Error);
    }

    public (string RequestId, FileOperationType Type, string SourcePath, string? DestinationPath, bool Overwrite, bool Recursive) ParseFileOperation(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileOperationPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileOperation payload");

        var type = Enum.TryParse<FileOperationType>(obj.Type, true, out var parsedType) ? parsedType : FileOperationType.GetInfo;

        return (obj.RequestId, type, obj.SourcePath, obj.DestinationPath, obj.Overwrite, obj.Recursive);
    }

    public (string RequestId, bool Success, object? Result, string? Error) ParseFileOperationResponse(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileOperationResponsePayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileOperationResponse payload");

        return (obj.RequestId, obj.Success, obj.Result, obj.Error);
    }

    public (string RequestId, string RemotePath) ParseFileInfo(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileInfoPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileInfo payload");

        return (obj.RequestId, obj.RemotePath);
    }

    public (string RequestId, FileTransferMetadata? Metadata, string? Error) ParseFileInfoResponse(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<FileInfoResponsePayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid FileInfoResponse payload");

        return (obj.RequestId, obj.Metadata, obj.Error);
    }

    public (string TransferId, int StartChunk, int EndChunk) ParseChunkRequest(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<ChunkRequestPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid ChunkRequest payload");

        return (obj.TransferId, obj.StartChunk, obj.EndChunk);
    }

    public (string TransferId, int ChunkIndex, ReadOnlyMemory<byte> Data, bool IsLast) ParseChunkResponse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 7) // 2+2+4+1 minimum
            throw new InvalidDataException("ChunkResponse payload too short");

        var pos = 0;
        var transferIdLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(pos));
        pos += 2;

        if (payload.Length < pos + transferIdLength)
            throw new InvalidDataException("ChunkResponse: transferId truncated");

        var transferId = Encoding.UTF8.GetString(payload.Slice(pos, transferIdLength));
        pos += transferIdLength;

        if (payload.Length < pos + 5) // 4+1
            throw new InvalidDataException("ChunkResponse: chunk info truncated");

        var chunkIndex = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(pos));
        pos += 4;
        var isLast = payload[pos++] != 0;

        if (payload.Length < pos + 4)
            throw new InvalidDataException("ChunkResponse: data length truncated");

        var dataLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(pos));
        pos += 4;

        if (payload.Length < pos + dataLength)
            throw new InvalidDataException("ChunkResponse: data truncated");

        var data = payload.Slice(pos, dataLength).ToArray();

        return (transferId, chunkIndex, data, isLast);
    }

    public (string Code, string Message, string? TransferId) ParseError(ReadOnlySpan<byte> payload)
    {
        var json = Encoding.UTF8.GetString(payload);
        var obj = JsonSerializer.Deserialize<ErrorPayload>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid Error payload");

        return (obj.Code, obj.Message, obj.TransferId);
    }

    // Internal payload types for deserialization
    private sealed class FileStartPayload
    {
        public string FileName { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string? Checksum { get; set; }
        public string? ResumeToken { get; set; }
        public bool Encrypted { get; set; }
        public string? EncryptionKeyId { get; set; }
        public Dictionary<string, string>? Metadata { get; set; }
    }

    private sealed class FileEndPayload
    {
        public string? Checksum { get; set; }
        public bool Success { get; set; }
        public string? Error { get; set; }
    }

    private sealed class FileRequestPayload
    {
        public string RemotePath { get; set; } = string.Empty;
        public long Offset { get; set; }
        public long? Length { get; set; }
    }

    private sealed class FileAckPayload
    {
        public long AcknowledgedOffset { get; set; }
        public int ChunkIndex { get; set; }
    }

    private sealed class FileResumePayload
    {
        public string TransferId { get; set; } = string.Empty;
        public long Offset { get; set; }
        public string ResumeToken { get; set; } = string.Empty;
    }

    private sealed class FileResumeResponsePayload
    {
        public string TransferId { get; set; } = string.Empty;
        public bool Accepted { get; set; }
        public long Offset { get; set; }
        public string? NewResumeToken { get; set; }
        public string? Error { get; set; }
    }

    private sealed class DirectoryListPayload
    {
        public string RequestId { get; set; } = string.Empty;
        public string RemotePath { get; set; } = string.Empty;
        public bool IncludeHidden { get; set; }
        public bool Recursive { get; set; }
        public string? Filter { get; set; }
    }

    private sealed class DirectoryListResponsePayload
    {
        public string RequestId { get; set; } = string.Empty;
        public string RemotePath { get; set; } = string.Empty;
        public List<DirectoryEntry>? Entries { get; set; }
        public string? Error { get; set; }
    }

    private sealed class FileOperationPayload
    {
        public string RequestId { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string SourcePath { get; set; } = string.Empty;
        public string? DestinationPath { get; set; }
        public bool Overwrite { get; set; }
        public bool Recursive { get; set; }
    }

    private sealed class FileOperationResponsePayload
    {
        public string RequestId { get; set; } = string.Empty;
        public bool Success { get; set; }
        public object? Result { get; set; }
        public string? Error { get; set; }
    }

    private sealed class FileInfoPayload
    {
        public string RequestId { get; set; } = string.Empty;
        public string RemotePath { get; set; } = string.Empty;
    }

    private sealed class FileInfoResponsePayload
    {
        public string RequestId { get; set; } = string.Empty;
        public FileTransferMetadata? Metadata { get; set; }
        public string? Error { get; set; }
    }

    private sealed class ChunkRequestPayload
    {
        public string TransferId { get; set; } = string.Empty;
        public int StartChunk { get; set; }
        public int EndChunk { get; set; }
    }

    private sealed class ErrorPayload
    {
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? TransferId { get; set; }
    }
}