using System.Collections.Generic;
using UzakEkran.Agent.Core.Abstractions;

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
    /// Whether someone is watching. While nobody is, a capturer may slow down to about a frame a
    /// second, which keeps the last frame recent enough to start the next session with.
    /// </summary>
    bool Watched { get => true; set { } }

    /// <summary>
    /// The viewer draws the mouse pointer: leave it out of the frames, whatever the settings say.
    /// </summary>
    bool PointerDrawnByViewer { get => false; set { } }

    /// <summary>
    /// The computer's screens, the main one first and then from left to right; empty when the
    /// capturer does not tell.
    /// </summary>
    IReadOnlyList<DisplayInfo> AvailableDisplays => Array.Empty<DisplayInfo>();

    /// <summary>
    /// Captures the screen with this <see cref="DisplayInfo.Id"/> from the next frame on; the
    /// choice stays until the next one. <see cref="CapturedFrame.MonitorId"/> tells which screen a
    /// frame shows: another one while the chosen one is unplugged.
    /// </summary>
    void SelectDisplay(string id) { }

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
    /// The pixels, tightly packed in <see cref="PixelFormat"/>: BGRA (Width * 4 bytes a row),
    /// or NV12 (Width * Height luma bytes, then Width * Height / 2 bytes of interleaved U/V).
    /// </summary>
    public byte[]? PixelData { get; set; }

    /// <summary>
    /// Layout of <see cref="PixelData"/>: <see cref="VideoPixelFormat.BGRA"/> (the default) or
    /// <see cref="VideoPixelFormat.NV12"/>, which the capturer produces on the GPU already
    /// scaled to the video size.
    /// </summary>
    public VideoPixelFormat PixelFormat { get; set; } = VideoPixelFormat.BGRA;

    /// <summary>
    /// Width of the captured monitor in desktop pixels when the frame was scaled before it was
    /// published (GPU conversion); 0 when the frame has the monitor's own size.
    /// </summary>
    public int SourceWidth { get; set; }

    /// <summary>Height of the captured monitor in desktop pixels; see <see cref="SourceWidth"/>.</summary>
    public int SourceHeight { get; set; }

    /// <summary>Monitor width in desktop pixels (<see cref="SourceWidth"/>, else <see cref="Width"/>).</summary>
    public int DesktopWidth => SourceWidth > 0 ? SourceWidth : Width;

    /// <summary>Monitor height in desktop pixels (<see cref="SourceHeight"/>, else <see cref="Height"/>).</summary>
    public int DesktopHeight => SourceHeight > 0 ? SourceHeight : Height;

    /// <summary>Bytes <see cref="PixelData"/> needs for this size and format.</summary>
    public long RequiredBytes => PixelFormat == VideoPixelFormat.NV12
        ? (long)Width * Height * 3 / 2
        : (long)Width * Height * 4;

    /// <summary>
    /// Gets or sets the dirty regions.
    /// </summary>
    public List<DirtyRegion> DirtyRegions { get; set; } = new();

    /// <summary>
    /// Gets or sets whether this frame is a keyframe (I-frame).
    /// </summary>
    public bool IsKeyFrame { get; set; }

    /// <summary>
    /// Whether this is not the screen but a stand-in: Windows does not let the screen be captured
    /// now (locked, a permission prompt, or a Remote Desktop session nobody is connected to).
    /// </summary>
    public bool IsPlaceholder { get; set; }

    /// <summary>
    /// The <see cref="DisplayInfo.Id"/> of the screen this frame shows; null for a stand-in.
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