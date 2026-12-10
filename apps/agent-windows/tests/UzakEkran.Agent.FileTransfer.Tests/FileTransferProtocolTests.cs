using UzakEkran.Agent.FileTransfer;
using Xunit;

namespace UzakEkran.Agent.FileTransfer.Tests;

public class FileTransferProtocolTests
{
    private const string Id = "00112233445566778899aabbccddeeff";

    // Same bytes as the panel's tests/filetransfer.test.mjs FIXTURES: both sides must agree.
    public static IEnumerable<object[]> Fixtures() => new[]
    {
        new object[] { FileTransferProtocol.Offer(Id, 5_000_000_000, "Şu.txt"), "4000112233445566778899aabbccddeeff000000012a05f2000007c59e752e747874" },
        new object[] { FileTransferProtocol.Accept(Id, 65536), "4100112233445566778899aabbccddeeff0000000000010000" },
        new object[] { FileTransferProtocol.Chunk(Id, 16, new byte[] { 1, 2, 3 }), "4200112233445566778899aabbccddeeff0000000000000010010203" },
        new object[] { FileTransferProtocol.Ack(Id, 19), "4300112233445566778899aabbccddeeff0000000000000013" },
        new object[] { FileTransferProtocol.Result(Id, FileTransferStatus.NotFound, "yok"), "4500112233445566778899aabbccddeeff050003796f6b" },
        new object[] { FileTransferProtocol.Control(FileMessageType.Cancel, Id), "4600112233445566778899aabbccddeeff" },
        new object[] { FileTransferProtocol.PathRequest(FileMessageType.Download, Id, @"C:\a.txt"), "4900112233445566778899aabbccddeeff0008433a5c612e747874" },
        new object[] { FileTransferProtocol.PathRequest(FileMessageType.List, Id, ""), "4a00112233445566778899aabbccddeeff0000" },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Encode_matches_shared_fixture(byte[] actual, string expectedHex)
    {
        Assert.Equal(expectedHex, Convert.ToHexString(actual).ToLowerInvariant());
    }

    [Fact]
    public void Decode_reads_every_field()
    {
        var offer = FileTransferProtocol.Decode(FileTransferProtocol.Offer(Id, 5_000_000_000, "Şu.txt"))!;
        Assert.Equal(FileMessageType.Offer, offer.Type);
        Assert.Equal(Id, offer.Id);
        Assert.Equal(5_000_000_000, offer.Size);
        Assert.Equal("Şu.txt", offer.Text);

        var chunk = FileTransferProtocol.Decode(FileTransferProtocol.Chunk(Id, 16, new byte[] { 1, 2, 3 }))!;
        Assert.Equal(16, chunk.Offset);
        Assert.Equal(new byte[] { 1, 2, 3 }, chunk.Data);

        var result = FileTransferProtocol.Decode(FileTransferProtocol.Result(Id, FileTransferStatus.NotFound, "yok"))!;
        Assert.Equal(FileTransferStatus.NotFound, result.Status);
        Assert.Equal("yok", result.Text);

        var hash = Enumerable.Repeat((byte)7, 32).ToArray();
        Assert.Equal(hash, FileTransferProtocol.Decode(FileTransferProtocol.Complete(Id, hash))!.Data);
    }

    [Fact]
    public void Listing_uses_the_panel_field_names()
    {
        var bytes = FileTransferProtocol.Listing(Id, new DirectoryListing
        {
            Path = @"C:\",
            Parent = "",
            Entries = { new DirectoryEntry { Name = "a", Path = @"C:\a", Dir = true, Modified = 1 } },
        });
        var json = System.Text.Encoding.UTF8.GetString(bytes, 17, bytes.Length - 17);
        Assert.Equal("{\"path\":\"C:\\\\\",\"parent\":\"\",\"entries\":[{\"name\":\"a\",\"path\":\"C:\\\\a\",\"dir\":true,\"size\":0,\"modified\":1}],\"error\":null}", json);
        Assert.Equal(@"C:\a", FileTransferProtocol.Decode(bytes)!.Listing!.Entries[0].Path);
    }

    [Fact]
    public void Malformed_messages_decode_to_null()
    {
        Assert.Null(FileTransferProtocol.Decode(new byte[] { 0x40, 1, 2 }));
        var badStatus = new byte[20];
        badStatus[0] = 0x45;
        badStatus[17] = 99;
        Assert.Null(FileTransferProtocol.Decode(badStatus));
        var truncatedName = FileTransferProtocol.Offer(Id, 1, "abc")[..^1];
        Assert.Null(FileTransferProtocol.Decode(truncatedName));
        Assert.False(FileTransferProtocol.IsProtocolMessage(0x10));
        Assert.True(FileTransferProtocol.IsProtocolMessage(0x42));
    }
}
