using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using UzakEkran.Agent.Synergy;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Tests;

/// <summary>Two agents with real connections between them; only the control plane is played.</summary>
public class KvmServiceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task The_mouse_of_one_computer_works_on_the_other_until_that_one_is_gone()
    {
        using var a = new Pc("pc-a", 1920, 1080);
        using var b = new Pc("pc-b", 2560, 1440);
        Join(a, b);
        await Until(() => a.Linked("pc-b") && b.Linked("pc-a"), "the computers find each other");

        // The status of the other one may come a moment later.
        await Until(() => a.Move(1919, 540, 100, 0), "the mouse crosses");
        Assert.True(a.Hidden);
        await Until(() => b.Log.Contains("move 0,720"), "it comes in over there");

        a.Controller!.Key(0x41, 0x1E, false, true);
        a.Controller.Key(0x41, 0x1E, false, false);
        a.Controller.Button(MouseButton.Left, true);
        await Until(() => b.Log.Contains("down Left"), "keys and clicks arrive");
        Assert.Equal(["key+ 41", "key- 41", "down Left"], b.Log.Where(l => !l.StartsWith("move")));
        Assert.Empty(a.Log);

        var took = new List<double>();
        for (var i = 1; i <= 200; i++)
        {
            var clock = Stopwatch.StartNew();
            var before = b.Moves;
            a.Move(960, 540, i % 2 == 0 ? 5 : -4, 0);
            while (b.Moves == before && clock.ElapsedMilliseconds < 1000) Thread.SpinWait(50);
            took.Add(clock.Elapsed.TotalMilliseconds);
            await Task.Delay(5);
        }
        took.Sort();
        output.WriteLine($"a move takes {took[100]:F2} ms, 95% under {took[190]:F2} ms, at most {took[^1]:F2} ms");
        Assert.True(took[100] < 20, $"median {took[100]} ms");

        b.Dispose();
        await Until(() => !a.Hidden, "the mouse comes back");
        await Until(() => !a.Linked("pc-b"), "the panel learns of it");
    }

    [Fact]
    public async Task A_computer_taken_off_the_desk_is_let_go()
    {
        using var a = new Pc("pc-a", 1920, 1080);
        using var b = new Pc("pc-b", 1920, 1080);
        Join(a, b);
        await Until(() => a.Linked("pc-b") && b.Linked("pc-a"), "the computers find each other");
        await Until(() => a.Move(1919, 540, 100, 0), "the mouse crosses");
        Assert.NotNull(a.Controller);

        // Only one of them needs to hear of it.
        a.Service.SetDesk(Json("""{"self":"pc-a","computers":[]}"""));
        Assert.False(a.Hidden);
        Assert.Null(a.Controller);
        await Until(() => !b.Linked("pc-a"), "the other one notices");
    }

    [Fact]
    public async Task They_connect_again_by_themselves()
    {
        using var a = new Pc("pc-a", 1920, 1080);
        var b = new Pc("pc-b", 1920, 1080);
        Join(a, b);
        await Until(() => a.Linked("pc-b") && b.Linked("pc-a"), "the computers find each other");
        b.Dispose(); // its agent restarts; the desk stays as it is
        await Until(() => !a.Linked("pc-b"), "it is gone");
        using var again = new Pc("pc-b", 1920, 1080);
        Wire(a, again);
        again.Service.SetDesk(Desk("pc-b"));
        await Until(() => a.Linked("pc-b") && again.Linked("pc-a"), "they find each other again");
    }

    [Fact]
    public void Tells_the_control_plane_its_monitors()
    {
        using var a = new Pc("pc-a", 1920, 1080);
        var info = JsonSerializer.Serialize(a.Service.Info());
        Assert.Equal("""{"type":"kvm-info","screens":[{"x":0,"y":0,"width":1920,"height":1080,"primary":true}],"paused":false,"linked":[]}""", info);
        a.Service.SetDesk(Desk("pc-a"));

        // Ctrl+Alt+Shift+M stops the crossing, and the panel shows that.
        var told = new ManualResetEventSlim();
        a.Service.InfoChanged += told.Set;
        a.Keys.UnionWith([0xA0, 0xA2, 0xA4]);
        Assert.True(a.Controller!.Key(0x4D, 0x32, false, true));
        Assert.True(told.Wait(5000));
        Assert.Contains("\"paused\":true", JsonSerializer.Serialize(a.Service.Info()));
    }

    private static void Join(Pc a, Pc b)
    {
        Wire(a, b);
        a.Service.SetDesk(Desk("pc-a"));
        b.Service.SetDesk(Desk("pc-b"));
    }

    private static void Wire(Pc a, Pc b)
    {
        a.Peer = b;
        b.Peer = a;
    }

    private static JsonElement Desk(string self) => Json($$"""
        {"self":"{{self}}","computers":[
          {"id":"pc-a","name":"A","online":true,"left":"","right":"pc-b","up":"","down":""},
          {"id":"pc-b","name":"B","online":true,"left":"pc-a","right":"","up":"","down":""}]}
        """);

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private static async Task Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > 20_000) Assert.Fail($"not within 20 s: {what}");
            await Task.Delay(10);
        }
    }

    private sealed class Pc : IKvmComputer, IInputInjection
    {
        private readonly string _id;
        private readonly ScreenMap _screens;
        private int _x, _y;

        public Pc(string id, int width, int height)
        {
            _id = id;
            _screens = new ScreenMap([new(0, 0, width, height, true)]);
            Service = new KvmService(this, this, Options.Create(new NetworkConfig { StunServers = "", IceIncludeAllInterfaces = true }),
                Options.Create(new InputConfig()), NullLoggerFactory.Instance, inRemoteDesktop: () => false);
            Service.SignalReady += (to, payload) => ThreadPool.QueueUserWorkItem(_ =>
            {
                if (Peer?._id == to) Peer.Service.Signal(_id, payload);
            });
            Service.StartAsync(default).Wait();
        }

        public KvmService Service { get; }
        public Pc? Peer { get; set; }
        public KvmController? Controller { get; private set; }
        public bool Hidden { get; private set; }
        public ConcurrentQueue<string> Log { get; } = new();
        public HashSet<ushort> Keys { get; } = [];
        public volatile int Moves;

        public bool Linked(string id) => JsonSerializer.SerializeToElement(Service.Info()).GetProperty("linked").EnumerateArray().Any(l => l.GetString() == id);

        /// <summary>A person moves the mouse by this much from there.</summary>
        public bool Move(int x, int y, int dx, int dy)
        {
            (_x, _y) = (x, y);
            return Controller!.Moved(x + dx, y + dy);
        }

        (int X, int Y) IKvmComputer.Cursor => (_x, _y);
        bool IKvmComputer.ButtonDown => false;
        bool IKvmComputer.KeyDown(ushort virtualKey) => Keys.Contains(virtualKey);
        void IKvmComputer.HideCursor() => Hidden = true;
        void IKvmComputer.ShowCursor(int x, int y) => Hidden = false;
        void IKvmComputer.Listen(KvmController? controller) => Controller = controller;
        (bool Usable, ScreenMap Screens) IKvmComputer.Look() => (true, _screens);

        public void InjectMouseMove(int x, int y, bool absolute = true)
        {
            Log.Enqueue($"move {x},{y}");
            Moves++;
        }

        public void InjectMouseDown(MouseButton button) => Log.Enqueue($"down {button}");
        public void InjectMouseUp(MouseButton button) => Log.Enqueue($"up {button}");
        public void InjectMouseWheel(int delta, bool horizontal = false) => Log.Enqueue($"wheel {delta}");
        public void InjectKeyDown(int keyCode, int scanCode = 0, bool extended = false) => Log.Enqueue($"key+ {keyCode:X2}");
        public void InjectKeyUp(int keyCode, int scanCode = 0, bool extended = false) => Log.Enqueue($"key- {keyCode:X2}");
        public void InjectText(string text) { }
        public void InjectKeyPress(int keyCode, int scanCode = 0, bool extended = false, int delayMs = 50) { }
        public void InjectHotkey(int[] modifiers, int key) { }
        public Task SetClipboardTextAsync(string text) => Task.CompletedTask;
        public Task<string> GetClipboardTextAsync() => Task.FromResult(string.Empty);
        public Task SetClipboardImageAsync(byte[] imageData) => Task.CompletedTask;
        public Task<byte[]?> GetClipboardImageAsync() => Task.FromResult<byte[]?>(null);
        public InputStatistics GetStatistics() => new();
        public void Dispose() => Service.Dispose();
    }
}
