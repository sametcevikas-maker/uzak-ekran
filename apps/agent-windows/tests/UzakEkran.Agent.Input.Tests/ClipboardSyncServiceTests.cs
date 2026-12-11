using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class ClipboardSyncServiceTests
{
    private sealed class FakeClipboard : IClipboardAccess
    {
        public ClipboardSnapshot Current = new();
        public List<ClipboardSnapshot> Written = new();
        public event Action? Changed;
        public bool Start() => true;
        public void Stop() { }
        public void Dispose() { }
        public ClipboardSnapshot? Read(bool includeImages, bool includeRichText) => Clone(Current);
        public bool Write(ClipboardSnapshot snapshot)
        {
            Written.Add(snapshot);
            Current = Clone(snapshot);
            return true;
        }
        public void UserCopies(ClipboardSnapshot s)
        {
            Current = s;
            Changed?.Invoke();
        }
        private static ClipboardSnapshot Clone(ClipboardSnapshot s)
        {
            var c = new ClipboardSnapshot { IsSecret = s.IsSecret };
            c.Formats.AddRange(s.Formats);
            return c;
        }
    }

    private static ClipboardSnapshot Text(string s, bool secret = false)
    {
        var snap = new ClipboardSnapshot { IsSecret = secret };
        snap.Formats.Add(new ClipboardFormatData(ClipboardMime.Text, Encoding.UTF8.GetBytes(s)));
        return snap;
    }

    private static (ClipboardSyncService svc, FakeClipboard clip, List<byte[]> sent) Create(ClipboardSyncConfig? cfg = null)
    {
        cfg ??= new ClipboardSyncConfig { DebounceMs = 0 };
        var clip = new FakeClipboard();
        var svc = new ClipboardSyncService(NullLogger<ClipboardSyncService>.Instance, Options.Create(cfg), clip);
        var sent = new List<byte[]>();
        svc.MessageReady += m => { lock (sent) sent.Add(m); };
        Assert.True(svc.Start());
        return (svc, clip, sent);
    }

    private static void WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(3);
        while (!condition() && DateTime.UtcNow < until) Thread.Sleep(10);
    }

    private static byte[] Message(ClipboardEnvelope e)
    {
        var payload = ClipboardSyncProtocol.Encode(e);
        return ClipboardSyncProtocol.Frame(payload, 1 << 20, 1)[0];
    }

    [Fact]
    public void LocalCopy_IsSent()
    {
        var (svc, clip, sent) = Create();
        clip.UserCopies(Text("merhaba"));
        WaitFor(() => sent.Count > 0);

        Assert.Single(sent);
        var e = ClipboardSyncProtocol.Decode(sent[0].AsSpan(1))!;
        Assert.Equal(svc.Origin, e.Origin);
        Assert.Equal("merhaba", ClipboardSyncProtocol.GetText(e.Snapshot, ClipboardMime.Text));
    }

    [Fact]
    public void SecretCopy_IsNotSent_ByDefault()
    {
        var (_, clip, sent) = Create();
        clip.UserCopies(Text("hunter2", secret: true));
        Thread.Sleep(200);
        Assert.Empty(sent);
    }

    [Fact]
    public void SecretCopy_IsSent_WhenAllowed()
    {
        var (_, clip, sent) = Create(new ClipboardSyncConfig { DebounceMs = 0, SyncSecrets = true });
        clip.UserCopies(Text("hunter2", secret: true));
        WaitFor(() => sent.Count > 0);
        Assert.True(ClipboardSyncProtocol.Decode(sent[0].AsSpan(1))!.Snapshot.IsSecret);
    }

    [Fact]
    public void RemoteContent_IsWritten_AndItsEchoNotSent()
    {
        var (svc, clip, sent) = Create();
        var msg = Message(new ClipboardEnvelope { Origin = "panel", Sequence = 1, Snapshot = Text("uzaktan") });
        Assert.True(svc.HandleMessage(msg[0], msg.AsSpan(1)));
        Assert.Single(clip.Written);

        // A listener that did not filter our own write would report this change.
        clip.UserCopies(Text("uzaktan"));
        Thread.Sleep(200);
        Assert.Empty(sent);
    }

    [Fact]
    public void RemoteSecret_IsIgnored_ByDefault()
    {
        var (svc, clip, _) = Create();
        var msg = Message(new ClipboardEnvelope { Origin = "p", Sequence = 1, Snapshot = Text("x", secret: true) });
        svc.HandleMessage(msg[0], msg.AsSpan(1));
        Assert.Empty(clip.Written);
    }

    [Fact]
    public void OwnMessageReflectedBack_IsIgnored()
    {
        var (svc, clip, _) = Create();
        var msg = Message(new ClipboardEnvelope { Origin = svc.Origin, Sequence = 1, Snapshot = Text("x") });
        svc.HandleMessage(msg[0], msg.AsSpan(1));
        Assert.Empty(clip.Written);
    }

    [Fact]
    public void ChunkedRemoteImage_IsReassembledAndWritten()
    {
        var (svc, clip, _) = Create();
        var snap = Text("caption");
        var png = ClipboardImageCodec.EncodePng(new byte[200 * 200 * 4], 200, 200);
        var noise = new byte[60_000];
        new Random(5).NextBytes(noise);
        snap.Formats.Add(new ClipboardFormatData(ClipboardMime.Png, png.Concat(noise).ToArray()));
        var payload = ClipboardSyncProtocol.Encode(new ClipboardEnvelope { Origin = "p", Sequence = 1, Snapshot = snap });
        var frames = ClipboardSyncProtocol.Frame(payload, 16 * 1024, 77);
        Assert.True(frames.Count > 1);
        foreach (var f in frames) svc.HandleMessage(f[0], f.AsSpan(1));

        Assert.Single(clip.Written);
        Assert.NotNull(clip.Written[0].Get(ClipboardMime.Png));
    }

    [Fact]
    public void OversizedImage_IsDropped_TextStillSent()
    {
        var (_, clip, sent) = Create(new ClipboardSyncConfig { DebounceMs = 0, MaxPayloadBytes = 1000 });
        var snap = Text("metin");
        snap.Formats.Add(new ClipboardFormatData(ClipboardMime.Png, new byte[5000]));
        clip.UserCopies(snap);
        WaitFor(() => sent.Count > 0);
        var e = ClipboardSyncProtocol.Decode(sent[0].AsSpan(1))!;
        Assert.Null(e.Snapshot.Get(ClipboardMime.Png));
        Assert.NotNull(e.Snapshot.Get(ClipboardMime.Text));
    }

    [Fact]
    public void Request_SendsCurrentClipboard_EvenIfAlreadySent()
    {
        var (svc, clip, sent) = Create();
        clip.UserCopies(Text("a"));
        WaitFor(() => sent.Count == 1);
        svc.HandleMessage(ClipboardSyncService.RequestMessageType, ReadOnlySpan<byte>.Empty);
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public void LegacyText_IsWritten()
    {
        var (svc, clip, _) = Create();
        svc.HandleMessage(ClipboardSyncService.LegacyTextMessageType, Encoding.UTF8.GetBytes("eski panel"));
        Assert.Equal("eski panel", ClipboardSyncProtocol.GetText(clip.Written.Single(), ClipboardMime.Text));
    }

    [Fact]
    public void Disabled_DoesNothing()
    {
        var clip = new FakeClipboard();
        var svc = new ClipboardSyncService(NullLogger<ClipboardSyncService>.Instance,
            Options.Create(new ClipboardSyncConfig { Enabled = false }), clip);
        Assert.False(svc.Start());
        var msg = Message(new ClipboardEnvelope { Origin = "p", Sequence = 1, Snapshot = Text("x") });
        svc.HandleMessage(msg[0], msg.AsSpan(1));
        Assert.Empty(clip.Written);
    }
}
