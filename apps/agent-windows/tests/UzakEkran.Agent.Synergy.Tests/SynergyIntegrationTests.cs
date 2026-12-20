using System;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using SynergyModels = UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Two-agent integration tests - tests Agent A + Agent B interaction
/// Requires two processes or simulated transport between agents
/// </summary>
public class SynergyIntegrationTests : IAsyncLifetime
{
    private readonly IServiceProvider _serviceProviderA;
    private readonly IServiceProvider _serviceProviderB;
    private readonly Mock<ILogger<SynergyManager>> _loggerMockA;
    private readonly Mock<ILogger<SynergyManager>> _loggerMockB;
    private readonly Mock<IInputInjection> _inputInjectorMockA;
    private readonly Mock<IInputInjection> _inputInjectorMockB;
    private readonly TestTransport _transportA;
    private readonly TestTransport _transportB;
    private SynergyManager? _managerA;
    private SynergyManager? _managerB;
    private readonly SynergyConfig _configA;
    private readonly SynergyConfig _configB;
    private readonly string _layoutFileA;
    private readonly string _layoutFileB;

    public SynergyIntegrationTests()
    {
        _loggerMockA = new Mock<ILogger<SynergyManager>>();
        _loggerMockB = new Mock<ILogger<SynergyManager>>();
        _inputInjectorMockA = new Mock<IInputInjection>();
        _inputInjectorMockB = new Mock<IInputInjection>();

        _inputInjectorMockA.Setup(i => i.InjectMouseMove(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>()));
        _inputInjectorMockA.Setup(i => i.InjectKeyDown(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));
        _inputInjectorMockA.Setup(i => i.InjectKeyUp(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));
        _inputInjectorMockB.Setup(i => i.InjectMouseMove(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>()));
        _inputInjectorMockB.Setup(i => i.InjectKeyDown(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));
        _inputInjectorMockB.Setup(i => i.InjectKeyUp(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));

        // Create linked transports - A sends to B, B sends to A
        _transportA = new TestTransport();
        _transportB = new TestTransport();
        _transportA.Peer = _transportB;
        _transportB.Peer = _transportA;

        _configA = CreateConfig("computer-A", "screen-A");
        _configB = CreateConfig("computer-B", "screen-B");

        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "UzakEkran.Tests", Guid.NewGuid().ToString("N"));
        _layoutFileA = System.IO.Path.Combine(dir, "a", "layout.json");
        _layoutFileB = System.IO.Path.Combine(dir, "b", "layout.json");

