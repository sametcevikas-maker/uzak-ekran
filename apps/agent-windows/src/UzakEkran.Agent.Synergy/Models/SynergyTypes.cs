using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Synergy.Models;

/// <summary>
/// Rectangle with integer coordinates (matches TypeScript RectInt32)
/// </summary>
public struct RectInt32
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public static RectInt32 Empty => new();

    public Rectangle ToRectangle() => new Rectangle(X, Y, Width, Height);

    public static RectInt32 FromRectangle(Rectangle rect) => new()
    {
        X = rect.X,
        Y = rect.Y,
        Width = rect.Width,
        Height = rect.Height
    };
}

/// <summary>
/// Screen position relative to other screens
/// </summary>
public class ScreenPosition
{
    /// <summary>
    /// Screen ID to the left
    /// </summary>
    public string? LeftOf { get; set; }

    /// <summary>
    /// Screen ID to the right
    /// </summary>
    public string? RightOf { get; set; }

    /// <summary>
    /// Screen ID above
    /// </summary>
    public string? Above { get; set; }

    /// <summary>
    /// Screen ID below
    /// </summary>
    public string? Below { get; set; }

    /// <summary>
    /// Left edge of the screen on the panel's layout canvas, in pixels. Display
    /// only: switching follows the LeftOf/RightOf/Above/Below links.
    /// </summary>
    public int? XOffset { get; set; }

    /// <summary>
    /// Top edge of the screen on the panel's layout canvas, in pixels. Display only.
    /// </summary>
    public int? YOffset { get; set; }
}

/// <summary>
/// Individual screen in the Synergy layout
/// </summary>
public class Screen
{
    /// <summary>
    /// Unique screen identifier
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Computer ID this screen belongs to
    /// </summary>
    public string ComputerId { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable screen name
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Virtual screen coordinates in the unified layout
    /// </summary>
    public RectInt32 Bounds { get; set; }

    /// <summary>
    /// Physical monitor resolution
    /// </summary>
    public RectInt32 PhysicalBounds { get; set; }

    /// <summary>
    /// Relative position to other screens
    /// </summary>
    public ScreenPosition Position { get; set; } = new();

    /// <summary>
    /// DPI scaling factor
    /// </summary>
    public double DpiScale { get; set; } = 1.0;

    /// <summary>
    /// Whether this is the primary screen
    /// </summary>
    public bool IsPrimary { get; set; }
}

/// <summary>
/// Complete screen layout configuration
/// </summary>
public class ScreenLayout
{
    /// <summary>
    /// All screens in the layout
    /// </summary>
    public List<Screen> Screens { get; set; } = new();

    /// <summary>
    /// Currently active screen ID
    /// </summary>
    public string CurrentScreenId { get; set; } = string.Empty;

    /// <summary>
    /// Layout version for migration
    /// </summary>
    public int Version { get; set; } = 1;
}

/// <summary>
/// Hotkey configuration
/// </summary>
public class HotkeyConfig
{
    /// <summary>
    /// Modifier keys: 'ctrl', 'alt', 'shift', 'meta'
    /// </summary>
    public List<string> Modifiers { get; set; } = new() { "ctrl", "alt", "shift" };

    /// <summary>
    /// Main key
    /// </summary>
    public string Key { get; set; } = "M";
}

/// <summary>
/// Synergy configuration
/// </summary>
public class SynergyConfig
{
    /// <summary>
    /// Whether Synergy mode is enabled
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// Screen layout
    /// </summary>
    public ScreenLayout Layout { get; set; } = new();

    /// <summary>
    /// Hotkey to toggle Synergy mode
    /// </summary>
    public HotkeyConfig Hotkey { get; set; } = new();

    /// <summary>
    /// Pixels from edge to trigger switch (default: 5)
    /// </summary>
    public int EdgeThreshold { get; set; } = 5;

    /// <summary>
    /// Enable cursor warping (default: true)
    /// </summary>
    public bool WarpEnabled { get; set; } = true;

    /// <summary>
    /// Keyboard focus follows mouse (default: true)
    /// </summary>
    public bool FocusFollowsMouse { get; set; } = true;

    /// <summary>
    /// Debounce time for edge detection in ms (default: 50)
    /// </summary>
    public int DebounceMs { get; set; } = 50;
}

/// <summary>
/// Synergy protocol message types
/// </summary>
public enum SynergyMessageType : byte
{
    /// <summary>
    /// Cursor position update
    /// </summary>
    CursorPosition = 0x01,

    /// <summary>
    /// Cursor warp command
    /// </summary>
    CursorWarp = 0x02,

    /// <summary>
    /// Screen switch notification
    /// </summary>
    ScreenSwitch = 0x03,

    /// <summary>
    /// Keyboard event
    /// </summary>
    KeyEvent = 0x04,

    /// <summary>
    /// Mouse event
    /// </summary>
    MouseEvent = 0x05,

