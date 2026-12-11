using System.Text;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

/// <summary>
/// The panel's TypeScript encoder (apps/panel/src/lib/clipboard/protocol.ts) is tested
/// against the same bytes in apps/panel/tests/clipboard-protocol.test.mjs. If either
/// side changes the wire format, one of the two tests fails.
/// </summary>
public class ClipboardInteropTests
{
    private const string FixtureHex =
        "000000757b2276223a312c226f726967696e223a226f31222c22736571223a332c22736563726574223a66616c73652c22666f726d617473223a5b7b226d696d65223a22746578742f706c61696e222c2273697a65223a367d2c7b226d696d65223a22696d6167652f706e67222c2273697a65223a337d5d7dc59e7520c49f010203";

    [Fact]
    public void Encode_MatchesPanelFixture()
    {
        var e = new ClipboardEnvelope { Origin = "o1", Sequence = 3 };
        e.Snapshot.Formats.Add(new ClipboardFormatData("text/plain", Encoding.UTF8.GetBytes("Şu ğ")));
        e.Snapshot.Formats.Add(new ClipboardFormatData("image/png", new byte[] { 1, 2, 3 }));
        Assert.Equal(FixtureHex, Convert.ToHexString(ClipboardSyncProtocol.Encode(e)).ToLowerInvariant());
    }

    [Fact]
    public void Decode_PanelFixture()
    {
        var e = ClipboardSyncProtocol.Decode(Convert.FromHexString(FixtureHex))!;
        Assert.Equal("o1", e.Origin);
        Assert.Equal(3, e.Sequence);
        Assert.Equal("Şu ğ", ClipboardSyncProtocol.GetText(e.Snapshot, ClipboardMime.Text));
    }
}
