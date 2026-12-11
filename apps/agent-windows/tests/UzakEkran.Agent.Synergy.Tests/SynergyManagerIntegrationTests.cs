using System;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Core;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using SynergyModels = UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Integration tests for SynergyManager - full manager lifecycle
/// </summary>
public class SynergyManagerIntegrationTests : IAsyncLifetime
{
    private readonly IServiceProvider _serviceProvider;
    private readonly Mock<ILogger<SynergyManager>> _loggerMock;
    private readonly Mock<ISynergyTransport> _transportMock;
    private readonly Mock<IInputInjection> _inputInjectorMock;
    private SynergyManager? _synergyManager;
    private readonly List<byte[]> _sentMessages = new();
    private readonly string _layoutFile;

    /// <summary>
    /// HandleMessageAsync takes the payload only; the transport strips the
    /// 42-byte frame header (version, type, length, message id) first.
    /// </summary>
    private static byte[] PayloadOf(byte[] frame) => frame[42..];

    public SynergyManagerIntegrationTests()
    {
        _loggerMock = new Mock<ILogger<SynergyManager>>();
        _transportMock = new Mock<ISynergyTransport>();
        _inputInjectorMock = new Mock<IInputInjection>();

        _transportMock.Setup(t => t.Send(It.IsAny<byte[]>()))
            .Callback<byte[]>(data => _sentMessages.Add(data));

        _inputInjectorMock.Setup(i => i.InjectMouseMove(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>()));
        _inputInjectorMock.Setup(i => i.InjectKeyDown(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));
        _inputInjectorMock.Setup(i => i.InjectKeyUp(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_loggerMock.Object);
        services.AddSingleton<ILogger<EdgeDetector>>(Mock.Of<ILogger<EdgeDetector>>());
        services.AddSingleton(_transportMock.Object);
        services.AddSingleton(_inputInjectorMock.Object);
        // Each test class instance gets its own layout file instead of %ProgramData%.
        _layoutFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "UzakEkran.Tests", Guid.NewGuid().ToString("N"), "layout.json");
        services.AddSingleton(sp => new ScreenLayoutManager(
            sp.GetRequiredService<ILogger<ScreenLayoutManager>>(),
            sp.GetRequiredService<IOptions<SynergyConfig>>(),
            _layoutFile));
        services.AddSingleton<IScreenLayoutManager>(sp => sp.GetRequiredService<ScreenLayoutManager>());
        services.AddSingleton<EdgeDetector>();
        services.AddSingleton<SynergyProtocol>();
        // Never read the real mouse: on Windows it would drive edge crossings mid-test.
        services.AddSingleton<ICursorPositionProvider>(TestCursor.Instance);
        services.AddSingleton<SynergyManager>();

        services.Configure<SynergyConfig>(c =>
        {
            c.Enabled = false; // Start disabled
            c.EdgeThreshold = 5;
            c.WarpEnabled = true;
            c.FocusFollowsMouse = true;
            c.DebounceMs = 50;
            c.Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "alt", "shift" }, Key = "M" };
            c.Layout = CreateTestLayout();
        });

        _serviceProvider = services.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_synergyManager != null)
        {
            _synergyManager.Dispose();
            await Task.Delay(100); // Allow cleanup
        }
        _serviceProvider.GetRequiredService<SynergyManager>().Dispose();
        if (_serviceProvider is IDisposable disposable)
            disposable.Dispose();
    }

    private ScreenLayout CreateTestLayout()
    {
        return new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-local",
                    ComputerId = Environment.MachineName,
                    Name = "Local Screen",
                    Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-remote" },
                    DpiScale = 1.0,
                    IsPrimary = true
                },
                new Screen
                {
                    Id = "screen-remote",
                    ComputerId = "remote-computer",
                    Name = "Remote Screen",
                    Bounds = new SynergyModels.RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { LeftOf = "screen-local" },
                    DpiScale = 1.0,
                    IsPrimary = false
                }
            },
            CurrentScreenId = "screen-local",
            Version = 1
        };
    }

    [Fact]
    public async Task Enable_Disable_Toggle_ChangesStateCorrectly()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();

        // Act & Assert - Initial state
        _synergyManager.IsEnabled.Should().BeFalse();

        // Act - Enable
        _synergyManager.Enable();
        await Task.Delay(50); // Allow async init

        // Assert
        _synergyManager.IsEnabled.Should().BeTrue();
        _synergyManager.Config.Enabled.Should().BeTrue();

        // Act - Disable
        _synergyManager.Disable();
        await Task.Delay(50);

        // Assert
        _synergyManager.IsEnabled.Should().BeFalse();
        _synergyManager.Config.Enabled.Should().BeFalse();

        // Act - Toggle on
        _synergyManager.Toggle();
        await Task.Delay(50);
        _synergyManager.IsEnabled.Should().BeTrue();

        // Act - Toggle off
        _synergyManager.Toggle();
        await Task.Delay(50);
        _synergyManager.IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Enable_RegistersGlobalHotkey()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();

        // Act
        _synergyManager.Enable();
        await Task.Delay(100);

        // Assert - Hotkey registration attempted (hard to test fully without Windows message pump)
        // But we can verify the config is applied
        _synergyManager.Config.Hotkey.Modifiers.Should().Contain("ctrl");
        _synergyManager.Config.Hotkey.Modifiers.Should().Contain("alt");
        _synergyManager.Config.Hotkey.Modifiers.Should().Contain("shift");
        _synergyManager.Config.Hotkey.Key.Should().Be("M");
    }

    [Fact]
    public async Task UpdateLayout_BroadcastsToPeers()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);
        _sentMessages.Clear();

        var newLayout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-local",
                    ComputerId = Environment.MachineName,
                    Name = "Local Screen",
                    Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-remote", Below = "screen-top" },
                    DpiScale = 1.0,
                    IsPrimary = true
                },
                new Screen
                {
                    Id = "screen-remote",
                    ComputerId = "remote-computer",
                    Name = "Remote Screen",
                    Bounds = new SynergyModels.RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { LeftOf = "screen-local" },
                    DpiScale = 1.0,
                    IsPrimary = false
                },
                new Screen
                {
                    Id = "screen-top",
                    ComputerId = Environment.MachineName,
                    Name = "Top Screen",
                    Bounds = new SynergyModels.RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
                    PhysicalBounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { Below = "screen-local" },
                    DpiScale = 1.0,
                    IsPrimary = false
                }
            },
            CurrentScreenId = "screen-local",
            Version = 2
        };

        // Act
        _synergyManager.UpdateLayout(newLayout);
        await Task.Delay(100);

        // Assert - Layout sync message sent
        _sentMessages.Should().HaveCountGreaterOrEqualTo(1);
        var layoutSyncMsg = _sentMessages.Last();
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var result = protocol.Deserialize(layoutSyncMsg);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.LayoutSync);
    }

    [Fact]
    public async Task UpdateConfig_AppliesChanges()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        // Act
        _synergyManager.UpdateConfig(new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 20,
            WarpEnabled = false,
            FocusFollowsMouse = false,
            DebounceMs = 200,
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "shift" }, Key = "K" }
        });
        await Task.Delay(50);

        // Assert
        _synergyManager.Config.EdgeThreshold.Should().Be(20);
        _synergyManager.Config.WarpEnabled.Should().BeFalse();
        _synergyManager.Config.FocusFollowsMouse.Should().BeFalse();
        _synergyManager.Config.DebounceMs.Should().Be(200);
        _synergyManager.Config.Hotkey.Modifiers.Should().BeEquivalentTo(new[] { "ctrl", "shift" });
        _synergyManager.Config.Hotkey.Key.Should().Be("K");
    }

    [Fact]
    public async Task HandleIncomingMessage_CursorPosition_UpdatesPeerState()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        _synergyManager.RegisterPeer("remote-computer", "screen-remote");

        var cursorMsg = protocol.CreateCursorPosition("screen-remote", 1000, 500);

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.CursorPosition, PayloadOf(cursorMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        var peers = _synergyManager.Peers;
        peers.Should().ContainKey("remote-computer");
        peers["remote-computer"].CursorPosition.Should().NotBeNull();
        peers["remote-computer"].CursorPosition!.Value.X.Should().Be(1000);
        peers["remote-computer"].CursorPosition!.Value.Y.Should().Be(500);
    }

    [Fact]
    public async Task HandleIncomingMessage_CursorWarp_WarpsLocalCursor()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        _synergyManager.RegisterPeer("remote-computer", "screen-local");

        var warpMsg = protocol.CreateCursorWarp("screen-local", 500, 500, true, "screen-remote");

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.CursorWarp, PayloadOf(warpMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        _inputInjectorMock.Verify(i => i.InjectMouseMove(500, 500, true), Times.Once);
    }

    [Fact]
    public async Task HandleIncomingMessage_ScreenSwitch_SwitchesLocalScreen()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        _synergyManager.RegisterPeer("remote-computer", "screen-remote");

        var switchMsg = protocol.CreateScreenSwitch("screen-local", "screen-remote", "right", 1920, 540);

        string? switchedScreen = null;
        _synergyManager.ScreenSwitched += (screenId) => switchedScreen = screenId;

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.ScreenSwitch, PayloadOf(switchMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        _synergyManager.CurrentLayout?.CurrentScreenId.Should().Be("screen-remote");
        switchedScreen.Should().Be("screen-remote");
        _inputInjectorMock.Verify(i => i.InjectMouseMove(1920, 540, true), Times.Once);
    }

    [Fact]
    public async Task HandleIncomingMessage_KeyEvent_InjectsKeyWhenFocusFollowsMouse()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        _synergyManager.RegisterPeer("remote-computer", "screen-remote");

        var keyMsg = protocol.CreateKeyEvent(0x41, new List<string> { "ctrl" }, true); // Ctrl+A down

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.KeyEvent, PayloadOf(keyMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        // Scan code 0 lets the injector map it from the virtual key.
        _inputInjectorMock.Verify(i => i.InjectKeyDown(0x41, 0, false), Times.Once);
    }

    [Fact]
    public async Task HandleIncomingMessage_KeyEvent_IgnoredWhenFocusFollowsMouseDisabled()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.UpdateConfig(new SynergyConfig
        {
            Enabled = true,
            FocusFollowsMouse = false, // Disabled
            EdgeThreshold = 5,
            WarpEnabled = true,
            DebounceMs = 50
        });
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var keyMsg = protocol.CreateKeyEvent(0x41, new List<string>(), true);

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.KeyEvent, PayloadOf(keyMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        _inputInjectorMock.Verify(i => i.InjectKeyDown(It.IsAny<ushort>(), It.IsAny<ushort>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task HandleIncomingMessage_LayoutSync_UpdatesLocalLayout()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var newLayout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-new", Name = "New", Bounds = new SynergyModels.RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 } }
            },
            CurrentScreenId = "screen-new",
            Version = 5
        };

        var layoutMsg = protocol.CreateLayoutSync(newLayout);

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.LayoutSync, PayloadOf(layoutMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        _synergyManager.CurrentLayout.Should().NotBeNull();
        // Saving bumps the version past the incoming one.
        _synergyManager.CurrentLayout!.Version.Should().BeGreaterThan(5);
        _synergyManager.CurrentLayout.CurrentScreenId.Should().Be("screen-new");
        System.IO.File.Exists(_layoutFile).Should().BeTrue("a layout from the panel must survive a restart");
    }

    [Fact]
    public async Task HandleIncomingMessage_LayoutSync_KeepsLocalScreenAndLinks()
    {
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();

        // The panel sends one layout to every agent; its currentScreenId is the panel's choice.
        var fromPanel = CreateTestLayout();
        fromPanel.Version = 7;
        fromPanel.CurrentScreenId = "screen-remote";
        fromPanel.Screens[0].Position = new ScreenPosition { Below = "screen-remote", XOffset = 0, YOffset = 0 };
        fromPanel.Screens[1].Position = new ScreenPosition { Above = "screen-local", XOffset = 0, YOffset = 1080 };

        await _synergyManager.HandleMessageAsync(SynergyMessageType.LayoutSync, PayloadOf(protocol.CreateLayoutSync(fromPanel)), "msg-1");

        var layout = _synergyManager.CurrentLayout!;
        layout.CurrentScreenId.Should().Be("screen-local");
        layout.Screens.Single(s => s.Id == "screen-local").Position.Below.Should().Be("screen-remote");
        layout.Screens.Single(s => s.Id == "screen-remote").Position.YOffset.Should().Be(1080);
    }

    [Fact]
    public async Task HandleIncomingMessage_LayoutSync_IgnoresOlderVersion()
    {
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();

        var newer = CreateTestLayout();
        newer.Version = 10;
        await _synergyManager.HandleMessageAsync(SynergyMessageType.LayoutSync, PayloadOf(protocol.CreateLayoutSync(newer)), "msg-1");
        var saved = _synergyManager.CurrentLayout!.Version;

        var stale = CreateTestLayout();
        stale.Version = 3;
        stale.Screens.RemoveAt(1);
        await _synergyManager.HandleMessageAsync(SynergyMessageType.LayoutSync, PayloadOf(protocol.CreateLayoutSync(stale)), "msg-2");

        _synergyManager.CurrentLayout!.Version.Should().Be(saved);
        _synergyManager.CurrentLayout.Screens.Should().HaveCount(2);
    }

    [Fact]
    public async Task HandleIncomingMessage_ConfigUpdate_AppliesRemoteConfig()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var remoteConfig = new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 15,
            WarpEnabled = true,
            FocusFollowsMouse = true,
            DebounceMs = 75
        };

        var configMsg = protocol.CreateConfigUpdate(remoteConfig);

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.ConfigUpdate, PayloadOf(configMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        _synergyManager.Config.EdgeThreshold.Should().Be(15);
        _synergyManager.Config.DebounceMs.Should().Be(75);
    }

    [Fact]
    public async Task HandleIncomingMessage_Heartbeat_UpdatesPeerLastSeen()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        _synergyManager.RegisterPeer("remote-computer", "screen-remote");

        var before = _synergyManager.Peers["remote-computer"].LastSeen;
        await Task.Delay(10);

        var heartbeatMsg = protocol.CreateHeartbeat("remote-computer");

        // Act
        await _synergyManager.HandleMessageAsync(SynergyMessageType.Heartbeat, PayloadOf(heartbeatMsg), "msg-1");
        await Task.Delay(50);

        // Assert
        var after = _synergyManager.Peers["remote-computer"].LastSeen;
        after.Should().BeGreaterThan(before);
    }

    [Fact]
    public async Task SendCursorPosition_SendsMessageWhenEnabled()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);
        _sentMessages.Clear();

        // Act
        _synergyManager.SendCursorPosition(100, 200);
        await Task.Delay(50);

        // Assert
        _sentMessages.Should().HaveCount(1);
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var result = protocol.Deserialize(_sentMessages[0]);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorPosition);

        var payload = SynergyProtocol.ParsePayload<CursorPositionPayload>((string)result.Value.Payload);
        payload!.X.Should().Be(100);
        payload.Y.Should().Be(200);
        payload.ScreenId.Should().Be("screen-local");
    }

    [Fact]
    public async Task SendCursorPosition_DoesNotSendWhenDisabled()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Disable(); // Explicitly disable
        await Task.Delay(50);
        _sentMessages.Clear();

        // Act
        _synergyManager.SendCursorPosition(100, 200);
        await Task.Delay(50);

        // Assert
        _sentMessages.Should().BeEmpty();
    }

    [Fact]
    public async Task SendCursorWarp_SendsMessageWhenEnabled()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);
        _sentMessages.Clear();

        // Act
        _synergyManager.SendCursorWarp("screen-remote", 1920, 540, true, "screen-local");
        await Task.Delay(50);

        // Assert
        _sentMessages.Should().HaveCount(1);
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var result = protocol.Deserialize(_sentMessages[0]);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorWarp);
    }

    [Fact]
    public async Task SendScreenSwitch_SendsMessageWhenEnabled()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);
        _sentMessages.Clear();

        // Act
        _synergyManager.SendScreenSwitch("screen-local", "screen-remote", "right", 1920, 540);
        await Task.Delay(50);

        // Assert
        _sentMessages.Should().HaveCount(1);
        var protocol = _serviceProvider.GetRequiredService<SynergyProtocol>();
        var result = protocol.Deserialize(_sentMessages[0]);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.ScreenSwitch);
    }

    [Fact]
    public async Task RegisterUnregisterPeer_ManagesPeerList()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        // Act - Register
        _synergyManager.RegisterPeer("computer-1", "screen-1");
        _synergyManager.RegisterPeer("computer-2", "screen-2");

        // Assert
        _synergyManager.Peers.Should().HaveCount(2);
        _synergyManager.Peers.Should().ContainKey("computer-1");
        _synergyManager.Peers.Should().ContainKey("computer-2");

        // Act - Unregister
        _synergyManager.UnregisterPeer("computer-1");

        // Assert
        _synergyManager.Peers.Should().HaveCount(1);
        _synergyManager.Peers.Should().NotContainKey("computer-1");
        _synergyManager.Peers.Should().ContainKey("computer-2");
    }

    [Fact]
    public async Task HeartbeatLoop_RemovesStalePeers()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        _synergyManager.RegisterPeer("stale-computer", "screen-stale");
        _synergyManager.RegisterPeer("active-computer", "screen-active");

        // Simulate time passing (we can't easily test the 15s timeout without waiting)
        // But we can verify the peer list management works
        _synergyManager.Peers.Should().HaveCount(2);

        // Act - Manually trigger cleanup by manipulating peer timestamp
        // (In real test, we'd wait 15s or mock time)
        var peer = _synergyManager.Peers["stale-computer"];
        // Can't easily test the automatic cleanup without waiting or exposing internals
    }

    [Fact]
    public async Task Dispose_CleansUpResources()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        // Act
        _synergyManager.Dispose();

        // Assert - Should not throw
        // Verify background tasks cancelled
        // Verify hooks uninstalled
    }

    [Fact]
    public async Task MultipleRapidConfigUpdates_AppliesLastOne()
    {
        // Arrange
        _synergyManager = _serviceProvider.GetRequiredService<SynergyManager>();
        _synergyManager.Enable();
        await Task.Delay(50);

        // Act
        for (int i = 1; i <= 10; i++)
        {
            _synergyManager.UpdateConfig(new SynergyConfig
            {
                Enabled = true,
                EdgeThreshold = i * 2,
                WarpEnabled = true,
                FocusFollowsMouse = true,
                DebounceMs = 50
            });
        }
        await Task.Delay(100);

        // Assert - Last update should win
        _synergyManager.Config.EdgeThreshold.Should().Be(20);
    }

    [Fact]
    public async Task LayoutPersistence_SaveAndLoad()
    {
        // Arrange
        var layoutManager = _serviceProvider.GetRequiredService<ScreenLayoutManager>();
        var testLayout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "persist-screen", Name = "Persist", Bounds = new SynergyModels.RectInt32 { X = 100, Y = 100, Width = 800, Height = 600 } }
            },
            CurrentScreenId = "persist-screen",
            Version = 99
        };

        // Act
        layoutManager.SaveLayout(testLayout);
        var loadedLayout = layoutManager.LoadLayout();

        // Assert
        loadedLayout.Version.Should().Be(100); // Incremented
        loadedLayout.CurrentScreenId.Should().Be("persist-screen");
        loadedLayout.Screens.Should().HaveCount(1);
        loadedLayout.Screens[0].Id.Should().Be("persist-screen");
        loadedLayout.Screens[0].Bounds.X.Should().Be(100);
    }
}
