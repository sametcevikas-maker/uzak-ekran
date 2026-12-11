using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.FileTransfer;

/// <summary>
/// File transfer protocol, version 2 (roadmap 4.1), carried on the "file" data channel.
/// Mirrors the panel's src/lib/filetransfer/protocol.ts.
/// </summary>
/// <remarks>
/// Every message is a one-byte type, a 16-byte transfer id, then the fields of the
/// type. Integers are big-endian, strings UTF-8 with a u16 length prefix.
/// <list type="bullet">
/// <item>0x40 Offer: u64 size, name. Sender to receiver.</item>
/// <item>0x41 Accept: u64 offset to start from (resume point). Receiver to sender.</item>
/// <item>0x42 Chunk: u64 offset, data.</item>
/// <item>0x43 Ack: u64 bytes received so far.</item>
/// <item>0x44 Complete: 32-byte BLAKE3 hash of the whole file (version 1 used SHA-256).</item>
/// <item>0x45 Result: u8 status, message.</item>
/// <item>0x46 Cancel, 0x47 Pause, 0x48 Resume: no fields; either side.</item>
/// <item>0x49 Download: path. Panel asks for a file; the agent answers with an Offer.</item>
/// <item>0x4A List: path ("" lists the drives). 0x4B Listing: UTF-8 JSON <see cref="DirectoryListing"/>.</item>
/// </list>
/// </remarks>
public static class FileTransferProtocol
{
    /// <summary>Protocol version.</summary>
    public const int Version = 2;
    /// <summary>Bytes in a transfer id.</summary>
    public const int IdBytes = 16;
    /// <summary>Bytes in the BLAKE3 hash carried by Complete.</summary>
    public const int HashBytes = Blake3.HashBytes;
    private const int Header = 1 + IdBytes;

    /// <summary>True for type bytes of this protocol (the legacy 0x10-0x14 messages are not).</summary>
    public static bool IsProtocolMessage(byte type) =>
        type >= (byte)FileMessageType.Offer && type <= (byte)FileMessageType.Listing;

    /// <summary>Converts a 16-byte id to 32 lowercase hex characters.</summary>
    public static string IdToHex(ReadOnlySpan<byte> id) => Convert.ToHexString(id[..IdBytes]).ToLowerInvariant();

    /// <summary>Creates a random transfer id.</summary>
    public static string NewId() => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    // ---- Encoding -----------------------------------------------------------

    /// <summary>Offer: the sender proposes a file.</summary>
    public static byte[] Offer(string id, long size, string name)
    {
        var nameBytes = Utf8(name);
        var msg = Frame(FileMessageType.Offer, id, 8 + 2 + nameBytes.Length);
        var body = msg.AsSpan(Header);
        BinaryPrimitives.WriteUInt64BigEndian(body, checked((ulong)size));
        WriteString(body[8..], nameBytes);
        return msg;
    }

    /// <summary>Accept: the receiver wants data from <paramref name="offset"/> on.</summary>
    public static byte[] Accept(string id, long offset) => WithU64(FileMessageType.Accept, id, offset);

    /// <summary>Ack: the receiver has <paramref name="received"/> bytes.</summary>
    public static byte[] Ack(string id, long received) => WithU64(FileMessageType.Ack, id, received);

    /// <summary>Chunk: file bytes at <paramref name="offset"/>.</summary>
    public static byte[] Chunk(string id, long offset, ReadOnlySpan<byte> data)
    {
        var msg = Frame(FileMessageType.Chunk, id, 8 + data.Length);
        var body = msg.AsSpan(Header);
        BinaryPrimitives.WriteUInt64BigEndian(body, checked((ulong)offset));
        data.CopyTo(body[8..]);
        return msg;
    }

    /// <summary>Complete: every byte was sent; carries the BLAKE3 hash of the whole file.</summary>
    public static byte[] Complete(string id, ReadOnlySpan<byte> hash)
    {
        if (hash.Length != HashBytes) throw new ArgumentException("BLAKE3 hash must be 32 bytes", nameof(hash));
        var msg = Frame(FileMessageType.Complete, id, HashBytes);
        var body = msg.AsSpan(Header);
        hash.CopyTo(body);
        return msg;
    }

