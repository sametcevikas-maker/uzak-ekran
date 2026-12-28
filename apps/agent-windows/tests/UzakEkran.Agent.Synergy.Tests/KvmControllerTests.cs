using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using Xunit;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>Three computers side by side, A B C, each with its own controller.</summary>
public class KvmControllerTests
{
    private readonly Pc _a = new("a", new ScreenMap([new(0, 0, 1920, 1080, true)]));
    private readonly Pc _b = new("b", new ScreenMap([new(0, 0, 2560, 1440, true)]));
    private readonly Pc _c = new("c", new ScreenMap([new(0, 0, 1280, 720, true)]));

    public KvmControllerTests()
    {
        Pc[] all = [_a, _b, _c];
        foreach (var pc in all)
        {
            pc.Controller.SetDesk(new KvmDesk(pc.Id,
            [
                new("a", "A", true, null, "b", null, null),
                new("b", "B", true, "a", "c", null, null),
                new("c", "C", true, "b", null, null, null),
            ]));
            pc.Controller.SetComputer(true, pc.Screens);
        }
        foreach (var pc in all)
        {
            foreach (var other in all.Where(o => o != pc)) pc.Connect(other);
        }
        Settle();
    }

    [Fact]
    public void The_mouse_crosses_and_comes_back()
    {
        _a.PutCursor(1900, 540);
        Assert.False(_a.Move(15, 0)); // on the screen
        Assert.False(_a.Move(9, 0)); // touches the edge
        Assert.True(_a.Move(10, 0)); // pushes on
        Settle();
        Assert.Equal("b", _a.Controller.Remote);
        Assert.True(_a.Hidden);
        Assert.Equal((0, 720), _b.At);

        Assert.True(_a.Move(100, -20));
        Settle();
        Assert.Equal((100, 700), _b.At);

        Assert.True(_a.Move(-130, 0));
        Settle();
        Assert.Null(_a.Controller.Remote);
        Assert.False(_a.Hidden);
        Assert.Equal((1919, 525), _a.At);
        Assert.False(_a.Move(-10, 0));
        Assert.Equal((1909, 525), _a.At);
    }

    [Fact]
    public void It_goes_on_to_the_next_computer_and_back_through_the_middle()
    {
        GoToB();
        _a.Move(2600, 0);
        Settle();
        Assert.Equal("c", _a.Controller.Remote);
        Assert.Equal((0, 360), _c.At);
        _b.Injected.Clear();
        _a.Button(MouseButton.Left, true);
        Settle();
        Assert.Empty(_b.Injected);
        Assert.Contains("down Left", _c.Injected);
        _a.Button(MouseButton.Left, false);
        _a.Move(-20, 0);
        Settle();
        Assert.Equal("b", _a.Controller.Remote);
        Assert.Equal(2559, _b.At.X);
        Assert.InRange(_b.At.Y, 719, 721); // two roundings
    }

    [Fact]
    public void A_side_without_a_computer_and_a_corner_hold_the_mouse()
    {
        _a.PutCursor(5, 540);
        Assert.False(_a.Move(-500, 0));
        _a.PutCursor(1919, 5);
        Assert.False(_a.Move(50, 0));
        GoToB();
        _a.Move(0, -5000);
        Settle();
        Assert.Equal("b", _a.Controller.Remote);
        Assert.Equal(0, _b.At.Y);
    }

    [Fact]
    public void Dragging_does_not_cross()
    {
        _a.PutCursor(1900, 540);
        _a.Button(MouseButton.Left, true);
        Assert.False(_a.Move(100, 0));
        Assert.False(_a.Move(100, 0));
        _a.Button(MouseButton.Left, false);
        Assert.False(_a.Move(5, 0)); // the push starts anew
        Assert.True(_a.Move(20, 0));
        Settle();

        _a.Button(MouseButton.Left, true);
        _a.Move(-500, 0);
        Settle();
        Assert.Equal("b", _a.Controller.Remote);
        Assert.Equal(0, _b.At.X);
        _a.Button(MouseButton.Left, false);
        _a.Move(-15, 0);
        Assert.Null(_a.Controller.Remote);
    }

