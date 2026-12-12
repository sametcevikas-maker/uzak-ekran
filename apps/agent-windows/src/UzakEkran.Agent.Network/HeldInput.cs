using System.Collections.Generic;
using System.Linq;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Keys and mouse buttons the panel pressed and has not released yet. When the panel
/// goes away (closed tab, lost connection, reloaded page) they are released here, so
/// that a held Ctrl, Shift or Windows key does not turn every later key press on this
/// computer into a shortcut.
/// </summary>
public sealed class HeldInput
{
    private readonly object _lock = new();
    private readonly HashSet<HeldKey> _keys = new();
    private readonly HashSet<byte> _buttons = new();

    /// <summary>A key as the panel's KeyDown/KeyUp messages carry it.</summary>
    public readonly record struct HeldKey(ushort VirtualKey, ushort ScanCode, bool Extended)
    {
        /// <summary>The same physical key: by scan code when the panel sent one.</summary>
        public bool SameKey(HeldKey other) =>
            ScanCode != 0 || other.ScanCode != 0
                ? ScanCode == other.ScanCode && Extended == other.Extended
                : VirtualKey == other.VirtualKey;
    }

    /// <summary>A key went down.</summary>
    public void KeyDown(HeldKey key)
    {
        lock (_lock)
        {
            if (!_keys.Any(k => k.SameKey(key)))
            {
                _keys.Add(key);
            }
        }
    }

    /// <summary>A key came up.</summary>
    public void KeyUp(HeldKey key)
    {
        lock (_lock)
        {
            _keys.RemoveWhere(k => k.SameKey(key));
        }
    }

    /// <summary>A mouse button went down.</summary>
    public void ButtonDown(byte button)
    {
        lock (_lock) _buttons.Add(button);
    }

    /// <summary>A mouse button came up.</summary>
    public void ButtonUp(byte button)
    {
        lock (_lock) _buttons.Remove(button);
    }

    /// <summary>Everything still held, emptied: the caller releases them.</summary>
    public (IReadOnlyList<HeldKey> Keys, IReadOnlyList<byte> Buttons) TakeAll()
    {
        lock (_lock)
        {
            var keys = _keys.ToList();
            var buttons = _buttons.ToList();
            _keys.Clear();
            _buttons.Clear();
            return (keys, buttons);
        }
    }
}
