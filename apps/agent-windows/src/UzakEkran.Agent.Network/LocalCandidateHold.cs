using System.Collections.Generic;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Holds a peer connection's local ICE candidates until its session description (the answer
/// to the panel's offer) has been sent. SIPSorcery reports the candidates while the answer is
/// being made, so they used to reach the panel a few milliseconds before the answer; a
/// browser refuses a candidate while it has no remote description, and the panel lost them.
/// </summary>
public sealed class LocalCandidateHold<T>
{
    private readonly object _lock = new();
    private List<T>? _held = new();

    /// <summary>
    /// Holds the candidate while the description has not gone out yet. False: it has, the
    /// caller sends the candidate itself.
    /// </summary>
    public bool TryHold(T candidate)
    {
        lock (_lock)
        {
            if (_held == null) return false;
            _held.Add(candidate);
            return true;
        }
    }

    /// <summary>
    /// The description went out: returns the held candidates in the order they came. Later
    /// candidates are no longer held.
    /// </summary>
    public IReadOnlyList<T> Release()
    {
        lock (_lock)
        {
            var held = _held ?? new List<T>();
            _held = null;
            return held;
        }
    }
}