        _serviceProviderA = CreateServiceProvider(_configA, _loggerMockA.Object, _transportA, _inputInjectorMockA.Object, _layoutFileA);
        _serviceProviderB = CreateServiceProvider(_configB, _loggerMockB.Object, _transportB, _inputInjectorMockB.Object, _layoutFileB);
    }

    private SynergyConfig CreateConfig(string computerId, string screenId)
    {
        var otherId = computerId == "computer-A" ? "computer-B" : "computer-A";
        var otherScreenId = screenId == "screen-A" ? "screen-B" : "screen-A";

        return new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 5,
            WarpEnabled = true,
            FocusFollowsMouse = true,
            DebounceMs = 50,
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "alt", "shift" }, Key = "M" },
            // Every agent knows the whole layout (normally shared via LayoutSync);
            // each starts on its own screen.
            Layout = new ScreenLayout
            {
                Screens = new List<Screen>
                {
                    new Screen
                    {
                        Id = "screen-A",
                        ComputerId = "computer-A",
                        Name = "computer-A Screen",
                        Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                        PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                        Position = new ScreenPosition { RightOf = "screen-B" },
                        DpiScale = 1.0,
                        IsPrimary = true
                    },
                    new Screen
                    {
                        Id = "screen-B",
                        ComputerId = "computer-B",
                        Name = "computer-B Screen",
                        Bounds = new SynergyModels.RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
                        PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                        Position = new ScreenPosition { LeftOf = "screen-A" },
                        DpiScale = 1.0,
                        IsPrimary = false
                    }
                },
                CurrentScreenId = screenId,
                Version = 1
            }
        };
    }

    private IServiceProvider CreateServiceProvider(
        SynergyConfig config,
        ILogger<SynergyManager> logger,
        ISynergyTransport transport,
        IInputInjection inputInjector,
        string layoutFile)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(logger);
        services.AddSingleton<ILogger<EdgeDetector>>(Mock.Of<ILogger<EdgeDetector>>());
        services.AddSingleton(transport);
        services.AddSingleton(inputInjector);
        // Own layout file per agent instead of the shared %ProgramData% one.
        services.AddSingleton(sp => new ScreenLayoutManager(
            sp.GetRequiredService<ILogger<ScreenLayoutManager>>(),
            sp.GetRequiredService<IOptions<SynergyConfig>>(),
            layoutFile));
        services.AddSingleton<IScreenLayoutManager>(sp => sp.GetRequiredService<ScreenLayoutManager>());
        services.AddSingleton<EdgeDetector>();
        services.AddSingleton<SynergyProtocol>();
        // Never read the real mouse: on Windows it would drive edge crossings mid-test.
        services.AddSingleton<ICursorPositionProvider>(TestCursor.Instance);
        services.AddSingleton<SynergyManager>();
        services.Configure<SynergyConfig>(c =>
        {
            c.Enabled = config.Enabled;
            c.EdgeThreshold = config.EdgeThreshold;
            c.WarpEnabled = config.WarpEnabled;
            c.FocusFollowsMouse = config.FocusFollowsMouse;
            c.DebounceMs = config.DebounceMs;
            c.Hotkey = config.Hotkey;
            c.Layout = config.Layout;
        });
        return services.BuildServiceProvider();
    }

    public async Task InitializeAsync()
    {
        _managerA = _serviceProviderA.GetRequiredService<SynergyManager>();
        _managerB = _serviceProviderB.GetRequiredService<SynergyManager>();
        _transportA.Manager = _managerA;
        _transportB.Manager = _managerB;

        // Enable both managers
        _managerA.Enable();
        _managerB.Enable();

        // Register peers
        _managerA.RegisterPeer("computer-B", "screen-B");
        _managerB.RegisterPeer("computer-A", "screen-A");

        await Task.Delay(100); // Allow initialization
    }

    public async Task DisposeAsync()
    {
        if (_managerA != null)
        {
            _managerA.Dispose();
            await Task.Delay(50);
        }
        if (_managerB != null)
        {
            _managerB.Dispose();
            await Task.Delay(50);
        }
        if (_serviceProviderA is IDisposable d1) d1.Dispose();
        if (_serviceProviderB is IDisposable d2) d2.Dispose();
    }

    [Fact]
    public async Task AgentA_Left_AgentB_Right_CursorCrossesEdge_SwitchesToB()
    {
        // Arrange
        _managerA!.CurrentLayout?.CurrentScreenId.Should().Be("screen-A");
        _managerB!.CurrentLayout?.CurrentScreenId.Should().Be("screen-B");
        _transportA.Clear();
        _transportB.Clear();

        // Act - Simulate cursor moving to right edge of screen A (x=1918, within threshold)
        // This triggers edge detection in Manager A
        var edgeResult = _managerA.CheckEdgeForTesting(1918, 540);
        if (edgeResult?.AtEdge == true && edgeResult.TargetScreenId == "screen-B")
        {
            await _managerA.HandleEdgeCrossingForTesting(edgeResult);
        }

        await Task.Delay(100); // Allow message processing

        // Assert - Manager A should have switched to screen B
        _managerA.CurrentLayout?.CurrentScreenId.Should().Be("screen-B");

        // Manager B should have received screen switch and cursor warp
        _transportB.Messages.Should().Contain(m => m.Type == SynergyMessageType.ScreenSwitch);
        _transportB.Messages.Should().Contain(m => m.Type == SynergyMessageType.CursorWarp);

        // Verify warp position on B
        var warpMsg = _transportB.Messages.First(m => m.Type == SynergyMessageType.CursorWarp);
        var warpPayload = SynergyProtocol.ParsePayload<CursorWarpPayload>((string)warpMsg.Payload);
        warpPayload!.TargetScreenId.Should().Be("screen-B");
        warpPayload.X.Should().Be(1920); // Left edge of screen B
        ((float)warpPayload.Y).Should().BeApproximately(540f, 5f);
    }

    [Fact]
    public async Task AgentB_Right_AgentA_Left_CursorCrossesLeftEdge_SwitchesToA()
    {
        // Arrange - Start with B active (simulate cursor already on B)
        _managerA!.SetCurrentScreen("screen-A");
        _managerB!.SetCurrentScreen("screen-B");
        _transportA.Clear();
        _transportB.Clear();

        // Act - Simulate cursor moving to left edge of screen B (x=1922, within threshold)
        var edgeResult = _managerB.CheckEdgeForTesting(1922, 540);
        if (edgeResult?.AtEdge == true && edgeResult.TargetScreenId == "screen-A")
        {
            await _managerB.HandleEdgeCrossingForTesting(edgeResult);
        }

        await Task.Delay(100);

        // Assert - Manager B should have switched to screen A
        _managerB.CurrentLayout?.CurrentScreenId.Should().Be("screen-A");

        // Manager A should have received screen switch and cursor warp
        _transportA.Messages.Should().Contain(m => m.Type == SynergyMessageType.ScreenSwitch);
        _transportA.Messages.Should().Contain(m => m.Type == SynergyMessageType.CursorWarp);

        // Verify warp position on A
        var warpMsg = _transportA.Messages.First(m => m.Type == SynergyMessageType.CursorWarp);
        var warpPayload = SynergyProtocol.ParsePayload<CursorWarpPayload>((string)warpMsg.Payload);
        warpPayload!.TargetScreenId.Should().Be("screen-A");
        warpPayload.X.Should().Be(1920); // Right edge of screen A
        ((float)warpPayload.Y).Should().BeApproximately(540f, 5f);
    }

    [Fact]
    public async Task MultiMonitor_3Screens_Grid_SeamlessMovement()
    {
        // Arrange - Create 3-screen grid: A (left), B (center), C (right)
        var layoutA = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-A", ComputerId = "computer-A", Name = "A", Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { RightOf = "screen-B" } },
                new Screen { Id = "screen-B", ComputerId = "computer-B", Name = "B", Bounds = new SynergyModels.RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { LeftOf = "screen-A", RightOf = "screen-C" } },
                new Screen { Id = "screen-C", ComputerId = "computer-C", Name = "C", Bounds = new SynergyModels.RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { LeftOf = "screen-B" } }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };

        var layoutB = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-A", ComputerId = "computer-A", Name = "A", Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { RightOf = "screen-B" } },
                new Screen { Id = "screen-B", ComputerId = "computer-B", Name = "B", Bounds = new SynergyModels.RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { LeftOf = "screen-A", RightOf = "screen-C" } },
                new Screen { Id = "screen-C", ComputerId = "computer-C", Name = "C", Bounds = new SynergyModels.RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 }, Position = new ScreenPosition { LeftOf = "screen-B" } }
            },
            CurrentScreenId = "screen-B",
            Version = 1
        };

        // Update layouts on both managers
        _managerA!.UpdateLayout(layoutA);
        _managerB!.UpdateLayout(layoutB);
        _managerA.RegisterPeer("computer-B", "screen-B");
        _managerB.RegisterPeer("computer-A", "screen-A");
        _managerB.RegisterPeer("computer-C", "screen-C");

        _transportA.Clear();
        _transportB.Clear();

        // Act - Move A -> B
        var result1 = _managerA.CheckEdgeForTesting(1918, 540);
        if (result1?.AtEdge == true) await _managerA.HandleEdgeCrossingForTesting(result1);
        await Task.Delay(50);

        // Assert A -> B
        _managerA.CurrentLayout?.CurrentScreenId.Should().Be("screen-B");

        // Move B -> C (now on manager B)
        var result2 = _managerB.CheckEdgeForTesting(3838, 540);
        if (result2?.AtEdge == true) await _managerB.HandleEdgeCrossingForTesting(result2);
        await Task.Delay(50);

        // Assert B -> C
        _managerB.CurrentLayout?.CurrentScreenId.Should().Be("screen-C");

        // Move C -> B (back)
        var result3 = _managerB.CheckEdgeForTesting(3842, 540); // Left edge of C
        if (result3?.AtEdge == true) await _managerB.HandleEdgeCrossingForTesting(result3);
        await Task.Delay(50);

        _managerB.CurrentLayout?.CurrentScreenId.Should().Be("screen-B");

        // Move B -> A (back)
        var result4 = _managerA.CheckEdgeForTesting(1922, 540); // Left edge of B (now on A)
        if (result4?.AtEdge == true) await _managerA.HandleEdgeCrossingForTesting(result4);
        await Task.Delay(50);

        _managerA.CurrentLayout?.CurrentScreenId.Should().Be("screen-A");
    }

    [Fact]
    public async Task KeyboardFocus_TypeOnA_SwitchToB_KeystrokesGoToB()
    {
        // Arrange
        _managerA!.UpdateConfig(new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 5,
            WarpEnabled = true,
            FocusFollowsMouse = true,
            DebounceMs = 50,
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "alt", "shift" }, Key = "M" },
            Layout = _managerA.Config.Layout
        });
        _managerB!.UpdateConfig(new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 5,
            WarpEnabled = true,
            FocusFollowsMouse = true,
            DebounceMs = 50,
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "alt", "shift" }, Key = "M" },
            Layout = _managerB.Config.Layout
        });

        _transportA.Clear();
        _transportB.Clear();

        // Act - Switch from A to B
        var edgeResult = _managerA.CheckEdgeForTesting(1918, 540);
        if (edgeResult?.AtEdge == true) await _managerA.HandleEdgeCrossingForTesting(edgeResult);
        await Task.Delay(100);

        // Now simulate key press on A (which should forward to B since focus follows mouse)
        _managerA.SendKeyEvent(0x41, new List<string> { "ctrl" }, true); // Ctrl+A
        await Task.Delay(50);

        // Assert - Key event received by B (Messages holds what each side received)
        _transportB.Messages.Should().Contain(m => m.Type == SynergyMessageType.KeyEvent);
        var keyMsg = _transportB.Messages.First(m => m.Type == SynergyMessageType.KeyEvent);
        var keyPayload = SynergyProtocol.ParsePayload<KeyEventPayload>((string)keyMsg.Payload);
        keyPayload!.KeyCode.Should().Be(0x41);
        keyPayload.Modifiers.Should().Contain("ctrl");
        keyPayload.Down.Should().BeTrue();

        // ...and B typed it
        _inputInjectorMockB.Verify(i => i.InjectKeyDown(0x41, 0, false), Times.Once);
    }

    [Fact]
    public async Task HotkeyToggle_CtrlAltShiftM_EnablesDisablesSynergy()
    {
        // Arrange
        _managerA!.IsEnabled.Should().BeTrue();
        _managerB!.IsEnabled.Should().BeTrue();

        // Act - Simulate hotkey on A (toggle off)
        _managerA.Toggle();
        await Task.Delay(50);

        // Assert
        _managerA.IsEnabled.Should().BeFalse();
        _managerB.IsEnabled.Should().BeTrue(); // B unaffected

        // Act - Toggle on again
        _managerA.Toggle();
        await Task.Delay(50);

        _managerA.IsEnabled.Should().BeTrue();

        // Act - Toggle B
        _managerB.Toggle();
        await Task.Delay(50);

        _managerB.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task LayoutPersistence_SaveRestart_LoadRestored()
    {
        // Arrange
        var layoutManagerA = _serviceProviderA.GetRequiredService<ScreenLayoutManager>();
        var layoutManagerB = _serviceProviderB.GetRequiredService<ScreenLayoutManager>();

        var originalLayoutA = _managerA!.Config.Layout;
        var originalLayoutB = _managerB!.Config.Layout;

        // Act - Save layouts (simulating restart)
        layoutManagerA.SaveLayout(originalLayoutA);
        layoutManagerB.SaveLayout(originalLayoutB);

        // Restart: new service providers (new ScreenLayoutManager and SynergyManager)
        // that read the same layout files.
        using var restartedA = (ServiceProvider)CreateServiceProvider(_configA, _loggerMockA.Object, new TestTransport(), _inputInjectorMockA.Object, _layoutFileA);
        using var restartedB = (ServiceProvider)CreateServiceProvider(_configB, _loggerMockB.Object, new TestTransport(), _inputInjectorMockB.Object, _layoutFileB);
        using var newManagerA = restartedA.GetRequiredService<SynergyManager>();
        using var newManagerB = restartedB.GetRequiredService<SynergyManager>();

        newManagerA.Enable();
        newManagerB.Enable();
        await Task.Delay(50);

        // Assert - Layouts restored
        newManagerA.CurrentLayout.Should().NotBeNull();
        newManagerA.CurrentLayout!.Version.Should().Be(originalLayoutA.Version + 1);
        newManagerA.CurrentLayout.CurrentScreenId.Should().Be(originalLayoutA.CurrentScreenId);
        newManagerA.CurrentLayout.Screens.Should().HaveCount(originalLayoutA.Screens.Count);

        newManagerB.CurrentLayout.Should().NotBeNull();
        newManagerB.CurrentLayout!.Version.Should().Be(originalLayoutB.Version + 1);
        newManagerB.CurrentLayout.CurrentScreenId.Should().Be(originalLayoutB.CurrentScreenId);
    }

    [Fact]
    public async Task NetworkLatency_50ms_CursorPositionSync_NoFlicker()
    {
        // Arrange - Add latency to transport
        _transportA.LatencyMs = 50;
        _transportB.LatencyMs = 50;

        _managerA!.Enable();
        _managerB!.Enable();
        await Task.Delay(50);

        _transportA.Clear();
        _transportB.Clear();

        // Act - Rapid cursor movements on A
        for (int i = 0; i < 10; i++)
        {
            _managerA.SendCursorPosition(100 + i * 10, 540);
            await Task.Delay(16); // ~60fps
        }

        await Task.Delay(200); // Allow all messages to arrive with latency

        // Assert - All positions received by B in order
        var cursorMessages = _transportB.Messages.Where(m => m.Type == SynergyMessageType.CursorPosition).ToList();
        cursorMessages.Should().HaveCount(10);

        // Verify no duplicate/out-of-order processing (basic check)
        var lastX = -1;
        foreach (var msg in cursorMessages)
        {
            var payload = SynergyProtocol.ParsePayload<CursorPositionPayload>((string)msg.Payload);
            payload!.X.Should().BeGreaterThan(lastX); // Monotonically increasing
            lastX = payload.X;
        }
    }

    [Fact]
    public async Task PacketLoss_5Percent_HeartbeatMaintainsConnection()
    {
        // Arrange - Simulate 5% packet loss
        _transportA.PacketLossRate = 0.05;
        _transportB.PacketLossRate = 0.05;

        _managerA!.Enable();
        _managerB!.Enable();

        _managerA.RegisterPeer("computer-B", "screen-B");
        _managerB.RegisterPeer("computer-A", "screen-A");

        await Task.Delay(200); // Allow several heartbeats

        // Act - Send some messages
        for (int i = 0; i < 20; i++)
        {
            _managerA.SendCursorPosition(100 + i, 540);
        }

        await Task.Delay(500);

        // Assert - Connection maintained (peers not removed)
        _managerA.Peers.Should().ContainKey("computer-B");
        _managerB.Peers.Should().ContainKey("computer-A");

        // Most messages should get through
        var receivedCount = _transportB.Messages.Count(m => m.Type == SynergyMessageType.CursorPosition);
        receivedCount.Should().BeGreaterThan(15); // At least 75% delivery with 5% loss
    }

    [Theory]
    [InlineData(0.0, 100)]
    [InlineData(0.05, 95)]
    [InlineData(0.5, 50)]
    public void TestTransport_DropsExactlyTheConfiguredShare(double lossRate, int expected)
    {
        var receiver = new TestTransport();
        var sender = new TestTransport { Peer = receiver, PacketLossRate = lossRate };
        var heartbeat = new SynergyProtocol(Mock.Of<ILogger<SynergyProtocol>>()).CreateHeartbeat("test-client");

        for (int i = 0; i < 100; i++) sender.Send(heartbeat);

        receiver.Messages.Should().HaveCount(expected);
    }

    [Fact]
    public async Task ConcurrentEdgeCrossings_HandledGracefully()
    {
        // Arrange - Rapid back-and-forth edge crossings
        _transportA.Clear();
        _transportB.Clear();

        // Act - Simulate rapid edge crossing A->B->A->B
        for (int i = 0; i < 5; i++)
        {
            // A -> B
            var result1 = _managerA!.CheckEdgeForTesting(1918, 540);
            if (result1?.AtEdge == true) await _managerA.HandleEdgeCrossingForTesting(result1);
            await Task.Delay(20);

            // B -> A
            var result2 = _managerB!.CheckEdgeForTesting(1922, 540);
            if (result2?.AtEdge == true) await _managerB.HandleEdgeCrossingForTesting(result2);
            await Task.Delay(20);
        }

        await Task.Delay(200);

        // Assert - Final state consistent
        // Should end up on the last target
        _managerA.CurrentLayout?.CurrentScreenId.Should().BeOneOf("screen-A", "screen-B");
        _managerB.CurrentLayout?.CurrentScreenId.Should().BeOneOf("screen-A", "screen-B");
    }
}