    /// <summary>
    /// Layout synchronization
    /// </summary>
    LayoutSync = 0x10,

    /// <summary>
    /// Configuration update
    /// </summary>
    ConfigUpdate = 0x11,

    /// <summary>
    /// Heartbeat
    /// </summary>
    Heartbeat = 0x20,

    /// <summary>
    /// Acknowledgment
    /// </summary>
    Ack = 0x21,

    /// <summary>
    /// Error
    /// </summary>
    Error = 0xFF,
}

/// <summary>
/// Base message interface
/// </summary>
public interface ISynergyMessage
{
    SynergyMessageType Type { get; }
    object Payload { get; }
    long Timestamp { get; }
    string MessageId { get; }
}

/// <summary>
/// Synergy message wrapper
/// </summary>
public class SynergyMessage<T> : ISynergyMessage
{
    public SynergyMessageType Type { get; set; }
    public T Payload { get; set; } = default!;
    public long Timestamp { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string MessageId { get; set; } = Guid.NewGuid().ToString();

    object ISynergyMessage.Payload => Payload!;
}

/// <summary>
/// Cursor position payload
/// </summary>
public class CursorPositionPayload
{
    public string ScreenId { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    public long Timestamp { get; set; }
}

/// <summary>
/// Cursor warp payload
/// </summary>
public class CursorWarpPayload
{
    public string TargetScreenId { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    public bool Relative { get; set; }
    public string SourceScreenId { get; set; } = string.Empty;
}

/// <summary>
/// Screen switch payload
/// </summary>
public class ScreenSwitchPayload
{
    public string FromScreenId { get; set; } = string.Empty;
    public string ToScreenId { get; set; } = string.Empty;
    public string Edge { get; set; } = string.Empty; // "left", "right", "top", "bottom"
    public WarpPosition WarpPosition { get; set; } = new();
}

/// <summary>
/// Warp position
/// </summary>
public class WarpPosition
{
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>
/// Key event payload
/// </summary>
public class KeyEventPayload
{
    public int KeyCode { get; set; }
    public List<string> Modifiers { get; set; } = new();
    public bool Down { get; set; }
    public long Timestamp { get; set; }
}

/// <summary>
/// Mouse event payload
/// </summary>
public class MouseEventPayload
{
    public string ScreenId { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
    public int? Button { get; set; }
    public string Action { get; set; } = string.Empty; // "move", "down", "up", "wheel"
    public int? WheelDelta { get; set; }
    public long Timestamp { get; set; }
}

/// <summary>
/// Layout sync payload
/// </summary>
public class LayoutSyncPayload
{
    public ScreenLayout Layout { get; set; } = new();
}

/// <summary>
/// Config update payload
/// </summary>
public class ConfigUpdatePayload
{
    public SynergyConfig Config { get; set; } = new();
}

/// <summary>
/// Heartbeat payload
/// </summary>
public class HeartbeatPayload
{
    public long Timestamp { get; set; }
    public string ClientId { get; set; } = string.Empty;
}

/// <summary>
/// Acknowledgment payload
/// </summary>
public class AckPayload
{
    public string OriginalMessageId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Error payload
/// </summary>
public class ErrorPayload
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public object? Details { get; set; }
}

/// <summary>
/// Edge detection result
/// </summary>
public class EdgeDetectionResult
{
    public bool AtEdge { get; set; }
    public string? Edge { get; set; } // "left", "right", "top", "bottom"
    public string? TargetScreenId { get; set; }
    public double PositionOnEdge { get; set; } // 0.0 to 1.0 along the edge
    public WarpPosition? TargetPosition { get; set; }
}

/// <summary>
/// Remote peer state
/// </summary>
public class SynergyPeerState
{
    public string ComputerId { get; set; } = string.Empty;
    public string ScreenId { get; set; } = string.Empty;
    public long LastSeen { get; set; }
    public Point? CursorPosition { get; set; }
}

/// <summary>
/// Default Synergy configuration
/// </summary>
public static class SynergyDefaults
{
    public static readonly SynergyConfig DefaultConfig = new()
    {
        Enabled = false,
        Layout = new ScreenLayout
        {
            Screens = new List<Screen>(),
            CurrentScreenId = string.Empty,
            Version = 1
        },
        Hotkey = new HotkeyConfig
        {
            Modifiers = new List<string> { "ctrl", "alt", "shift" },
            Key = "M"
        },
        EdgeThreshold = 5,
        WarpEnabled = true,
        FocusFollowsMouse = true,
        DebounceMs = 50
    };

    public static ScreenLayout CreateDefaultLayout(string computerId, string screenName = "Primary")
    {
        var screenId = $"screen-{computerId}";
        return new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = screenId,
                    ComputerId = computerId,
                    Name = screenName,
                    Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition(),
                    DpiScale = 1.0,
                    IsPrimary = true
                }
            },
            CurrentScreenId = screenId,
            Version = 1
        };
    }
}