using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Wire format of the "clipboard" data channel, version 1.
/// </summary>
/// <remarks>
/// Every data-channel message starts with a one-byte message type; this class
/// handles the bytes after it.
/// <para>ClipboardSync (0x24): u32 big-endian header length, UTF-8 JSON header,
/// then the format blobs back to back in header order. The header is
/// <c>{"v":1,"origin":"…","seq":n,"secret":false,"formats":[{"mime":"text/plain","size":n}]}</c>.</para>
/// <para>ClipboardChunk (0x25): u32 transfer id, u32 chunk index, u32 chunk count
/// (all big-endian), then a slice of a ClipboardSync payload. Large payloads are
/// split because browsers and SCTP stacks limit a single message's size.</para>
/// </remarks>
public static class ClipboardSyncProtocol
{
    /// <summary>Message type byte of a complete clipboard payload.</summary>
    public const byte SyncMessageType = 0x24;

    /// <summary>Message type byte of one slice of a large clipboard payload.</summary>
    public const byte ChunkMessageType = 0x25;

    /// <summary>Protocol version written in the header.</summary>
    public const int Version = 1;

    /// <summary>Byte size of the chunk header.</summary>
    public const int ChunkHeaderSize = 12;

    private sealed class Header
    {
        [JsonPropertyName("v")] public int V { get; set; }
        [JsonPropertyName("origin")] public string Origin { get; set; } = string.Empty;
        [JsonPropertyName("seq")] public long Seq { get; set; }
        [JsonPropertyName("secret")] public bool Secret { get; set; }
        [JsonPropertyName("formats")] public List<FormatEntry> Formats { get; set; } = new();
    }

    private sealed class FormatEntry
    {
        [JsonPropertyName("mime")] public string Mime { get; set; } = string.Empty;
        [JsonPropertyName("size")] public int Size { get; set; }
    }

    /// <summary>Encodes an envelope into a ClipboardSync payload (without the type byte).</summary>
    public static byte[] Encode(ClipboardEnvelope envelope)
    {
        var header = new Header
        {
            V = Version,
            Origin = envelope.Origin,
            Seq = envelope.Sequence,
            Secret = envelope.Snapshot.IsSecret,
            Formats = envelope.Snapshot.Formats.Select(f => new FormatEntry { Mime = f.Mime, Size = f.Data.Length }).ToList()
        };
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header);
        var total = 4 + headerBytes.Length + envelope.Snapshot.Formats.Sum(f => f.Data.Length);
        var buffer = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)headerBytes.Length);
        headerBytes.CopyTo(buffer, 4);
        var offset = 4 + headerBytes.Length;
        foreach (var f in envelope.Snapshot.Formats)
        {
            f.Data.CopyTo(buffer, offset);
            offset += f.Data.Length;
        }
        return buffer;
    }

    /// <summary>
    /// Decodes a ClipboardSync payload. Returns null when it is malformed,
    /// from an unknown version, or larger than <paramref name="maxBytes"/>.
    /// </summary>
    public static ClipboardEnvelope? Decode(ReadOnlySpan<byte> payload, int maxBytes = int.MaxValue)
    {
        if (payload.Length < 4 || payload.Length > maxBytes) return null;
        var headerLength = BinaryPrimitives.ReadUInt32BigEndian(payload);
        if (headerLength == 0 || headerLength > payload.Length - 4) return null;

        Header? header;
        try
        {
            header = JsonSerializer.Deserialize<Header>(payload.Slice(4, (int)headerLength));
        }
        catch (JsonException)
        {
            return null;
        }
        if (header == null || header.V != Version || header.Formats == null) return null;

        var envelope = new ClipboardEnvelope
        {
            Origin = header.Origin ?? string.Empty,
            Sequence = header.Seq,
        };
        envelope.Snapshot.IsSecret = header.Secret;

        var offset = 4 + (int)headerLength;
        foreach (var entry in header.Formats)
        {
            if (entry.Size < 0 || entry.Size > payload.Length - offset || string.IsNullOrEmpty(entry.Mime)) return null;
            envelope.Snapshot.Formats.Add(new ClipboardFormatData(entry.Mime, payload.Slice(offset, entry.Size).ToArray()));
            offset += entry.Size;
        }
        return offset == payload.Length ? envelope : null;
    }

    /// <summary>
    /// Returns the data-channel messages (type byte included) that carry
    /// <paramref name="payload"/>: one ClipboardSync message when it fits in
    /// <paramref name="maxMessageSize"/>, otherwise ClipboardChunk messages.
    /// </summary>
    public static IReadOnlyList<byte[]> Frame(byte[] payload, int maxMessageSize, uint transferId)
    {
        if (maxMessageSize <= ChunkHeaderSize + 1)
            throw new ArgumentOutOfRangeException(nameof(maxMessageSize));

        if (payload.Length + 1 <= maxMessageSize)
        {
            var single = new byte[payload.Length + 1];
            single[0] = SyncMessageType;
            payload.CopyTo(single, 1);
            return new[] { single };
        }

        var slice = maxMessageSize - 1 - ChunkHeaderSize;
        var count = (payload.Length + slice - 1) / slice;
        var messages = new List<byte[]>(count);
        for (var i = 0; i < count; i++)
        {
            var start = i * slice;
            var length = Math.Min(slice, payload.Length - start);
            var msg = new byte[1 + ChunkHeaderSize + length];
            msg[0] = ChunkMessageType;
            BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(1), transferId);
            BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(5), (uint)i);
            BinaryPrimitives.WriteUInt32BigEndian(msg.AsSpan(9), (uint)count);
            Buffer.BlockCopy(payload, start, msg, 1 + ChunkHeaderSize, length);
            messages.Add(msg);
        }
        return messages;
    }

    /// <summary>Reads a UTF-8 text representation.</summary>
    public static string? GetText(ClipboardSnapshot snapshot, string mime)
    {
        var f = snapshot.Get(mime);
        return f == null ? null : Encoding.UTF8.GetString(f.Data);
    }
}