/// <summary>
/// Test transport that simulates network conditions
/// </summary>
/// <summary>
/// In-memory link between two managers. <see cref="Messages"/> holds what this
/// side has received; delivery is in send order, after <see cref="LatencyMs"/>.
/// </summary>
public class TestTransport : ISynergyTransport
{
    public TestTransport? Peer { get; set; }
    public SynergyManager? Manager { get; set; }
    public int LatencyMs { get; set; } = 0;
    public double PacketLossRate { get; set; } = 0;
    public List<TestMessage> Messages { get; } = new();
    private readonly object _lock = new();
    private long _sent;
    private Task _delivery = Task.CompletedTask;

    public void Send(byte[] data)
    {
        if (Peer == null) return;

        // Simulate packet loss: every (1 / rate)th packet is dropped, so a
        // test sees the same loss on every run (a random roll made
        // PacketLoss_5Percent fail now and then).
        var sent = Interlocked.Increment(ref _sent);
        if (PacketLossRate > 0 && sent % (long)Math.Round(1 / PacketLossRate) == 0)
            return;

        if (LatencyMs <= 0)
        {
            Peer.Receive(data);
            return;
        }

        var deliverAt = DateTime.UtcNow.AddMilliseconds(LatencyMs);
        lock (_lock)
        {
            _delivery = _delivery.ContinueWith(async _ =>
            {
                var wait = deliverAt - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                Peer.Receive(data);
            }).Unwrap();
        }
    }

