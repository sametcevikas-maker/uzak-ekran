using System.Security.Cryptography;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Keeps clipboard sync from bouncing the same content back and forth.
/// </summary>
/// <remarks>
/// Three checks work together:
/// <list type="bullet">
/// <item>Every envelope carries its origin id; content that started here is never applied again.</item>
/// <item>Sequence numbers are tracked per origin; duplicates and stale copies are dropped.</item>
/// <item>The hash of content written from a peer is remembered, so the clipboard-change
/// notification caused by that write is not sent back out.</item>
/// <item>The hash of the last content sent is remembered, so repeated change
/// notifications for one copy are sent once.</item>
/// </list>
/// Thread-safe.
/// </remarks>
public sealed class ClipboardLoopGuard
{
    private readonly object _lock = new();
    private readonly Dictionary<string, long> _lastSequence = new(StringComparer.Ordinal);
    private long _sequence;
    private string? _lastAppliedHash;
    private string? _lastSentHash;

    /// <summary>Creates a guard for the given local origin id.</summary>
    public ClipboardLoopGuard(string origin)
    {
        Origin = origin;
    }

    /// <summary>The local origin id written into outgoing envelopes.</summary>
    public string Origin { get; }

    /// <summary>
    /// Decides whether an incoming envelope should be written to the local
    /// clipboard, and records it if so.
    /// </summary>
    public bool TryAcceptRemote(ClipboardEnvelope envelope)
    {
        if (string.IsNullOrEmpty(envelope.Origin) || envelope.Origin == Origin) return false;

        lock (_lock)
        {
            if (_lastSequence.TryGetValue(envelope.Origin, out var last) && envelope.Sequence <= last)
                return false;

            _lastSequence[envelope.Origin] = envelope.Sequence;
            var hash = ComputeHash(envelope.Snapshot);
            _lastAppliedHash = hash;
            // The clipboard now holds peer content, so a later local copy of what we
            // sent before is a new copy and should go out again.
            _lastSentHash = null;
            return true;
        }
    }

    /// <summary>
    /// Decides whether a local clipboard change should be sent. Returns the
    /// envelope to send, or null when the change is an echo of content that a
    /// peer just wrote, or the same content that was sent last.
    /// </summary>
    public ClipboardEnvelope? TryCreateOutgoing(ClipboardSnapshot snapshot)
    {
        if (snapshot.IsEmpty) return null;
        var hash = ComputeHash(snapshot);

        lock (_lock)
        {
            if (hash == _lastAppliedHash)
            {
                // The change notification caused by our own write. Consume it once, so
                // the user copying the same content again later is still sent.
                _lastAppliedHash = null;
                _lastSentHash = hash;
                return null;
            }
            if (hash == _lastSentHash) return null;
            _lastSentHash = hash;
            return new ClipboardEnvelope { Origin = Origin, Sequence = ++_sequence, Snapshot = snapshot };
        }
    }

    /// <summary>
    /// There is a peer that did not get what was sent last: copying the same content again
    /// sends it again.
    /// </summary>
    public void ForgetSent()
    {
        lock (_lock) _lastSentHash = null;
    }

    /// <summary>
    /// Builds an envelope for an explicit request (the peer asked for the
    /// clipboard), bypassing duplicate suppression.
    /// </summary>
    public ClipboardEnvelope CreateForRequest(ClipboardSnapshot snapshot)
    {
        lock (_lock)
        {
            return new ClipboardEnvelope { Origin = Origin, Sequence = ++_sequence, Snapshot = snapshot };
        }
    }

    /// <summary>
    /// Hash of the content used for echo detection. Only plain text, or the
    /// image when there is no text, is hashed: Windows and applications may
    /// rewrite HTML and RTF when they are placed on the clipboard.
    /// </summary>
    public static string ComputeHash(ClipboardSnapshot snapshot)
    {
        var primary = snapshot.Get(ClipboardMime.Text) ?? snapshot.Get(ClipboardMime.Png) ?? snapshot.Formats.FirstOrDefault();
        if (primary == null) return string.Empty;
        using var sha = SHA256.Create();
        var mime = System.Text.Encoding.UTF8.GetBytes(primary.Mime + "\n");
        sha.TransformBlock(mime, 0, mime.Length, null, 0);
        sha.TransformFinalBlock(primary.Data, 0, primary.Data.Length);
        return Convert.ToHexString(sha.Hash!);
    }
}