    [Fact]
    public void Clicks_wheel_and_keys_go_only_to_the_computer_with_the_mouse()
    {
        GoToB();
        _b.Injected.Clear();
        Assert.True(_a.Button(MouseButton.XButton1, true));
        Assert.True(_a.Button(MouseButton.XButton1, false));
        Assert.True(_a.Controller.Wheel(-120, false));
        Assert.True(_a.Controller.Wheel(120, true));
        Assert.True(_a.Key(0x41, 0x1E, true));
        Assert.True(_a.Key(0x41, 0x1E, false));
        Settle();
        Assert.Equal(["down XButton1", "up XButton1", "wheel -120", "hwheel 120", "key+ 41/1E", "key- 41/1E"], _b.Injected.Where(i => !i.StartsWith("move")));
        Assert.Empty(_a.WindowsKeys);

        GoHome();
        Assert.False(_a.Key(0x41, 0x1E, true));
        Assert.False(_a.Key(0x41, 0x1E, false));
        Assert.False(_a.Controller.Wheel(120, false));
    }

    [Fact]
    public void Volume_keys_stay_and_what_Windows_makes_up_is_dropped()
    {
        GoToB();
        _b.Injected.Clear();
        Assert.False(_a.Key(0xAF, 0x30, true, extended: true));
        Assert.True(_a.Key(0xA2, 0x21D, true)); // the Ctrl of AltGr
        Assert.True(_a.Key(0xA5, 0x38, true, extended: true));
        Assert.True(_a.Key(0xA1, 0x36, true, extended: true)); // the right Shift, as Windows reports it
        Settle();
        Assert.Equal(["key+ A5/38 ext", "key+ A1/36"], _b.Injected);
    }

    [Fact]
    public void A_held_Ctrl_goes_along_and_comes_back()
    {
        _a.PutCursor(1900, 540);
        Assert.False(_a.Key(0xA2, 0x1D, true));
        _a.Move(100, 0);
        Settle();
        Assert.DoesNotContain((ushort)0xA2, _a.WindowsKeys);
        Assert.Contains("key+ A2/1D", _b.Injected);

        _a.Move(-100, 0);
        Settle();
        Assert.Contains((ushort)0xA2, _a.WindowsKeys);
        Assert.Contains("key- A2/1D", _b.Injected);
        Assert.False(_a.Key(0xA2, 0x1D, false));
        Assert.Empty(_a.WindowsKeys);
    }

    [Fact]
    public void Keys_held_over_a_crossing_are_released_where_they_were_pressed()
    {
        _a.PutCursor(1900, 540);
        Assert.False(_a.Key(0x57, 0x11, true)); // W, pressed here
        _a.Move(100, 0);
        Settle();
        Assert.True(_a.Key(0x57, 0x11, true)); // repeats go nowhere
        Assert.False(_a.Key(0x57, 0x11, false));
        Settle();
        Assert.DoesNotContain(_b.Injected, i => i.StartsWith("key"));
        Assert.Empty(_a.WindowsKeys);

        Assert.True(_a.Key(0x44, 0x20, true)); // D, pressed there
        _a.Move(-100, 0);
        Settle();
        Assert.Contains("key- 44/20", _b.Injected);
        Assert.True(_a.Key(0x44, 0x20, true));
        Assert.True(_a.Key(0x44, 0x20, false));
        Assert.False(_a.Key(0x44, 0x20, true)); // a new press counts
    }