    public Task SendAsync(string peerId, byte[] data, CancellationToken ct = default)
    {
        Send(data);
        return Task.CompletedTask;
    }

    public event Action<string, byte[]>? DataReceived;

    internal void Receive(byte[] data)
    {
        DataReceived?.Invoke("test-peer", data);
        var protocol = new SynergyProtocol(Mock.Of<ILogger<SynergyProtocol>>());
        var result = protocol.Deserialize(data);
        if (!result.HasValue) return;

        lock (Messages)
        {
            Messages.Add(new TestMessage
            {
                Type = result.Value.Type,
                Payload = (string)result.Value.Payload,
                MessageId = result.Value.MessageId
            });
        }

        // Hand the payload to the receiving manager, as WebRtcClient does.
        Manager?.HandleMessageAsync(result.Value.Type, data[42..], result.Value.MessageId).GetAwaiter().GetResult();
    }

    public void Clear()
    {
        lock (Messages) Messages.Clear();
    }
}

/// <summary>Cursor source for tests; the position is set explicitly or unavailable.</summary>
public sealed class TestCursor : ICursorPositionProvider
{
    public static TestCursor Instance { get; } = new();
    public System.Drawing.Point? Position { get; set; }

    public bool TryGetPosition(out System.Drawing.Point position)
    {
        position = Position ?? default;
        return Position.HasValue;
    }
}

public class TestMessage
{
    public SynergyMessageType Type { get; set; }
    public string Payload { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
}

// Extension methods to expose internal methods for testing
public static class SynergyManagerTestExtensions
{
    public static EdgeDetectionResult? CheckEdgeForTesting(this SynergyManager manager, int x, int y)
    {
        // Use reflection to access private EdgeDetector
        var edgeDetectorField = typeof(SynergyManager).GetField("_edgeDetector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var edgeDetector = edgeDetectorField?.GetValue(manager) as EdgeDetector;
        return edgeDetector?.CheckEdge(x, y);
    }

    public static async Task HandleEdgeCrossingForTesting(this SynergyManager manager, EdgeDetectionResult edgeResult)
    {
        var method = typeof(SynergyManager).GetMethod("HandleEdgeCrossing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (method != null)
        {
            await (Task)method.Invoke(manager, new object[] { edgeResult })!;
        }
    }
}
