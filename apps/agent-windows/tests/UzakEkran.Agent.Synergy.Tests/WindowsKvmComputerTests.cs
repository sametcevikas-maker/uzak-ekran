using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Input;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// The real hooks on the desktop of the computer that runs the tests. Injected input stands
/// in for a person's hand; the other computer only writes down what it is sent.
/// </summary>
public class WindowsKvmComputerTests(ITestOutputHelper output)
{
    [SkippableFact]
    public void The_real_cursor_stops_at_the_edge_and_its_moves_go_to_the_other_computer()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        using var computer = new WindowsKvmComputer(NullLogger<WindowsKvmComputer>.Instance, injectedToo: true);
        IKvmComputer pc = computer;
        var (usable, screens) = computer.Look();
        output.WriteLine($"usable {usable}, screens {string.Join(", ", screens.Screens)}, cursor {pc.Cursor}");
        if (Environment.GetEnvironmentVariable("UZEK_EXPECT_DESKTOP") == "1")
            Assert.True(usable && screens.Any, "this machine should have a usable desktop");
        Skip.IfNot(usable && screens.Any, "no desktop");

        using var input = new InputInjector(NullLogger<InputInjector>.Instance, Options.Create(new InputConfig()));
        var links = new Recorder();
        var controller = new KvmController(computer, input, links, NullLogger<KvmController>.Instance);
        controller.SetComputer(true, screens);
        controller.SetDesk(new KvmDesk("a",
        [
            new("a", "A", true, null, "b", null, null),
            new("b", "B", true, "a", null, null, null),
        ]));
        links.Open("b", new StatusEvent(true, new ScreenMap([new(0, 0, 2560, 1440, true)])));
        computer.Listen(controller);
        try
        {
            var (edgeX, edgeY) = screens.Enter(Side.Right, 0.5);
            input.InjectMouseMove(edgeX - 20, edgeY);
            Until(() => pc.Cursor == (edgeX - 20, edgeY), "the cursor goes to the edge");
            Assert.Null(controller.Remote);

            input.InjectMouseMove(200, 0, absolute: false);
            Until(() => controller.Remote == "b", "the mouse crosses");
            Until(() => pc.Cursor == screens.Center, "the cursor is parked");
            var entered = Assert.IsType<EnterEvent>(links.Events.Last());
            Assert.Equal(0, entered.X);
            Assert.InRange(entered.Y, 719, 721);

            // While it is there, Windows here sees neither moves nor clicks nor keys.
            var before = links.Last;
            input.InjectMouseMove(40, 10, absolute: false);
            Until(() => links.Last.X > before.X && links.Last.Y > before.Y, "the move arrives there");
            Assert.Equal(screens.Center, pc.Cursor);
            links.Events.Clear();
            input.InjectMouseDown(MouseButton.XButton2);
            input.InjectMouseUp(MouseButton.XButton2);
            input.InjectMouseWheel(-120);
            input.InjectMouseWheel(120, horizontal: true);
            input.InjectKeyDown(0x7C, 0x64);
            Until(() => links.Events.Count == 5, "clicks, wheels and keys arrive there");
            Assert.False(pc.KeyDown(0x7C));
            input.InjectKeyUp(0x7C, 0x64);
            input.InjectKeyDown(0x13, 0x45);
            input.InjectKeyUp(0x13, 0x45);
            Until(() => links.Events.Count == 8, "the keys come up");
            Assert.Equal(
            [
                new ButtonEvent(MouseButton.XButton2, true, links.Last.X, links.Last.Y),
                new ButtonEvent(MouseButton.XButton2, false, links.Last.X, links.Last.Y),
                new WheelEvent(-120, false),
                new WheelEvent(120, true),
                new KeyEvent(0x7C, 0x64, false, true),
                new KeyEvent(0x7C, 0x64, false, false),
            ], links.Events.Take(6));
            Assert.Equal([0x13, 0x13], links.Events.Skip(6).Cast<KeyEvent>().Select(k => (int)k.VirtualKey));

            Measure(input, links);

            input.InjectMouseMove(-5000, 0, absolute: false);
            Until(() => controller.Remote == null, "the mouse comes back");
            Until(() => pc.Cursor.X == edgeX, "the cursor is at the edge again");
            input.InjectMouseMove(-50, 0, absolute: false);
            Until(() => pc.Cursor.X < edgeX, "the cursor moves here again");

            computer.Listen(null);
            input.InjectMouseMove(edgeX, edgeY);
            input.InjectMouseMove(300, 0, absolute: false);
            Thread.Sleep(300);
            Assert.Null(controller.Remote);
            Assert.Equal(edgeX, pc.Cursor.X);
        }
        finally
        {
            computer.Listen(null);
        }
    }

    /// <summary>How long a move takes from SendInput to the connection.</summary>
    private void Measure(InputInjector input, Recorder links)
    {
        var took = new List<double>();
        for (var i = 0; i < 100; i++)
        {
            var before = links.Moves;
            var clock = Stopwatch.StartNew();
            input.InjectMouseMove(i % 2 == 0 ? 3 : -3, 0, absolute: false);
            while (links.Moves == before && clock.ElapsedMilliseconds < 1000) Thread.SpinWait(50);
            took.Add(clock.Elapsed.TotalMilliseconds);
        }
        took.Sort();
        output.WriteLine($"a move takes {took[50]:F2} ms, 95% under {took[95]:F2} ms, at most {took[^1]:F2} ms");
        Assert.True(took[50] < 50, $"median {took[50]} ms");
    }

    private static void Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > 5000) Assert.Fail($"not within 5 s: {what}");
            Thread.Sleep(5);
        }
    }

    private sealed class Recorder : IKvmLinks
    {
        public List<KvmEvent> Events { get; } = [];
        public (int X, int Y) Last { get; private set; }
        public volatile int Moves;

        public event Action<string>? Opened;
        public event Action<string>? Closed { add { } remove { } }
        public event Action<string>? Silent { add { } remove { } }
        public event Action<string>? Heard { add { } remove { } }
        public event Action<string, KvmEvent>? Received;
        public event Action<string, int, int>? Pointed { add { } remove { } }

        public void Open(string id, StatusEvent status)
        {
            Opened?.Invoke(id);
            Received?.Invoke(id, status);
            Events.Clear();
        }

        public void Send(string id, KvmEvent e) => Events.Add(e);

        public void Point(string id, int x, int y)
        {
            Last = (x, y);
            Moves++;
        }
    }
}
