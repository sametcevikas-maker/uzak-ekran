using System.Drawing;
using System.Runtime.InteropServices;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Source of the local mouse position that KVM mode polls for edge detection.
/// </summary>
public interface ICursorPositionProvider
{
    /// <summary>Returns false when the position can't be read.</summary>
    bool TryGetPosition(out Point position);
}

/// <summary>Reads the real cursor with GetCursorPos (Windows).</summary>
public sealed class Win32CursorPositionProvider : ICursorPositionProvider
{
    /// <inheritdoc />
    public bool TryGetPosition(out Point position)
    {
        position = default;
        if (!OperatingSystem.IsWindows()) return false;
        if (!GetCursorPos(out var p)) return false;
        position = new Point(p.X, p.Y);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);
}
