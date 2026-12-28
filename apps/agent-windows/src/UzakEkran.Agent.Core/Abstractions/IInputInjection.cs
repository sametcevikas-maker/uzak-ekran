using System;
using System.Threading.Tasks;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform input injection abstraction.
/// Implementations: Windows (SendInput), Linux (uinput/libei), macOS (CGEventPost/VirtualHID).
/// </summary>
public interface IInputInjection : IDisposable
{
    /// <summary>
    /// Injects a mouse move event.
    /// </summary>
    /// <param name="x">X: when absolute, a pixel on the virtual desktop (primary monitor's top-left is 0,0); otherwise a delta.</param>
    /// <param name="y">Y: when absolute, a pixel on the virtual desktop; otherwise a delta.</param>
    /// <param name="absolute">Whether coordinates are an absolute desktop position or a relative delta.</param>
    void InjectMouseMove(int x, int y, bool absolute = true);

    /// <summary>
    /// Injects a mouse button down event.
    /// </summary>
    /// <param name="button">The mouse button.</param>
    void InjectMouseDown(MouseButton button);

    /// <summary>
    /// Injects a mouse button up event.
    /// </summary>
    /// <param name="button">The mouse button.</param>
    void InjectMouseUp(MouseButton button);

    /// <summary>
    /// Injects a mouse wheel event.
    /// </summary>
    /// <param name="delta">Wheel delta (positive = up, negative = down).</param>
    /// <param name="horizontal">Whether it is the horizontal wheel (positive = right).</param>
    void InjectMouseWheel(int delta, bool horizontal = false);

    /// <summary>
    /// Injects a key down event.
    /// </summary>
    /// <param name="keyCode">Platform-specific key code.</param>
    /// <param name="scanCode">Hardware scan code (optional).</param>
    /// <param name="extended">Whether the key is extended.</param>
    void InjectKeyDown(int keyCode, int scanCode = 0, bool extended = false);

    /// <summary>
    /// Injects a key up event.
    /// </summary>
    /// <param name="keyCode">Platform-specific key code.</param>
    /// <param name="scanCode">Hardware scan code (optional).</param>
    /// <param name="extended">Whether the key is extended.</param>
    void InjectKeyUp(int keyCode, int scanCode = 0, bool extended = false);

    /// <summary>
    /// Injects Unicode text input.
    /// </summary>
    /// <param name="text">Text to inject.</param>
    void InjectText(string text);

    /// <summary>
    /// Injects a key press (down and up).
    /// </summary>
    /// <param name="keyCode">Platform-specific key code.</param>
    /// <param name="scanCode">Hardware scan code (optional).</param>
    /// <param name="extended">Whether the key is extended.</param>
    /// <param name="delayMs">Delay between down and up in milliseconds.</param>
    void InjectKeyPress(int keyCode, int scanCode = 0, bool extended = false, int delayMs = 50);

    /// <summary>
    /// Injects a hotkey combination.
    /// </summary>
    /// <param name="modifiers">Modifier keys.</param>
    /// <param name="key">Main key.</param>
    void InjectHotkey(int[] modifiers, int key);

    /// <summary>
    /// Sets the clipboard text.
    /// </summary>
    /// <param name="text">Text to set on clipboard.</param>
    Task SetClipboardTextAsync(string text);

    /// <summary>
    /// Gets the clipboard text.
    /// </summary>
    Task<string> GetClipboardTextAsync();

    /// <summary>
    /// Sets the clipboard image.
    /// </summary>
    /// <param name="imageData">Image data (PNG/JPEG).</param>
    Task SetClipboardImageAsync(byte[] imageData);

    /// <summary>
    /// Gets the clipboard image.
    /// </summary>
    Task<byte[]?> GetClipboardImageAsync();

    /// <summary>
    /// Gets input injection statistics.
    /// </summary>
    InputStatistics GetStatistics();
}

/// <summary>
/// Mouse button enumeration (cross-platform).
/// </summary>
public enum MouseButton
{
    /// <summary>
    /// Left mouse button.
    /// </summary>
    Left = 0,

    /// <summary>
    /// Right mouse button.
    /// </summary>
    Right = 1,

    /// <summary>
    /// Middle mouse button (scroll wheel).
    /// </summary>
    Middle = 2,

    /// <summary>
    /// First X button (typically back button).
    /// </summary>
    XButton1 = 3,

    /// <summary>
    /// Second X button (typically forward button).
    /// </summary>
    XButton2 = 4
}

/// <summary>
/// Input injection statistics.
/// </summary>
public class InputStatistics
{
    /// <summary>
    /// Total mouse events injected.
    /// </summary>
    public long MouseEventsInjected { get; set; }

    /// <summary>
    /// Total keyboard events injected.
    /// </summary>
    public long KeyboardEventsInjected { get; set; }

    /// <summary>
    /// Total clipboard operations.
    /// </summary>
    public long ClipboardOperations { get; set; }

    /// <summary>
    /// Average injection latency in microseconds.
    /// </summary>
    public double AverageInjectionLatencyUs { get; set; }

    /// <summary>
    /// Failed injection count.
    /// </summary>
    public long FailedInjections { get; set; }
}