    [Fact]
    public void The_shortcut_brings_the_mouse_back_and_stops_the_crossing()
    {
        var told = 0;
        _a.Controller.PausedChanged += () => told++;
        GoToB();
        PressShortcut();
        Settle();
        Assert.True(_a.Controller.Paused);
        Assert.Equal(1, told);
        Assert.Null(_a.Controller.Remote);
        Assert.Equal((1914, 540), _a.At); // where it left
        Assert.Empty(_a.WindowsKeys);
        Assert.Empty(_b.HeldKeys);
        Assert.False(_a.Move(100, 0));

        // Nor does another mouse come in.
        _b.PutCursor(5, 700);
        Assert.False(_b.Move(-100, 0));

        PressShortcut();
        Settle();
        Assert.False(_a.Controller.Paused);
        _a.PutCursor(1919, 540);
        Assert.True(_a.Move(20, 0));
    }

    [Fact]
    public void A_locked_computer_is_not_entered_and_sends_the_mouse_back()
    {
        _b.Controller.SetComputer(false, _b.Screens);
        Settle();
        _a.PutCursor(1900, 540);
        Assert.False(_a.Move(100, 0));

        _b.Controller.SetComputer(true, _b.Screens);
        Settle();
        GoToB();
        _a.Key(0x44, 0x20, true);
        Settle();
        _b.Controller.SetComputer(false, _b.Screens);
        Settle();
        Assert.Null(_a.Controller.Remote);
        Assert.Equal((1914, 540), _a.At);

        // The key-up was lost on the locked desktop: it comes again.
        _b.Injected.Clear();
        _b.Controller.SetComputer(true, _b.Screens);
        Assert.Contains("key- 44/20", _b.Injected);
    }

    [Fact]
    public void Locking_the_computer_with_the_mouse_brings_it_back()
    {
        GoToB();
        _a.Key(0xA2, 0x1D, true);
        Settle();
        _a.Controller.SetComputer(false, _a.Screens);
        Settle();
        Assert.Null(_a.Controller.Remote);
        Assert.Empty(_b.HeldKeys);
        Assert.Empty(_a.WindowsKeys); // its release would not be seen
    }

    [Fact]
    public void A_lost_connection_brings_the_mouse_back_and_lets_go_there()
    {
        GoToB();
        _a.Button(MouseButton.Left, true);
        _a.Key(0x44, 0x20, true);
        Settle();
        _a.Disconnect(_b);
        Assert.Null(_a.Controller.Remote);
        Assert.False(_a.Hidden);
        Assert.Contains("up Left", _b.Injected);
        Assert.Contains("key- 44/20", _b.Injected);
        Assert.True(_a.Button(MouseButton.Left, false)); // Windows here never saw it go down
        Assert.False(_a.Move(100, 0));
    }

    [Fact]
    public void A_silent_computer_gives_the_mouse_back_until_it_is_heard_again()
    {
        GoToB();
        _a.Key(0x44, 0x20, true);
        Settle();
        _a.Links.RaiseSilent("b");
        Assert.Null(_a.Controller.Remote);
        Assert.False(_a.Hidden);
        _a.PutCursor(1914, 540);
        Assert.False(_a.Move(30, 0));

        // B may well hear A all the time.
        Settle();
        Assert.Contains("key- 44/20", _b.Injected);
        _a.Links.RaiseHeard("b");
        GoToB();
        _a.Move(10, 0);
        Settle();
        Assert.Equal(10, _b.At.X);
    }

    [Fact]
    public void A_computer_that_hears_nothing_of_the_mouse_on_it_sends_it_back()
    {
        GoToB();
        _a.Key(0x44, 0x20, true);
        Settle();
        _b.Links.RaiseSilent("a");
        Assert.Contains("key- 44/20", _b.Injected);
        Settle();
        Assert.Null(_a.Controller.Remote);
        _b.Links.RaiseHeard("a");
        GoToB();
    }

    [Fact]
    public void The_person_at_the_other_computer_can_move_its_mouse_too()
    {
        GoToB();
        Assert.False(_b.Move(300, 100));
        Settle();
        _a.Move(10, 0);
        Settle();
        Assert.Equal((310, 820), _b.At);
    }

