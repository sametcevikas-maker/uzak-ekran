using System.Collections.Generic;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Interface for screen capturers.
/// </summary>
public interface ICapturer : IDisposable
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
    /// Starts screen capture.
    /// </summary>
    /// <param name="windowHandle">Window handle to capture.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if capture started successfully.</returns>
    Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops screen capture.
    /// </summary>
    Task StopAsync();
}

/// <summary>
/// Represents a captured frame.
/// </summary>
public class CapturedFrame : IDisposable
{
    /// <summary>
    /// Gets or sets the captured texture (platform-specific).
    /// </summary>
    public object? Texture { get; set; }

    /// <summary>
    /// Gets or sets the frame width.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the frame height.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Gets or sets the frame timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Gets or sets the frame number.
    /// </summary>
    public long FrameNumber { get; set; }

    /// <summary>
    /// Gets or sets the pixel data in BGRA format.
    /// </summary>
    public byte[]? PixelData { get; set; }

    /// <summary>
    /// Gets or sets the dirty regions.
    /// </summary>
    public List<DirtyRegion> DirtyRegions { get; set; } = new();

    /// <summary>
    /// Gets or sets whether this frame is a keyframe (I-frame).
    /// </summary>
    public bool IsKeyFrame { get; set; }

    /// <summary>
    /// Gets or sets the monitor ID this frame came from (for multi-monitor support).
    /// </summary>
    public string? MonitorId { get; set; }

    /// <summary>
    /// Left edge of the captured monitor on the Windows virtual desktop, in pixels
    /// (the primary monitor's top-left is 0,0). Remote mouse input in frame pixels is
    /// offset by this to reach the same point on the desktop.
    /// </summary>
    public int DesktopLeft { get; set; }

    /// <summary>
    /// Top edge of the captured monitor on the virtual desktop, in pixels.
    /// </summary>
    public int DesktopTop { get; set; }

    /// <summary>
    /// Disposes the frame resources.
    /// </summary>
    public void Dispose()
    {
        // Texture disposal would happen here
    }
}

/// <summary>
/// Represents a dirty (changed) region in a frame.
/// </summary>
public struct DirtyRegion
{
    /// <summary>
    /// Gets or sets the X coordinate.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Gets or sets the Y coordinate.
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Gets or sets the width.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the height.
    /// </summary>
    public int Height { get; set; }
}