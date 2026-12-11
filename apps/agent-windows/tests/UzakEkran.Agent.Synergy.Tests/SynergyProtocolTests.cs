using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Moq;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Tests for SynergyProtocol - Serialization/deserialization round-trip
/// </summary>
public class SynergyProtocolTests
{
    private readonly Mock<ILogger<SynergyProtocol>> _loggerMock;
    private readonly SynergyProtocol _protocol;

    public SynergyProtocolTests()
    {
        _loggerMock = new Mock<ILogger<SynergyProtocol>>();
        _protocol = new SynergyProtocol(_loggerMock.Object);
    }

    [Fact]
    public void Serialize_CursorPositionPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new CursorPositionPayload
        {
            ScreenId = "screen-A",
            X = 960,
            Y = 540,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.CursorPosition, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorPosition);
        result.Value.MessageId.Should().NotBeNullOrEmpty();

        var deserializedPayload = SynergyProtocol.ParsePayload<CursorPositionPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.ScreenId.Should().Be(payload.ScreenId);
        deserializedPayload.X.Should().Be(payload.X);
        deserializedPayload.Y.Should().Be(payload.Y);
        deserializedPayload.Timestamp.Should().Be(payload.Timestamp);
    }

    [Fact]
    public void Serialize_CursorWarpPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new CursorWarpPayload
        {
            TargetScreenId = "screen-B",
            X = 1920,
            Y = 540,
            Relative = true,
            SourceScreenId = "screen-A"
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.CursorWarp, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorWarp);

        var deserializedPayload = SynergyProtocol.ParsePayload<CursorWarpPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.TargetScreenId.Should().Be(payload.TargetScreenId);
        deserializedPayload.X.Should().Be(payload.X);
        deserializedPayload.Y.Should().Be(payload.Y);
        deserializedPayload.Relative.Should().Be(payload.Relative);
        deserializedPayload.SourceScreenId.Should().Be(payload.SourceScreenId);
    }

    [Fact]
    public void Serialize_ScreenSwitchPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new ScreenSwitchPayload
        {
            FromScreenId = "screen-A",
            ToScreenId = "screen-B",
            Edge = "right",
            WarpPosition = new WarpPosition { X = 1920, Y = 540 }
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.ScreenSwitch, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.ScreenSwitch);

        var deserializedPayload = SynergyProtocol.ParsePayload<ScreenSwitchPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.FromScreenId.Should().Be(payload.FromScreenId);
        deserializedPayload.ToScreenId.Should().Be(payload.ToScreenId);
        deserializedPayload.Edge.Should().Be(payload.Edge);
        deserializedPayload.WarpPosition.Should().NotBeNull();
        deserializedPayload.WarpPosition!.X.Should().Be(payload.WarpPosition.X);
        deserializedPayload.WarpPosition.Y.Should().Be(payload.WarpPosition.Y);
    }

    [Fact]
    public void Serialize_KeyEventPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new KeyEventPayload
        {
            KeyCode = 0x41, // 'A'
            Modifiers = new List<string> { "ctrl", "alt" },
            Down = true,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.KeyEvent, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.KeyEvent);

        var deserializedPayload = SynergyProtocol.ParsePayload<KeyEventPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.KeyCode.Should().Be(payload.KeyCode);
        deserializedPayload.Modifiers.Should().BeEquivalentTo(payload.Modifiers);
        deserializedPayload.Down.Should().Be(payload.Down);
        deserializedPayload.Timestamp.Should().Be(payload.Timestamp);
    }

    [Fact]
    public void Serialize_LayoutSyncPayload_RoundTrip_Success()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    ComputerId = "computer-A",
                    Name = "Screen A",
                    Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-B" },
                    DpiScale = 1.0,
                    IsPrimary = true
                },
                new Screen
                {
                    Id = "screen-B",
                    ComputerId = "computer-B",
                    Name = "Screen B",
                    Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { LeftOf = "screen-A" },
                    DpiScale = 1.0,
                    IsPrimary = false
                }
            },
            CurrentScreenId = "screen-A",
            Version = 42
        };

        var payload = new LayoutSyncPayload { Layout = layout };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.LayoutSync, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.LayoutSync);

        var deserializedPayload = SynergyProtocol.ParsePayload<LayoutSyncPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.Layout.Should().NotBeNull();
        deserializedPayload.Layout.Screens.Should().HaveCount(2);
        deserializedPayload.Layout.CurrentScreenId.Should().Be("screen-A");
        deserializedPayload.Layout.Version.Should().Be(42);
        deserializedPayload.Layout.Screens[0].Id.Should().Be("screen-A");
        deserializedPayload.Layout.Screens[1].Id.Should().Be("screen-B");
    }

    [Fact]
    public void Serialize_ConfigUpdatePayload_RoundTrip_Success()
    {
        // Arrange
        var config = new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 10,
            WarpEnabled = true,
            FocusFollowsMouse = false,
            DebounceMs = 100,
            Hotkey = new HotkeyConfig
            {
                Modifiers = new List<string> { "ctrl", "shift" },
                Key = "K"
            },
            Layout = new ScreenLayout
            {
                Screens = new List<Screen>
                {
                    new Screen { Id = "screen-A", Name = "Test" }
                },
                CurrentScreenId = "screen-A",
                Version = 1
            }
        };

        var payload = new ConfigUpdatePayload { Config = config };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.ConfigUpdate, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.ConfigUpdate);

        var deserializedPayload = SynergyProtocol.ParsePayload<ConfigUpdatePayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.Config.Should().NotBeNull();
        deserializedPayload.Config.Enabled.Should().BeTrue();
        deserializedPayload.Config.EdgeThreshold.Should().Be(10);
        deserializedPayload.Config.WarpEnabled.Should().BeTrue();
        deserializedPayload.Config.FocusFollowsMouse.Should().BeFalse();
        deserializedPayload.Config.DebounceMs.Should().Be(100);
        deserializedPayload.Config.Hotkey.Modifiers.Should().BeEquivalentTo(new[] { "ctrl", "shift" });
        deserializedPayload.Config.Hotkey.Key.Should().Be("K");
    }

    [Fact]
    public void Serialize_HeartbeatPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new HeartbeatPayload
        {
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ClientId = "computer-A"
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.Heartbeat, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Heartbeat);

        var deserializedPayload = SynergyProtocol.ParsePayload<HeartbeatPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.ClientId.Should().Be(payload.ClientId);
        deserializedPayload.Timestamp.Should().Be(payload.Timestamp);
    }

    [Fact]
    public void Serialize_AckPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new AckPayload
        {
            OriginalMessageId = "test-message-id",
            Success = true,
            Error = null
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.Ack, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Ack);

        var deserializedPayload = SynergyProtocol.ParsePayload<AckPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.OriginalMessageId.Should().Be(payload.OriginalMessageId);
        deserializedPayload.Success.Should().BeTrue();
        deserializedPayload.Error.Should().BeNull();
    }

    [Fact]
    public void Serialize_ErrorPayload_RoundTrip_Success()
    {
        // Arrange
        var payload = new ErrorPayload
        {
            Code = "INVALID_LAYOUT",
            Message = "Layout validation failed",
            Details = new { screenId = "screen-A", error = "circular reference" }
        };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.Error, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Error);

        var deserializedPayload = SynergyProtocol.ParsePayload<ErrorPayload>((string)result.Value.Payload);
        deserializedPayload.Should().NotBeNull();
        deserializedPayload!.Code.Should().Be(payload.Code);
        deserializedPayload.Message.Should().Be(payload.Message);
        deserializedPayload.Details.Should().NotBeNull();
    }

    [Fact]
    public void Serialize_AllMessageTypes_VerifyProtocolVersion()
    {
        // Arrange
        var testPayloads = new Dictionary<SynergyMessageType, object>
        {
            [SynergyMessageType.CursorPosition] = new CursorPositionPayload { ScreenId = "A", X = 0, Y = 0, Timestamp = 0 },
            [SynergyMessageType.CursorWarp] = new CursorWarpPayload { TargetScreenId = "B", X = 0, Y = 0, Relative = true, SourceScreenId = "A" },
            [SynergyMessageType.ScreenSwitch] = new ScreenSwitchPayload { FromScreenId = "A", ToScreenId = "B", Edge = "right", WarpPosition = new WarpPosition { X = 0, Y = 0 } },
            [SynergyMessageType.KeyEvent] = new KeyEventPayload { KeyCode = 65, Modifiers = new List<string>(), Down = true, Timestamp = 0 },
            [SynergyMessageType.MouseEvent] = new MouseEventPayload { ScreenId = "A", X = 0, Y = 0, Action = "move", Timestamp = 0 },
            [SynergyMessageType.LayoutSync] = new LayoutSyncPayload { Layout = new ScreenLayout() },
            [SynergyMessageType.ConfigUpdate] = new ConfigUpdatePayload { Config = new SynergyConfig() },
            [SynergyMessageType.Heartbeat] = new HeartbeatPayload { Timestamp = 0, ClientId = "A" },
            [SynergyMessageType.Ack] = new AckPayload { OriginalMessageId = "id", Success = true },
            [SynergyMessageType.Error] = new ErrorPayload { Code = "ERR", Message = "Error" }
        };

        foreach (var kvp in testPayloads)
        {
            // Act
            var bytes = _protocol.Serialize(kvp.Key, kvp.Value);
            var result = _protocol.Deserialize(bytes);

            // Assert
            result.Should().NotBeNull($"Failed for message type {kvp.Key}");
            result!.Value.Type.Should().Be(kvp.Key);
            bytes[0].Should().Be(2, $"Protocol version mismatch for {kvp.Key}"); // PROTOCOL_VERSION = 2
        }
    }

    [Fact]
    public void Serialize_CustomMessageId_PreservesMessageId()
    {
        // Arrange
        var payload = new CursorPositionPayload { ScreenId = "A", X = 0, Y = 0, Timestamp = 0 };
        var customMessageId = "custom-message-id-12345";

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.CursorPosition, payload, customMessageId);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.MessageId.Should().Be(customMessageId);
    }

    [Fact]
    public void Deserialize_TooShort_ReturnsNull()
    {
        // Arrange
        var shortData = new byte[10]; // Less than minimum 42 bytes

        // Act
        var result = _protocol.Deserialize(shortData);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void Deserialize_WrongProtocolVersion_ReturnsNull()
    {
        // Arrange
        var payload = new CursorPositionPayload { ScreenId = "A", X = 0, Y = 0, Timestamp = 0 };
        var bytes = _protocol.Serialize(SynergyMessageType.CursorPosition, payload);
        bytes[0] = 99; // Wrong version

        // Act
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void Deserialize_TruncatedPayload_ReturnsNull()
    {
        // Arrange
        var payload = new CursorPositionPayload { ScreenId = "A", X = 0, Y = 0, Timestamp = 0 };
        var bytes = _protocol.Serialize(SynergyMessageType.CursorPosition, payload);
        var truncated = bytes[..(bytes.Length - 10)]; // Cut off end

        // Act
        var result = _protocol.Deserialize(truncated);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void Deserialize_InvalidJsonPayload_ReturnsNull()
    {
        // Arrange - manually construct invalid payload
        var json = Encoding.UTF8.GetBytes("{ invalid }");
        var bytes = new byte[42 + json.Length];
        bytes[0] = 2; // Version
        bytes[1] = (byte)SynergyMessageType.CursorPosition;
        bytes[2] = 0; bytes[3] = 0; bytes[4] = 0; bytes[5] = (byte)json.Length;
        Array.Fill<byte>(bytes, 0, 6, 36); // Message ID
        json.CopyTo(bytes, 42); // Invalid JSON

        // Act
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void CreateCursorPosition_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateCursorPosition("screen-A", 100, 200);

        // Assert
        bytes.Should().NotBeNull();
        bytes.Length.Should().BeGreaterThan(42);
        bytes[0].Should().Be(2);
        bytes[1].Should().Be((byte)SynergyMessageType.CursorPosition);

        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorPosition);

        var payload = SynergyProtocol.ParsePayload<CursorPositionPayload>((string)result.Value.Payload);
        payload!.ScreenId.Should().Be("screen-A");
        payload.X.Should().Be(100);
        payload.Y.Should().Be(200);
    }

    [Fact]
    public void CreateCursorWarp_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateCursorWarp("screen-B", 1920, 540, true, "screen-A");

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.CursorWarp);

        var payload = SynergyProtocol.ParsePayload<CursorWarpPayload>((string)result.Value.Payload);
        payload!.TargetScreenId.Should().Be("screen-B");
        payload.X.Should().Be(1920);
        payload.Y.Should().Be(540);
        payload.Relative.Should().BeTrue();
        payload.SourceScreenId.Should().Be("screen-A");
    }

    [Fact]
    public void CreateScreenSwitch_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateScreenSwitch("screen-A", "screen-B", "right", 1920, 540);

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.ScreenSwitch);

        var payload = SynergyProtocol.ParsePayload<ScreenSwitchPayload>((string)result.Value.Payload);
        payload!.FromScreenId.Should().Be("screen-A");
        payload.ToScreenId.Should().Be("screen-B");
        payload.Edge.Should().Be("right");
        payload.WarpPosition.X.Should().Be(1920);
        payload.WarpPosition.Y.Should().Be(540);
    }

    [Fact]
    public void CreateKeyEvent_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateKeyEvent(0x41, new List<string> { "ctrl" }, true);

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.KeyEvent);

        var payload = SynergyProtocol.ParsePayload<KeyEventPayload>((string)result.Value.Payload);
        payload!.KeyCode.Should().Be(0x41);
        payload.Modifiers.Should().BeEquivalentTo(new[] { "ctrl" });
        payload.Down.Should().BeTrue();
    }

    [Fact]
    public void CreateLayoutSync_CreatesValidMessage()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { new Screen { Id = "screen-A" } },
            CurrentScreenId = "screen-A",
            Version = 1
        };

        // Act
        var bytes = _protocol.CreateLayoutSync(layout);

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.LayoutSync);

        var payload = SynergyProtocol.ParsePayload<LayoutSyncPayload>((string)result.Value.Payload);
        payload!.Layout.Should().NotBeNull();
        payload.Layout.Screens.Should().HaveCount(1);
    }

    [Fact]
    public void CreateConfigUpdate_CreatesValidMessage()
    {
        // Arrange
        var config = new SynergyConfig
        {
            Enabled = true,
            EdgeThreshold = 5,
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl" }, Key = "M" }
        };

        // Act
        var bytes = _protocol.CreateConfigUpdate(config);

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.ConfigUpdate);

        var payload = SynergyProtocol.ParsePayload<ConfigUpdatePayload>((string)result.Value.Payload);
        payload!.Config.Should().NotBeNull();
        payload.Config.Enabled.Should().BeTrue();
        payload.Config.EdgeThreshold.Should().Be(5);
    }

    [Fact]
    public void CreateHeartbeat_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateHeartbeat("test-client");

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Heartbeat);

        var payload = SynergyProtocol.ParsePayload<HeartbeatPayload>((string)result.Value.Payload);
        payload!.ClientId.Should().Be("test-client");
        payload.Timestamp.Should().BeGreaterThan(0);
    }

    [Fact]
    public void CreateAck_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateAck("original-id", true, null);

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Ack);

        var payload = SynergyProtocol.ParsePayload<AckPayload>((string)result.Value.Payload);
        payload!.OriginalMessageId.Should().Be("original-id");
        payload.Success.Should().BeTrue();
        payload.Error.Should().BeNull();
    }

    [Fact]
    public void CreateAck_WithError_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateAck("original-id", false, "Something went wrong");

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Ack);

        var payload = SynergyProtocol.ParsePayload<AckPayload>((string)result.Value.Payload);
        payload!.OriginalMessageId.Should().Be("original-id");
        payload.Success.Should().BeFalse();
        payload.Error.Should().Be("Something went wrong");
    }

    [Fact]
    public void CreateError_CreatesValidMessage()
    {
        // Act
        var bytes = _protocol.CreateError("INVALID_CONFIG", "Configuration invalid", new { field = "edgeThreshold" });

        // Assert
        var result = _protocol.Deserialize(bytes);
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.Error);

        var payload = SynergyProtocol.ParsePayload<ErrorPayload>((string)result.Value.Payload);
        payload!.Code.Should().Be("INVALID_CONFIG");
        payload.Message.Should().Be("Configuration invalid");
        payload.Details.Should().NotBeNull();
    }

    [Fact]
    public void Serialize_LargePayload_HandlesCorrectly()
    {
        // Arrange - layout with many screens
        var screens = new List<Screen>();
        for (int i = 0; i < 50; i++)
        {
            screens.Add(new Screen
            {
                Id = $"screen-{i}",
                ComputerId = $"computer-{i % 5}",
                Name = $"Screen {i}",
                Bounds = new RectInt32 { X = i * 1920, Y = 0, Width = 1920, Height = 1080 },
                PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                Position = new ScreenPosition(),
                DpiScale = 1.0,
                IsPrimary = i == 0
            });
        }

        var layout = new ScreenLayout
        {
            Screens = screens,
            CurrentScreenId = "screen-0",
            Version = 1
        };

        var payload = new LayoutSyncPayload { Layout = layout };

        // Act
        var bytes = _protocol.Serialize(SynergyMessageType.LayoutSync, payload);
        var result = _protocol.Deserialize(bytes);

        // Assert
        result.Should().NotBeNull();
        result!.Value.Type.Should().Be(SynergyMessageType.LayoutSync);

        var deserializedPayload = SynergyProtocol.ParsePayload<LayoutSyncPayload>((string)result.Value.Payload);
        deserializedPayload!.Layout.Screens.Should().HaveCount(50);
    }
}
