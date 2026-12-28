using System;
using System.Collections.Generic;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Input;

/// <summary>
/// Pure helpers for SendInput: absolute mouse coordinates and extended keys.
/// </summary>
public static class InputMapping
{
    /// <summary>Largest normalized coordinate.</summary>
    public const int NormalizedMax = 65535;

    /// <summary>
    /// Converts a desktop pixel to the normalized coordinates SendInput expects with
    /// MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK.
    /// Maps a pixel on the virtual desktop (all monitors; the primary monitor's top-left
    /// is 0,0 and other monitors may be negative) to 0..65535. Windows maps a normalized
    /// value n back to the pixel n * width / 65536, so rounding up lands on the pixel
    /// itself. Points outside the virtual desktop are clamped to its edge.
    /// </summary>
    public static (int X, int Y) NormalizeAbsolute(int x, int y, int virtualLeft, int virtualTop, int virtualWidth, int virtualHeight)
    {
        return (Axis(x - virtualLeft, virtualWidth), Axis(y - virtualTop, virtualHeight));
    }

    private static int Axis(int offset, int size)
    {
        if (size <= 0)
        {
            return 0;
        }
        offset = Math.Clamp(offset, 0, size - 1);
        var normalized = (int)Math.Ceiling(offset * 65536.0 / size);
        return Math.Min(normalized, NormalizedMax);
    }

    /// <summary>
    /// Virtual keys whose scan code needs the E0 (extended) prefix. Injected by scan code
    /// without it, the arrow keys, Insert/Delete/Home/End/Page Up/Page Down arrive as the
    /// numeric keypad keys (digits while Num Lock is on).
    /// </summary>
    public static bool IsExtendedKey(ushort virtualKey) => virtualKey switch
    {
        0x21 or 0x22 or 0x23 or 0x24 => true, // Page Up, Page Down, End, Home
        0x25 or 0x26 or 0x27 or 0x28 => true, // arrows
        0x2C or 0x2D or 0x2E => true,         // Print Screen, Insert, Delete
        0x5B or 0x5C or 0x5D => true,         // left/right Windows, Applications
        0x6F => true,                         // numeric keypad divide
        0x90 => true,                         // Num Lock
        0xA3 or 0xA5 => true,                 // right Ctrl, right Alt
        _ => false,
    };

    /// <summary>
    /// Keys that no single scan code stands for: Pause's own one means Num Lock.
    /// They are injected by virtual key.
    /// </summary>
    public static bool IsKeyOnly(ushort virtualKey) => virtualKey == 0x13;

    /// <summary>MOUSEINPUT.mouseData of a button: which X button it is, 0 for the others.</summary>
    public static uint XButtonData(MouseButton button) => button switch
    {
        MouseButton.XButton1 => 1,
        MouseButton.XButton2 => 2,
        _ => 0,
    };

    /// <summary>
    /// The left and right Shift, Ctrl, Alt and Windows keys with their scan codes, as
    /// <see cref="InputInjector.ReleaseStuckModifiers"/> releases them.
    /// </summary>
    public static IReadOnlyList<(ushort VirtualKey, ushort ScanCode, bool Extended)> Modifiers { get; } = new[]
    {
        ((ushort)0xA0, (ushort)0x2A, false), // left Shift
        ((ushort)0xA1, (ushort)0x36, false), // right Shift
        ((ushort)0xA2, (ushort)0x1D, false), // left Ctrl
        ((ushort)0xA3, (ushort)0x1D, true),  // right Ctrl
        ((ushort)0xA4, (ushort)0x38, false), // left Alt
        ((ushort)0xA5, (ushort)0x38, true),  // right Alt (AltGr)
        ((ushort)0x5B, (ushort)0x5B, true),  // left Windows
        ((ushort)0x5C, (ushort)0x5C, true),  // right Windows
    };
}
