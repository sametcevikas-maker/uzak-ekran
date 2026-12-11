using System.Text;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class ClipboardProtocolTests
{
    private static ClipboardEnvelope Sample(int imageBytes = 0)
    {
        var e = new ClipboardEnvelope { Origin = "abc", Sequence = 7 };
        e.Snapshot.IsSecret = true;
        e.Snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Text, Encoding.UTF8.GetBytes("Merhaba dünya ığüşöç")));
        e.Snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Html, Encoding.UTF8.GetBytes("<b>Merhaba</b>")));
        if (imageBytes > 0)
        {
            var img = new byte[imageBytes];
            new Random(1).NextBytes(img);
            e.Snapshot.Formats.Add(new ClipboardFormatData(ClipboardMime.Png, img));
        }
        return e;
    }

    [Fact]
    public void EncodeDecode_RoundTrips()
    {
        var original = Sample(1000);
        var decoded = ClipboardSyncProtocol.Decode(ClipboardSyncProtocol.Encode(original));

        Assert.NotNull(decoded);
        Assert.Equal("abc", decoded!.Origin);
        Assert.Equal(7, decoded.Sequence);
        Assert.True(decoded.Snapshot.IsSecret);
        Assert.Equal(3, decoded.Snapshot.Formats.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(original.Snapshot.Formats[i].Mime, decoded.Snapshot.Formats[i].Mime);
            Assert.Equal(original.Snapshot.Formats[i].Data, decoded.Snapshot.Formats[i].Data);
        }
    }

    [Fact]
    public void Decode_RejectsTruncatedAndOversized()
    {
        var payload = ClipboardSyncProtocol.Encode(Sample());
        Assert.Null(ClipboardSyncProtocol.Decode(payload.AsSpan(0, payload.Length - 1)));
        Assert.Null(ClipboardSyncProtocol.Decode(payload, maxBytes: payload.Length - 1));
        Assert.Null(ClipboardSyncProtocol.Decode(new byte[] { 0, 0, 0, 50, 1, 2 }));
        Assert.Null(ClipboardSyncProtocol.Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void Decode_RejectsTrailingBytes()
    {
        var payload = ClipboardSyncProtocol.Encode(Sample());
        Assert.Null(ClipboardSyncProtocol.Decode(payload.Concat(new byte[] { 1 }).ToArray()));
    }

    [Fact]
    public void Frame_SmallPayload_IsSingleSyncMessage()
    {
        var payload = ClipboardSyncProtocol.Encode(Sample());
        var messages = ClipboardSyncProtocol.Frame(payload, 16 * 1024, 1);
        Assert.Single(messages);
        Assert.Equal(ClipboardSyncProtocol.SyncMessageType, messages[0][0]);
        Assert.Equal(payload, messages[0][1..]);
    }

    [Fact]
    public void Frame_LargePayload_ChunksReassembleInAnyOrder()
    {
        var payload = ClipboardSyncProtocol.Encode(Sample(100_000));
        var messages = ClipboardSyncProtocol.Frame(payload, 16 * 1024, 42);
        Assert.True(messages.Count > 1);
        Assert.All(messages, m => Assert.True(m.Length <= 16 * 1024));
        Assert.All(messages, m => Assert.Equal(ClipboardSyncProtocol.ChunkMessageType, m[0]));

        var assembler = new ClipboardChunkAssembler(1_000_000);
        byte[]? result = null;
        foreach (var m in messages.Reverse())
        {
            Assert.Null(result);
            result = assembler.Add(m.AsSpan(1));
        }
        Assert.Equal(payload, result);
    }

    [Fact]
    public void Assembler_DropsTransferOverLimit()
    {
        var payload = new byte[50_000];
        var messages = ClipboardSyncProtocol.Frame(payload, 1024, 3);
        var assembler = new ClipboardChunkAssembler(10_000);
        foreach (var m in messages) Assert.Null(assembler.Add(m.AsSpan(1)));
    }

    [Fact]
    public void Assembler_NewTransferReplacesUnfinishedOne()
    {
        var a = ClipboardSyncProtocol.Frame(new byte[5000], 1024, 1);
        var bPayload = Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray();
        var b = ClipboardSyncProtocol.Frame(bPayload, 1024, 2);
        var assembler = new ClipboardChunkAssembler(1_000_000);

        assembler.Add(a[0].AsSpan(1));
        byte[]? result = null;
        foreach (var m in b) result = assembler.Add(m.AsSpan(1));
        Assert.Equal(bPayload, result);
    }

    [Fact]
    public void Assembler_IgnoresDuplicateChunk()
    {
        var messages = ClipboardSyncProtocol.Frame(new byte[3000], 1024, 9);
        var assembler = new ClipboardChunkAssembler(1_000_000);
        Assert.Null(assembler.Add(messages[0].AsSpan(1)));
        Assert.Null(assembler.Add(messages[0].AsSpan(1)));
        byte[]? result = null;
        foreach (var m in messages.Skip(1)) result = assembler.Add(m.AsSpan(1));
        Assert.Equal(3000, result!.Length);
    }
}