/// <summary>
/// Reassembles ClipboardChunk messages into a ClipboardSync payload.
/// Only one transfer is kept at a time: a new transfer id drops a half-received one.
/// </summary>
public sealed class ClipboardChunkAssembler
{
    private readonly int _maxBytes;
    private uint _transferId;
    private byte[]?[]? _parts;
    private int _received;
    private long _bytes;

    /// <summary>Creates an assembler that rejects transfers larger than <paramref name="maxBytes"/>.</summary>
    public ClipboardChunkAssembler(int maxBytes)
    {
        _maxBytes = maxBytes;
    }

    /// <summary>
    /// Adds one ClipboardChunk payload (without the type byte). Returns the
    /// complete ClipboardSync payload once every chunk has arrived, otherwise null.
    /// </summary>
    public byte[]? Add(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < ClipboardSyncProtocol.ChunkHeaderSize) return null;
        var id = BinaryPrimitives.ReadUInt32BigEndian(chunk);
        var index = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
        var count = BinaryPrimitives.ReadUInt32BigEndian(chunk[8..]);
        var data = chunk[ClipboardSyncProtocol.ChunkHeaderSize..];

        // Every chunk but the last is at least one byte, so a valid count can't exceed the size limit.
        if (count == 0 || count > (uint)Math.Max(1, _maxBytes) || index >= count) return null;

        if (_parts == null || id != _transferId || _parts.Length != count)
        {
            _transferId = id;
            _parts = new byte[]?[count];
            _received = 0;
            _bytes = 0;
        }

        if (_parts[index] != null) return null;
        _bytes += data.Length;
        if (_bytes > _maxBytes)
        {
            Reset();
            return null;
        }
        _parts[index] = data.ToArray();
        _received++;
        if (_received < count) return null;

        var result = new byte[_bytes];
        var offset = 0;
        foreach (var part in _parts)
        {
            part!.CopyTo(result, offset);
            offset += part.Length;
        }
        Reset();
        return result;
    }

    /// <summary>Drops any half-received transfer.</summary>
    public void Reset()
    {
        _parts = null;
        _received = 0;
        _bytes = 0;
    }
}
