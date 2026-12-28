using System.Buffers.Binary;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// One end of a connection between two computers, over packets that may get lost. Events
/// arrive once and in order: every packet repeats those that the other side has not confirmed.
/// Of the mouse positions only the newest counts, so a lost one is not sent again.
/// <para>
/// WebRTC's own data channel does this too, but SIPSorcery's sends every 25 ms and repeats a
/// lost packet after a second (docs/adr/021).
/// </para>
/// </summary>
public sealed class EventStream
{
    /// <summary>Longest silence, also when nothing happens (ms).</summary>
    public const int KeepAliveMs = 250;
    /// <summary>Unconfirmed events are sent again after this (ms).</summary>
    public const int RepeatMs = 25;
    /// <summary>Mouse positions are at least this far apart (ms).</summary>
    public const int PointerMs = 4;

    private const byte Version = 1;
    private const int Header = 26;
    private const int MaxPacket = 1100;

    private readonly Action<KvmEvent> _onEvent;
    private readonly Action<int, int> _onPointer;
    private readonly object _lock = new();
    private readonly object _receiving = new();

    // Sending. Sequence numbers count events from 0.
    private readonly Queue<byte[]> _unconfirmed = new();
    private uint _firstUnconfirmed;
    private int _unsent;
    private (int X, int Y) _pointer;
    private uint _pointerSeq;
    private uint _pointerAfter;
    private bool _pointerUnsent;
    private long _pointerSentAt = long.MinValue / 2;
    private long _sentAt = long.MinValue / 2;
    private bool _confirm;

    // Receiving.
    private uint _received;
    private uint _pointerReceived;

    /// <summary>The callbacks come from <see cref="Received"/>, one at a time.</summary>
    public EventStream(Action<KvmEvent> onEvent, Action<int, int> onPointer)
    {
        _onEvent = onEvent;
        _onPointer = onPointer;
    }

    /// <summary>Queues an event.</summary>
    public void Send(KvmEvent e)
    {
        var data = e.Encode();
        lock (_lock)
        {
            _unconfirmed.Enqueue(data);
            _unsent++;
        }
    }

    /// <summary>Sets where the mouse is.</summary>
    public void Point(int x, int y)
    {
        lock (_lock)
        {
            _pointer = (x, y);
            _pointerSeq++;
            _pointerAfter = _firstUnconfirmed + (uint)_unconfirmed.Count;
            _pointerUnsent = true;
        }
    }

    /// <summary>How long until <see cref="Next"/> has a packet, in milliseconds.</summary>
    public int DueIn(long now)
    {
        lock (_lock)
        {
            if (_unsent > 0 || _confirm) return 0;
            var due = _sentAt + (_unconfirmed.Count > 0 ? RepeatMs : KeepAliveMs);
            if (_pointerUnsent) due = Math.Min(due, _pointerSentAt + PointerMs);
            return (int)Math.Clamp(due - now, 0, KeepAliveMs);
        }
    }

    /// <summary>The packet to send now, or null. <paramref name="now"/> is in milliseconds.</summary>
    public byte[]? Next(long now)
    {
        lock (_lock)
        {
            if (DueIn(now) > 0) return null;

            var events = new List<byte[]>();
            var length = Header;
            foreach (var e in _unconfirmed)
            {
                if (length + 2 + e.Length > MaxPacket || events.Count == byte.MaxValue) break;
                events.Add(e);
                length += 2 + e.Length;
            }

            var packet = new byte[length];
            packet[0] = Version;
            packet[1] = (byte)events.Count;
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(2), _received);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(6), _firstUnconfirmed);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(10), _pointerSeq);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(14), _pointerAfter);
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(18), _pointer.X);
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(22), _pointer.Y);
            var at = Header;
            foreach (var e in events)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(at), (ushort)e.Length);
                e.CopyTo(packet, at + 2);
                at += 2 + e.Length;
            }

            _unsent = 0;
            _confirm = false;
            _sentAt = now;
            if (_pointerUnsent)
            {
                _pointerUnsent = false;
                _pointerSentAt = now;
            }
            return packet;
        }
    }

    /// <summary>Takes a packet of the other side. False: it is not one.</summary>
    public bool Received(byte[] packet)
    {
        if (packet.Length < Header || packet[0] != Version) return false;
        lock (_receiving)
        {
            var confirmed = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(2));
            var first = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(6));
            var events = new List<KvmEvent?>();
            lock (_lock)
            {
                // Compared as a difference: the counters may wrap.
                while (_unconfirmed.Count > 0 && (int)(confirmed - _firstUnconfirmed) > 0)
                {
                    _unconfirmed.Dequeue();
                    _firstUnconfirmed++;
                }
                _confirm |= packet[1] > 0;
                var at = Header;
                for (uint i = 0; i < packet[1]; i++)
                {
                    if (at + 2 > packet.Length) return false;
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(at));
                    if (at + 2 + length > packet.Length) return false;
                    if (first + i == _received)
                    {
                        events.Add(KvmEvent.Parse(packet.AsSpan(at + 2, length)));
                        _received++;
                    }
                    at += 2 + length;
                }
            }
            foreach (var e in events)
            {
                if (e != null) _onEvent(e);
            }

            var pointer = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(10));
            // One from before an event that came already would pull the mouse back.
            if ((int)(pointer - _pointerReceived) > 0 && BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(14)) == _received)
            {
                _pointerReceived = pointer;
                _onPointer(BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(18)), BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(22)));
            }
            return true;
        }
    }
}
