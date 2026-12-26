using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform screen capture abstraction.
/// Implementations: Windows (WGC/DXGI), Linux (PipeWire), macOS (ScreenCaptureKit).
/// </summary>
public interface IScreenCapture : IDisposable
{
    /// <summary>
    /// Event raised when a new frame is captured.
    /// </summary>
    event Action<CapturedFrame>? FrameCaptured;

    /// <summary>
    /// Gets whether the capturer is currently capturing.
    /// </summary>
    bool IsCapturing { get; }

    /// <summary>
    /// Gets the current capture width.
    /// </summary>
    int Width { get; }

    /// <summary>
    /// Gets the current capture height.
    /// </summary>
    int Height { get; }

    /// <summary>
    /// Gets the current frame rate.
    /// </summary>
    double CurrentFrameRate { get; }

    /// <summary>
    /// Gets the list of available displays/monitors.
    /// </summary>
    IReadOnlyList<DisplayInfo> AvailableDisplays { get; }

    /// <summary>
    /// Captures another display, from the next frame on.
    /// </summary>
    /// <param name="id">The <see cref="DisplayInfo.Id"/> of one of <see cref="AvailableDisplays"/>.</param>
    void SelectDisplay(string id);

    /// <summary>
    /// Gets or sets whether to capture the mouse cursor.
    /// </summary>
    bool CaptureCursor { get; set; }

    /// <summary>
    /// Gets or sets whether to track dirty regions for delta encoding.
    /// </summary>
    bool UseDirtyRegions { get; set; }

    /// <summary>
    /// Starts screen capture.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if capture started successfully.</returns>
    Task<bool> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops screen capture.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Captures a single frame on demand.
    /// </summary>
    Task<CapturedFrame?> CaptureSingleFrameAsync();

    /// <summary>
    /// Gets capture statistics.
    /// </summary>
    CaptureStatistics GetStatistics();
}

/// <summary>
/// Information about a display/monitor.
/// </summary>
public struct DisplayInfo
{
    /// <summary>
    /// Unique identifier for the display.
    /// </summary>
    public string Id { get; set; }

    /// <summary>
    /// The monitor's own name ("DELL U2419H"); empty when unknown.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Whether this is a laptop's own screen.
    /// </summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>
    /// Display bounds in virtual screen coordinates.
    /// </summary>
    public RectInt32 Bounds { get; set; }

    /// <summary>
    /// Display width in pixels.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Display height in pixels.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Display DPI scaling factor.
    /// </summary>
    public float DpiScale { get; set; }

    /// <summary>
    /// Whether this is the primary display.
    /// </summary>
    public bool IsPrimary { get; set; }

    /// <summary>
    /// Display refresh rate in Hz.
    /// </summary>
    public double RefreshRate { get; set; }

    /// <summary>
    /// Display rotation.
    /// </summary>
    public DisplayRotation Rotation { get; set; }
}

/// <summary>
/// Display rotation enumeration.
/// </summary>
public enum DisplayRotation
{
    /// <summary>
    /// No rotation (0 degrees).
    /// </summary>
    None = 0,

    /// <summary>
    /// Rotated 90 degrees clockwise.
    /// </summary>
    Rotate90 = 90,

    /// <summary>
    /// Rotated 180 degrees.
    /// </summary>
    Rotate180 = 180,

    /// <summary>
    /// Rotated 270 degrees clockwise.
    /// </summary>
    Rotate270 = 270
}

/// <summary>
/// Integer rectangle for cross-platform use.
/// </summary>
public struct RectInt32
{
    /// <summary>
    /// X coordinate of the rectangle.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Y coordinate of the rectangle.
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Width of the rectangle.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Height of the rectangle.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Left coordinate (same as X).
    /// </summary>
    public int Left => X;

    /// <summary>
    /// Top coordinate (same as Y).
    /// </summary>
    public int Top => Y;

    /// <summary>
    /// Right coordinate (X + Width).
    /// </summary>
    public int Right => X + Width;

    /// <summary>
    /// Bottom coordinate (Y + Height).
    /// </summary>
    public int Bottom => Y + Height;

    /// <summary>
    /// Empty rectangle.
    /// </summary>
    public static RectInt32 Empty => new RectInt32();

    /// <summary>
    /// Checks if rectangle is empty.
    /// </summary>
    public bool IsEmpty => Width == 0 && Height == 0;

    /// <summary>
    /// Checks if point is inside rectangle.
    /// </summary>
    public bool Contains(int x, int y) =>
        x >= X && x < X + Width && y >= Y && y < Y + Height;

    /// <summary>
    /// Checks if rectangle intersects with another.
    /// </summary>
    public bool Intersects(RectInt32 other) =>
        !(Right <= other.X || other.Right <= X || Bottom <= other.Y || other.Bottom <= Y);

    /// <summary>
    /// Returns intersection rectangle with another rectangle.
    /// </summary>
    public RectInt32 Intersect(RectInt32 other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);

        if (left >= right || top >= bottom)
            return Empty;

        return new RectInt32 { X = left, Y = top, Width = right - left, Height = bottom - top };
    }
}

/// <summary>
/// Capture statistics for monitoring.
/// </summary>
public class CaptureStatistics
{
    /// <summary>
    /// Total frames captured.
    /// </summary>
    public long FramesCaptured { get; set; }

    /// <summary>
    /// Frames dropped due to processing delays.
    /// </summary>
    public long FramesDropped { get; set; }

    /// <summary>
    /// Average capture latency in milliseconds.
    /// </summary>
    public double AverageCaptureLatencyMs { get; set; }

    /// <summary>
    /// Current capture frame rate.
    /// </summary>
    public double CurrentFrameRate { get; set; }

    /// <summary>
    /// Average frame size in bytes.
    /// </summary>
    public int AverageFrameSizeBytes { get; set; }

    /// <summary>
    /// GPU memory usage in bytes (if applicable).
    /// </summary>
    public long GpuMemoryUsageBytes { get; set; }

    /// <summary>
    /// CPU usage percentage for capture.
    /// </summary>
    public double CpuUsagePercent { get; set; }
}