    [Fact]
    public void Whoever_enters_last_has_the_computer()
    {
        GoToB();
        _c.PutCursor(3, 360);
        Assert.True(_c.Move(-50, 0));
        Settle();
        Assert.Null(_a.Controller.Remote);
        Assert.Equal("b", _c.Controller.Remote);

        // B's own mouse leaves for C, whose mouse is on B.
        _b.PutCursor(2550, 700);
        Assert.True(_b.Move(100, 0));
        Settle();
        Assert.Null(_c.Controller.Remote);
        Assert.Equal("c", _b.Controller.Remote);
        Assert.Equal(0, _c.At.X);
    }

    [Fact]
    public void Two_mice_that_cross_at_once_both_end_up_at_home()
    {
        _a.PutCursor(1919, 500);
        _b.PutCursor(0, 700);
        _a.Move(20, 0);
        _b.Move(-20, 0);
        Settle();
        Assert.Null(_a.Controller.Remote);
        Assert.Null(_b.Controller.Remote);
        Assert.False(_a.Hidden || _b.Hidden);
    }

    private void GoToB()
    {
        _a.PutCursor(1914, 540);
        Assert.True(_a.Move(30, 0));
        Settle();
        Assert.Equal("b", _a.Controller.Remote);
    }

    private void GoHome()
    {
        _a.Move(-5000, 0);
        Settle();
        Assert.Null(_a.Controller.Remote);
    }

    private void PressShortcut()
    {
        (ushort Key, ushort Scan)[] keys = [(0xA2, 0x1D), (0xA4, 0x38), (0xA0, 0x2A), (0x4D, 0x32)];
        foreach (var (key, scan) in keys) _a.Key(key, scan, true);
        Assert.True(_a.Key(0x4D, 0x32, true)); // held, it does not switch again
        foreach (var (key, scan) in keys) _a.Key(key, scan, false);
    }

    /// <summary>Delivers what the computers sent each other.</summary>
    private void Settle()
    {
        for (var any = true; any;) any = _a.Links.Deliver() | _b.Links.Deliver() | _c.Links.Deliver();
    }

    private sealed class Pc : IKvmComputer
    {
        private readonly FakeInput _input;

        public Pc(string id, ScreenMap screens)
        {
            Id = id;
            Screens = screens;
            At = screens.Center;
            Links = new FakeLinks(this);
            _input = new FakeInput(this);
            Controller = new KvmController(this, _input, Links, NullLogger<KvmController>.Instance);
        }

        public string Id { get; }
        public ScreenMap Screens { get; }
        public FakeLinks Links { get; }
        public KvmController Controller { get; }
        public (int X, int Y) At { get; set; }
        public bool Hidden { get; private set; }
        public List<string> Injected => _input.Log;
        /// <summary>The keys that Windows counts as held.</summary>
        public HashSet<ushort> WindowsKeys { get; } = [];
        public HashSet<ushort> HeldKeys => WindowsKeys;

        private bool _button;

        (int X, int Y) IKvmComputer.Cursor => At;
        bool IKvmComputer.ButtonDown => _button;
        bool IKvmComputer.KeyDown(ushort virtualKey) => WindowsKeys.Contains(virtualKey);
        void IKvmComputer.HideCursor() => (Hidden, At) = (true, Screens.Center);
        void IKvmComputer.ShowCursor(int x, int y) => (Hidden, At) = (false, (x, y));
        void IKvmComputer.Listen(KvmController? controller) { }
        (bool, ScreenMap) IKvmComputer.Look() => (true, Screens);

        public void PutCursor(int x, int y) => At = (x, y);

        // As Windows does it: the hook is asked first.
        public bool Move(int dx, int dy)
        {
            var kept = Controller.Moved(At.X + dx, At.Y + dy);
            if (!kept) At = Screens.Clamp(At.X + dx, At.Y + dy);
            return kept;
        }

        public bool Button(MouseButton button, bool down)
        {
            var kept = Controller.Button(button, down);
            if (!kept) _button = down;
            return kept;
        }

