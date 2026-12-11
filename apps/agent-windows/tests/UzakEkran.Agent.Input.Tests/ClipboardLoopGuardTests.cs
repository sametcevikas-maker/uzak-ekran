using System.Text;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class ClipboardLoopGuardTests
{
    private static ClipboardSnapshot Text(string s)
    {
        var snap = new ClipboardSnapshot();
        snap.Formats.Add(new ClipboardFormatData(ClipboardMime.Text, Encoding.UTF8.GetBytes(s)));
        return snap;
    }

    private static ClipboardEnvelope Remote(string origin, long seq, string text) =>
        new() { Origin = origin, Sequence = seq, Snapshot = Text(text) };

    [Fact]
    public void OwnOrigin_IsNeverApplied()
    {
        var guard = new ClipboardLoopGuard("me");
        Assert.False(guard.TryAcceptRemote(Remote("me", 1, "x")));
        Assert.False(guard.TryAcceptRemote(Remote("", 1, "x")));
    }

    [Fact]
    public void DuplicateAndStaleSequences_AreDropped()
    {
        var guard = new ClipboardLoopGuard("me");
        Assert.True(guard.TryAcceptRemote(Remote("peer", 5, "a")));
        Assert.False(guard.TryAcceptRemote(Remote("peer", 5, "a")));
        Assert.False(guard.TryAcceptRemote(Remote("peer", 4, "b")));
        Assert.True(guard.TryAcceptRemote(Remote("peer", 6, "b")));
        Assert.True(guard.TryAcceptRemote(Remote("other", 1, "c")));
    }

    [Fact]
    public void EchoOfAppliedContent_IsNotSentBack_ButLaterCopyIs()
    {
        var guard = new ClipboardLoopGuard("me");
        Assert.True(guard.TryAcceptRemote(Remote("peer", 1, "hello")));

        // The change notification caused by writing "hello".
        Assert.Null(guard.TryCreateOutgoing(Text("hello")));

        // The user copies something else, then "hello" again: both go out.
        Assert.NotNull(guard.TryCreateOutgoing(Text("other")));
        Assert.NotNull(guard.TryCreateOutgoing(Text("hello")));
    }

    [Fact]
    public void RepeatedNotificationsForOneCopy_SendOnce()
    {
        var guard = new ClipboardLoopGuard("me");
        var first = guard.TryCreateOutgoing(Text("x"));
        Assert.NotNull(first);
        Assert.Equal("me", first!.Origin);
        Assert.Null(guard.TryCreateOutgoing(Text("x")));
    }

    [Fact]
    public void Sequence_Increases()
    {
        var guard = new ClipboardLoopGuard("me");
        var a = guard.TryCreateOutgoing(Text("a"))!;
        var b = guard.TryCreateOutgoing(Text("b"))!;
        var c = guard.CreateForRequest(Text("b"));
        Assert.True(a.Sequence < b.Sequence && b.Sequence < c.Sequence);
    }

    [Fact]
    public void TwoGuards_DoNotPingPong()
    {
        // Simulates two agents connected to each other.
        var a = new ClipboardLoopGuard("A");
        var b = new ClipboardLoopGuard("B");

        var fromA = a.TryCreateOutgoing(Text("copy"))!;
        Assert.True(b.TryAcceptRemote(fromA));
        // B writes it, and its clipboard listener fires.
        Assert.Null(b.TryCreateOutgoing(Text("copy")));
    }

    [Fact]
    public void EmptySnapshot_IsNotSent()
    {
        Assert.Null(new ClipboardLoopGuard("me").TryCreateOutgoing(new ClipboardSnapshot()));
    }
}
