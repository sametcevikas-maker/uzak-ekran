using UzakEkran.Agent.Core.Abstractions;
using Xunit;

namespace UzakEkran.Agent.Synergy.Tests;

public class EventStreamTests
{
    private sealed class End
    {
        public readonly List<object> Got = [];
        public readonly EventStream Stream;
        public End() => Stream = new EventStream(Got.Add, (x, y) => Got.Add((x, y)));
    }

    private static KeyEvent Key(int n) => new((ushort)n, (ushort)n, false, true);

    [Fact]
    public void Every_event_survives_its_bytes()
    {
        KvmEvent[] all =
        [
            new StatusEvent(true, new ScreenMap([new(0, 0, 1920, 1080, true), new(-1440, -400, 1440, 2560)])),
            new StatusEvent(false, ScreenMap.Empty),
            new EnterEvent(-5, 700),
            new LeaveEvent(),
            new ButtonEvent(MouseButton.XButton2, true, 10, -20),
            new WheelEvent(-120, true),
            new KeyEvent(0xA5, 0x38, true, false),
        ];
        foreach (var e in all) Assert.Equal(e, KvmEvent.Parse(e.Encode()));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 99, 1, 2 })] // of a later version
    [InlineData(new byte[] { 1, 1, 200, 0 })] // says more monitors than it has
    [InlineData(new byte[] { 4, 77, 1, 0, 0, 0, 0, 0, 0, 0, 0 })] // no such button
    [InlineData(new byte[] { 6, 1 })]
    public void Bytes_that_are_no_event_are_passed_over(byte[] data) => Assert.Null(KvmEvent.Parse(data));

    [Fact]
    public void Broken_packets_do_not_throw()
    {
        var (a, b) = (new End(), new End());
        a.Stream.Send(Key(1));
        a.Stream.Send(new StatusEvent(true, new ScreenMap([new(0, 0, 10, 10)])));
        var packet = a.Stream.Next(0)!;
        for (var length = 0; length < packet.Length; length++) b.Stream.Received(packet[..length]);
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var broken = (byte[])packet.Clone();
            broken[random.Next(broken.Length)] = (byte)random.Next(256);
            new End().Stream.Received(broken);
        }
    }

    [Fact]
    public void Quiet_ends_send_a_sign_of_life_and_events_leave_at_once()
    {
        var a = new End().Stream;
        Assert.NotNull(a.Next(1000));
        Assert.Null(a.Next(1000 + EventStream.KeepAliveMs - 1));
        Assert.NotNull(a.Next(1000 + EventStream.KeepAliveMs));

        a.Send(Key(1));
        Assert.Equal(0, a.DueIn(1251));
        Assert.NotNull(a.Next(1251));
        Assert.Equal(EventStream.RepeatMs, a.DueIn(1251));
        a.Point(1, 1);
        Assert.NotNull(a.Next(1252));
        a.Point(2, 2);
        Assert.Null(a.Next(1253)); // a fast mouse is thinned out
        Assert.NotNull(a.Next(1252 + EventStream.PointerMs));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 2)]
    [InlineData(60, 3)]
    public void Everything_arrives_once_and_in_order_over_a_bad_network(int lostPercent, int seed)
    {
        var random = new Random(seed);
        var (a, b) = (new End(), new End());
        var onWay = new List<(long At, End To, byte[] Packet)>();
        const int count = 400;
        var sent = 0;
        for (long now = 0; now < 60_000 && b.Got.OfType<KeyEvent>().Count() < count; now++)
        {
            if (sent < count && random.Next(3) == 0)
            {
                a.Stream.Send(Key(++sent));
                a.Stream.Point(sent, sent);
            }
            foreach (var (from, to) in new[] { (a, b), (b, a) })
            {
                if (from.Stream.Next(now) is { } packet && random.Next(100) >= lostPercent)
                {
                    // Some overtake others, and some come twice.
                    onWay.Add((now + random.Next(1, 30), to, packet));
                    if (random.Next(10) == 0) onWay.Add((now + random.Next(1, 60), to, packet));
                }
            }
            foreach (var due in onWay.Where(p => p.At <= now).ToList())
            {
                onWay.Remove(due);
                due.To.Stream.Received(due.Packet);
            }
        }

        Assert.Equal(Enumerable.Range(1, count), b.Got.OfType<KeyEvent>().Select(k => (int)k.VirtualKey));
        // A position never shows before the events that came before it, nor after later ones.
        var last = 0;
        foreach (var got in b.Got)
        {
            if (got is KeyEvent key) last = key.VirtualKey;
            else if (got is (int x, int _)) Assert.Equal(last, x);
        }
        Assert.Contains(b.Got, g => g is (int, int));
    }
}
