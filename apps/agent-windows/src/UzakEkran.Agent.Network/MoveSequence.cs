namespace UzakEkran.Agent.Network;

/// <summary>
/// Order of mouse moves that arrive on the unordered "input-move" channel (and the moves
/// with a sequence number the panel sends on "input" ahead of a click). A move older than
/// one already applied would pull the pointer back, so it is dropped. Sequence numbers are
/// uint32 and may wrap; the comparison is on the difference.
/// </summary>
public sealed class MoveSequence
{
    private uint _last;
    private bool _any;
    private readonly object _lock = new();

    /// <summary>True if <paramref name="seq"/> is newer than every move accepted so far.</summary>
    public bool Accept(uint seq)
    {
        lock (_lock)
        {
            if (_any && (int)(seq - _last) <= 0)
            {
                return false;
            }
            _last = seq;
            _any = true;
            return true;
        }
    }

    /// <summary>A new session starts counting again.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _any = false;
            _last = 0;
        }
    }
}
