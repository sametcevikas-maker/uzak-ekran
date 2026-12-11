using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Multi-monitor configuration.
/// </summary>
public class MultiMonitorConfig
{
    /// <summary>
    /// Enable multi-monitor support.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Default monitor quality preset.
    /// </summary>
    public string DefaultQuality { get; set; } = "balanced"; // "performance", "balanced", "quality"

    /// <summary>
    /// Maximum simultaneous monitors to stream.
    /// </summary>
    public int MaxMonitors { get; set; } = 4;

    /// <summary>
    /// Enable unified desktop mode (single stream with all monitors).
    /// </summary>
    public bool UnifiedDesktopMode { get; set; } = false;

    /// <summary>
    /// Per-monitor quality overrides (monitorId -> quality).
    /// </summary>
    public Dictionary<string, string> MonitorQualityOverrides { get; set; } = new();
}

/// <summary>
/// Monitor information.
/// </summary>
public class MonitorInfo
{
    /// <summary>
    /// Unique monitor identifier.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Display name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Monitor bounds in virtual desktop coordinates.
    /// </summary>
    public RectInt32 Bounds { get; set; } = new();

    /// <summary>
    /// Physical width in pixels.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Physical height in pixels.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// DPI scaling factor.
    /// </summary>
    public float DpiScale { get; set; } = 1.0f;

    /// <summary>
    /// Whether this is the primary monitor.
    /// </summary>
    public bool IsPrimary { get; set; }

    /// <summary>
    /// Refresh rate in Hz.
    /// </summary>
    public double RefreshRate { get; set; } = 60.0;

    /// <summary>
    /// Monitor rotation.
    /// </summary>
    public DisplayRotation Rotation { get; set; } = DisplayRotation.None;

    /// <summary>
    /// Device name (e.g., \\\\.\\DISPLAY1).
    /// </summary>
    public string? DeviceName { get; set; }

    /// <summary>
    /// Current quality preset for this monitor.
    /// </summary>
    public string Quality { get; set; } = "balanced";

    /// <summary>
    /// Whether this monitor is currently being streamed.
    /// </summary>
    public bool IsStreaming { get; set; }

    /// <summary>
    /// Current frame rate for this monitor.
    /// </summary>
    public int CurrentFrameRate { get; set; } = 60;

    /// <summary>
    /// Current bitrate for this monitor (kbps).
    /// </summary>
    public int CurrentBitrateKbps { get; set; } = 8000;
}


/// <summary>
/// Monitor layout configuration for unified desktop.
/// </summary>
public class MonitorLayout
{
    /// <summary>
    /// All monitors in the layout.
    /// </summary>
    public List<MonitorInfo> Monitors { get; set; } = new();

    /// <summary>
    /// Virtual desktop bounds encompassing all monitors.
    /// </summary>
    public RectInt32 VirtualBounds { get; set; } = new();

    /// <summary>
    /// Primary monitor ID.
    /// </summary>
    public string PrimaryMonitorId { get; set; } = string.Empty;

    /// <summary>
    /// Layout version for change detection.
    /// </summary>
    public long Version { get; set; } = DateTime.UtcNow.Ticks;

    /// <summary>
    /// Gets the monitor at the specified virtual coordinates.
    /// </summary>
    public MonitorInfo? GetMonitorAt(int x, int y)
    {
        return Monitors.FirstOrDefault(m => m.Bounds.Contains(x, y));
    }

    /// <summary>
    /// Gets monitors intersecting the specified rectangle.
    /// </summary>
    public List<MonitorInfo> GetMonitorsIntersecting(RectInt32 rect)
    {
        return Monitors.Where(m => m.Bounds.Intersects(rect)).ToList();
    }
}

/// <summary>
/// Quality preset definitions.
/// </summary>
public class QualityPreset
{
    public string Name { get; set; } = string.Empty;
    public int FrameRate { get; set; } = 60;
    public int BitrateKbps { get; set; } = 8000;
    public string EncoderProfile { get; set; } = "main";
    public bool HardwareEncoding { get; set; } = true;
    public int KeyframeInterval { get; set; } = 60;
}

/// <summary>
/// Multi-monitor stream request.
/// </summary>
public class MultiMonitorStreamRequest
{
    public List<string> MonitorIds { get; set; } = new();
    public string Quality { get; set; } = "balanced";
    public bool UnifiedDesktop { get; set; } = false;
    public Dictionary<string, string> PerMonitorQuality { get; set; } = new();
}