    /// <summary>Result: the outcome of a transfer or request.</summary>
    public static byte[] Result(string id, FileTransferStatus status, string message = "")
    {
        var text = Utf8(message);
        var msg = Frame(FileMessageType.Result, id, 1 + 2 + text.Length);
        var body = msg.AsSpan(Header);
        body[0] = (byte)status;
        WriteString(body[1..], text);
        return msg;
    }

    /// <summary>Cancel, Pause or Resume.</summary>
    public static byte[] Control(FileMessageType type, string id)
    {
        if (type is not (FileMessageType.Cancel or FileMessageType.Pause or FileMessageType.Resume))
            throw new ArgumentOutOfRangeException(nameof(type));
        return Frame(type, id, 0);
    }

    /// <summary>Download or List request.</summary>
    public static byte[] PathRequest(FileMessageType type, string id, string path)
    {
        if (type is not (FileMessageType.Download or FileMessageType.List))
            throw new ArgumentOutOfRangeException(nameof(type));
        var bytes = Utf8(path);
        var msg = Frame(type, id, 2 + bytes.Length);
        var body = msg.AsSpan(Header);
        WriteString(body, bytes);
        return msg;
    }

    /// <summary>Listing: answer to a List request.</summary>
    public static byte[] Listing(string id, DirectoryListing listing)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(listing, JsonOptions);
        var msg = Frame(FileMessageType.Listing, id, json.Length);
        var body = msg.AsSpan(Header);
        json.CopyTo(body);
        return msg;
    }

    // ---- Decoding -----------------------------------------------------------

    /// <summary>Decodes one message (type byte included); null when it is not a valid v1 message.</summary>
    public static FileMessage? Decode(ReadOnlySpan<byte> message)
    {
        if (message.Length < Header) return null;
        var type = (FileMessageType)message[0];
        var id = IdToHex(message[1..Header]);
        var body = message[Header..];
        try
        {
            switch (type)
            {
                case FileMessageType.Offer:
                    return new FileMessage(type, id) { Size = ReadU64(body), Text = ReadString(body[8..]) };
                case FileMessageType.Accept:
                case FileMessageType.Ack:
                    return new FileMessage(type, id) { Offset = ReadU64(body) };
                case FileMessageType.Chunk:
                    return new FileMessage(type, id) { Offset = ReadU64(body), Data = body[8..].ToArray() };
                case FileMessageType.Complete:
                    return body.Length == HashBytes ? new FileMessage(type, id) { Data = body.ToArray() } : null;
                case FileMessageType.Result:
                    if (body.Length < 1 || body[0] > (byte)FileTransferStatus.AccessDenied) return null;
                    return new FileMessage(type, id) { Status = (FileTransferStatus)body[0], Text = ReadString(body[1..]) };
                case FileMessageType.Cancel:
                case FileMessageType.Pause:
                case FileMessageType.Resume:
                    return new FileMessage(type, id);
                case FileMessageType.Download:
                case FileMessageType.List:
                    return new FileMessage(type, id) { Text = ReadString(body) };
                case FileMessageType.Listing:
                    return new FileMessage(type, id)
                    {
                        Listing = JsonSerializer.Deserialize<DirectoryListing>(body, JsonOptions),
                    };
                default:
                    return null;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or JsonException or DecoderFallbackException or FormatException)
        {
            return null;
        }
    }

    // ---- Helpers ------------------------------------------------------------

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static byte[] Utf8(string s)
    {
        var bytes = StrictUtf8.GetBytes(s);
        if (bytes.Length > ushort.MaxValue) throw new ArgumentException("String too long");
        return bytes;
    }

    private static byte[] Frame(FileMessageType type, string id, int bodyLength)
    {
        if (id.Length != IdBytes * 2) throw new ArgumentException($"Invalid transfer id: {id}", nameof(id));
        var msg = new byte[Header + bodyLength];
        msg[0] = (byte)type;
        Convert.FromHexString(id).CopyTo(msg, 1);
        return msg;
    }

    private static byte[] WithU64(FileMessageType type, string id, long value)
    {
        var msg = Frame(type, id, 8);
        var body = msg.AsSpan(Header);
        BinaryPrimitives.WriteUInt64BigEndian(body, checked((ulong)value));
        return msg;
    }

    private static void WriteString(Span<byte> dest, byte[] bytes)
    {
        BinaryPrimitives.WriteUInt16BigEndian(dest, (ushort)bytes.Length);
        bytes.CopyTo(dest[2..]);
    }

    private static long ReadU64(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8) throw new ArgumentException("truncated");
        return checked((long)BinaryPrimitives.ReadUInt64BigEndian(body));
    }

    private static string ReadString(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2) throw new ArgumentException("truncated");
        var len = BinaryPrimitives.ReadUInt16BigEndian(body);
        if (body.Length < 2 + len) throw new ArgumentException("truncated");
        return StrictUtf8.GetString(body.Slice(2, len));
    }
}