        public bool Key(ushort key, ushort scan, bool down, bool extended = false)
        {
            var kept = Controller.Key(key, scan, extended, down);
            if (!kept) SetKey(key, down);
            return kept;
        }

        public void SetKey(ushort key, bool down)
        {
            if (down) WindowsKeys.Add(key);
            else WindowsKeys.Remove(key);
        }

        public void Connect(Pc other)
        {
            Links.Others[other.Id] = other.Links;
            Links.RaiseOpened(other.Id);
        }

        public void Disconnect(Pc other)
        {
            Links.Drop(other.Id);
            other.Links.Drop(Id);
        }
    }

    private sealed class FakeLinks(Pc owner) : IKvmLinks
    {
        private readonly Queue<(string To, object What)> _sent = new();
        public Dictionary<string, FakeLinks> Others { get; } = [];

        public event Action<string>? Opened;
        public event Action<string>? Closed;
        public event Action<string>? Silent;
        public event Action<string>? Heard;
        public event Action<string, KvmEvent>? Received;
        public event Action<string, int, int>? Pointed;

        public void Send(string id, KvmEvent e) => _sent.Enqueue((id, e));
        public void Point(string id, int x, int y) => _sent.Enqueue((id, (x, y)));

        public void RaiseOpened(string id) => Opened?.Invoke(id);
        public void RaiseSilent(string id) => Silent?.Invoke(id);
        public void RaiseHeard(string id) => Heard?.Invoke(id);

        public void Drop(string id)
        {
            Others.Remove(id);
            Closed?.Invoke(id);
        }

        public bool Deliver()
        {
            var any = _sent.Count > 0;
            while (_sent.TryDequeue(out var sent))
            {
                if (!Others.TryGetValue(sent.To, out var other)) continue;
                if (sent.What is KvmEvent e) other.Received?.Invoke(owner.Id, KvmEvent.Parse(e.Encode())!);
                else if (sent.What is (int x, int y)) other.Pointed?.Invoke(owner.Id, x, y);
            }
            return any;
        }
    }

    private sealed class FakeInput(Pc owner) : IInputInjection
    {
        public List<string> Log { get; } = [];

        public void InjectMouseMove(int x, int y, bool absolute = true)
        {
            Assert.True(absolute);
            owner.At = (x, y);
            Log.Add($"move {x},{y}");
        }

        public void InjectMouseDown(MouseButton button) => Log.Add($"down {button}");
        public void InjectMouseUp(MouseButton button) => Log.Add($"up {button}");
        public void InjectMouseWheel(int delta, bool horizontal = false) => Log.Add($"{(horizontal ? "hwheel" : "wheel")} {delta}");
        public void InjectKeyDown(int keyCode, int scanCode = 0, bool extended = false) => Key('+', keyCode, scanCode, extended);
        public void InjectKeyUp(int keyCode, int scanCode = 0, bool extended = false) => Key('-', keyCode, scanCode, extended);

        private void Key(char way, int key, int scan, bool extended)
        {
            owner.SetKey((ushort)key, way == '+');
            Log.Add($"key{way} {key:X2}/{scan:X2}{(extended ? " ext" : "")}");
        }

        public void InjectText(string text) => throw new NotSupportedException();
        public void InjectKeyPress(int keyCode, int scanCode = 0, bool extended = false, int delayMs = 50) => throw new NotSupportedException();
        public void InjectHotkey(int[] modifiers, int key) => throw new NotSupportedException();
        public Task SetClipboardTextAsync(string text) => throw new NotSupportedException();
        public Task<string> GetClipboardTextAsync() => throw new NotSupportedException();
        public Task SetClipboardImageAsync(byte[] imageData) => throw new NotSupportedException();
        public Task<byte[]?> GetClipboardImageAsync() => throw new NotSupportedException();
        public InputStatistics GetStatistics() => new();
        public void Dispose() { }
    }
}
