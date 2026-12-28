using System.Buffers.Binary;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Synergy;

/// <summary>Something that one computer tells another and that must arrive.</summary>
public abstract record KvmEvent
{
    /// <summary>The bytes that <see cref="Parse"/> reads.</summary>
    public byte[] Encode()
    {
        switch (this)
        {
            case StatusEvent e:
                var status = new byte[3 + e.Screens.Screens.Count * 17];
                status[0] = 1;
                status[1] = Flag(e.Ready);
                status[2] = (byte)e.Screens.Screens.Count;
                for (var i = 0; i < e.Screens.Screens.Count; i++)
                {
                    var s = e.Screens.Screens[i];
                    var at = status.AsSpan(3 + i * 17);
                    Write(at, s.X, s.Y, s.Width, s.Height);
                    at[16] = Flag(s.Primary);
                }
                return status;
            case EnterEvent e:
                var enter = new byte[9];
                enter[0] = 2;
                Write(enter.AsSpan(1), e.X, e.Y);
                return enter;
            case LeaveEvent:
                return [3];
            case ButtonEvent e:
                var button = new byte[11];
                button[0] = 4;
                button[1] = (byte)e.Button;
                button[2] = Flag(e.Down);
                Write(button.AsSpan(3), e.X, e.Y);
                return button;
            case WheelEvent e:
                var wheel = new byte[6];
                wheel[0] = 5;
                wheel[1] = Flag(e.Horizontal);
                Write(wheel.AsSpan(2), e.Delta);
                return wheel;
            case KeyEvent e:
                var key = new byte[7];
                key[0] = 6;
                key[1] = Flag(e.Down);
                key[2] = Flag(e.Extended);
                BinaryPrimitives.WriteUInt16LittleEndian(key.AsSpan(3), e.VirtualKey);
                BinaryPrimitives.WriteUInt16LittleEndian(key.AsSpan(5), e.ScanCode);
                return key;
            default:
                throw new NotSupportedException(GetType().Name);
        }
    }

    /// <summary>Reads an event; null for one that this version does not know.</summary>
    public static KvmEvent? Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return null;
        switch (data[0])
        {
            case 1 when data.Length >= 3 && data.Length >= 3 + data[2] * 17:
                var screens = new ScreenRect[data[2]];
                for (var i = 0; i < screens.Length; i++)
                {
                    var at = data[(3 + i * 17)..];
                    screens[i] = new ScreenRect(Read(at, 0), Read(at, 1), Read(at, 2), Read(at, 3), at[16] != 0);
                }
                return new StatusEvent(data[1] != 0, new ScreenMap(screens));
            case 2 when data.Length >= 9:
                return new EnterEvent(Read(data[1..], 0), Read(data[1..], 1));
            case 3:
                return new LeaveEvent();
            case 4 when data.Length >= 11 && data[1] <= (byte)MouseButton.XButton2:
                return new ButtonEvent((MouseButton)data[1], data[2] != 0, Read(data[3..], 0), Read(data[3..], 1));
            case 5 when data.Length >= 6:
                return new WheelEvent(Read(data[2..], 0), data[1] != 0);
            case 6 when data.Length >= 7:
                return new KeyEvent(BinaryPrimitives.ReadUInt16LittleEndian(data[3..]), BinaryPrimitives.ReadUInt16LittleEndian(data[5..]), data[2] != 0, data[1] != 0);
            default:
                return null;
        }
    }

    private static byte Flag(bool value) => value ? (byte)1 : (byte)0;

    private static void Write(Span<byte> to, params int[] values)
    {
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(to[(i * 4)..], values[i]);
    }

    private static int Read(ReadOnlySpan<byte> from, int index) => BinaryPrimitives.ReadInt32LittleEndian(from[(index * 4)..]);
}

/// <summary>Whether the mouse may come to the sender, and the sender's monitors.</summary>
public sealed record StatusEvent(bool Ready, ScreenMap Screens) : KvmEvent;

/// <summary>The sender's mouse is on the receiver's screen now, here.</summary>
public sealed record EnterEvent(int X, int Y) : KvmEvent;

/// <summary>It is no longer.</summary>
public sealed record LeaveEvent : KvmEvent;

/// <summary>A mouse button went down or up, with the mouse here.</summary>
public sealed record ButtonEvent(MouseButton Button, bool Down, int X, int Y) : KvmEvent;

/// <summary>The wheel turned; 120 is one notch.</summary>
public sealed record WheelEvent(int Delta, bool Horizontal) : KvmEvent;

/// <summary>A key went down (again, when it is held) or up.</summary>
public sealed record KeyEvent(ushort VirtualKey, ushort ScanCode, bool Extended, bool Down) : KvmEvent;