/// <summary>Message types of the file protocol.</summary>
public enum FileMessageType : byte
{
    /// <summary>Sender proposes a file.</summary>
    Offer = 0x40,
    /// <summary>Receiver accepts from an offset.</summary>
    Accept = 0x41,
    /// <summary>File bytes.</summary>
    Chunk = 0x42,
    /// <summary>Receiver's byte count.</summary>
    Ack = 0x43,
    /// <summary>All bytes sent, with checksum.</summary>
    Complete = 0x44,
    /// <summary>Outcome.</summary>
    Result = 0x45,
    /// <summary>Stop and discard.</summary>
    Cancel = 0x46,
    /// <summary>Stop sending for now.</summary>
    Pause = 0x47,
    /// <summary>Continue after a pause.</summary>
    Resume = 0x48,
    /// <summary>Request a file by path.</summary>
    Download = 0x49,
    /// <summary>Request a folder listing.</summary>
    List = 0x4A,
    /// <summary>Folder listing.</summary>
    Listing = 0x4B,
}

/// <summary>Result status codes.</summary>
public enum FileTransferStatus : byte
{
    /// <summary>Success.</summary>
    Ok = 0,
    /// <summary>The BLAKE3 hash did not match.</summary>
    ChecksumMismatch = 1,
    /// <summary>Read or write failed.</summary>
    IoError = 2,
    /// <summary>The peer refused the transfer.</summary>
    Rejected = 3,
    /// <summary>Cancelled.</summary>
    Cancelled = 4,
    /// <summary>No such file or folder.</summary>
    NotFound = 5,
    /// <summary>Outside the allowed folders, or no permission.</summary>
    AccessDenied = 6,
}

/// <summary>A decoded file-protocol message. Only the fields of its type are set.</summary>
public sealed record FileMessage(FileMessageType Type, string Id)
{
    /// <summary>Offer size.</summary>
    public long Size { get; init; }
    /// <summary>Accept/Chunk offset, or Ack byte count.</summary>
    public long Offset { get; init; }
    /// <summary>Chunk data or Complete hash.</summary>
    public byte[] Data { get; init; } = Array.Empty<byte>();
    /// <summary>Offer name, Result message, or Download/List path.</summary>
    public string Text { get; init; } = string.Empty;
    /// <summary>Result status.</summary>
    public FileTransferStatus Status { get; init; }
    /// <summary>Listing body.</summary>
    public DirectoryListing? Listing { get; init; }
}

/// <summary>One file or folder in a listing.</summary>
public sealed class DirectoryEntry
{
    /// <summary>File or folder name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Full path, ready for a Download or List request.</summary>
    public string Path { get; set; } = string.Empty;
    /// <summary>True for folders and drives.</summary>
    public bool Dir { get; set; }
    /// <summary>File size in bytes; 0 for folders.</summary>
    public long Size { get; set; }
    /// <summary>Last write time, Unix milliseconds.</summary>
    public long Modified { get; set; }
}

/// <summary>Answer to a List request.</summary>
public sealed class DirectoryListing
{
    /// <summary>The listed folder; "" for the drive list.</summary>
    public string Path { get; set; } = string.Empty;
    /// <summary>One level up; null at the drive list, "" at a drive root.</summary>
    public string? Parent { get; set; }
    /// <summary>Folders first, then files, each by name.</summary>
    public List<DirectoryEntry> Entries { get; set; } = new();
    /// <summary>Why the folder could not be listed, or null.</summary>
    public string? Error { get; set; }
}
