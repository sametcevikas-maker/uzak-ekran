using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace UzakEkran.Agent.Input.Clipboard;

/// <summary>
/// Shared clipboard: sends local copies to the connected peer and applies the
/// peer's copies locally, without loops and without leaking password-manager content.
/// </summary>
/// <remarks>
/// Transport-agnostic: the owner of the panel's "clipboard" data channel subscribes to
/// <see cref="MessageReady"/> and passes incoming messages to <see cref="HandleMessage"/>.
/// The connections to the computers beside this one (docs/adr/021) take <see cref="Copied"/>.
/// </remarks>
public sealed class ClipboardSyncService : IDisposable
{
    /// <summary>Legacy message: UTF-8 text without metadata (older panels).</summary>
    public const byte LegacyTextMessageType = 0x20;

    /// <summary>Legacy message: the peer asks for the current clipboard.</summary>
    public const byte RequestMessageType = 0x23;

    private readonly ILogger<ClipboardSyncService> _logger;
    private readonly ClipboardSyncConfig _config;
    private readonly IClipboardAccess _clipboard;
    private readonly ClipboardLoopGuard _guard;
    private readonly ClipboardChunkAssembler _assembler;
    private readonly Timer _debounce;
    private int _transferId = Random.Shared.Next();
    private bool _started;

    /// <summary>Raised with each data-channel message (type byte included) to send to the peer.</summary>
    public event Action<byte[]>? MessageReady;

    /// <summary>
    /// Raised with all messages of something that was just copied on this computer. What a peer
    /// asked for, or sent, does not raise it.
    /// </summary>
    public event Action<IReadOnlyList<byte[]>>? Copied;

    /// <summary>Creates the service. Call <see cref="Start"/> to begin syncing.</summary>
    public ClipboardSyncService(ILogger<ClipboardSyncService> logger, IOptions<ClipboardSyncConfig> config, IClipboardAccess clipboard)
    {
        _logger = logger;
        _config = config.Value;
        _clipboard = clipboard;
        _guard = new ClipboardLoopGuard(Guid.NewGuid().ToString("N"));
        _assembler = new ClipboardChunkAssembler(_config.MaxPayloadBytes);
        _debounce = new Timer(_ => SendLocalClipboard(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The origin id this agent writes into outgoing clipboard messages.</summary>
    public string Origin => _guard.Origin;

    /// <summary>Starts watching the local clipboard. Returns false when sync is off or unavailable.</summary>
    public bool Start()
    {
        if (_started) return true;
        if (!_config.Enabled)
        {
            _logger.LogInformation("Clipboard sync is turned off (Agent:Clipboard:Enabled)");
            return false;
        }
        _clipboard.Changed += OnClipboardChanged;
        _started = _clipboard.Start();
        if (!_started)
        {
            _clipboard.Changed -= OnClipboardChanged;
            _logger.LogWarning("Clipboard sync unavailable: the clipboard listener did not start");
        }
        return _started;
    }

    /// <summary>Stops watching the local clipboard.</summary>
    public void Stop()
    {
        if (!_started) return;
        _clipboard.Changed -= OnClipboardChanged;
        _clipboard.Stop();
        _debounce.Change(Timeout.Infinite, Timeout.Infinite);
        _started = false;
    }

    /// <summary>A peer joined: what was copied before is sent when it is copied again.</summary>
    public void PeerJoined() => _guard.ForgetSent();

    /// <summary>Puts the pieces of one more connection's large copies together.</summary>
    public ClipboardChunkAssembler NewAssembler() => new(_config.MaxPayloadBytes);

    /// <summary>
    /// Handles one message from the "clipboard" data channel. Returns false when
    /// the message type is not a clipboard-sync message. Of several connections all but
    /// one bring their own <paramref name="assembler"/>.
    /// </summary>
    public bool HandleMessage(byte messageType, ReadOnlySpan<byte> payload, ClipboardChunkAssembler? assembler = null)
    {
        switch (messageType)
        {
            case ClipboardSyncProtocol.SyncMessageType:
                if (_started) Apply(payload);
                return true;

            case ClipboardSyncProtocol.ChunkMessageType:
                if (!_started) return true;
                var complete = (assembler ?? _assembler).Add(payload);
                if (complete != null) Apply(complete);
                return true;

            case LegacyTextMessageType:
                if (_started && payload.Length > 0)
                {
                    var legacy = new ClipboardSnapshot();
                    legacy.Formats.Add(new ClipboardFormatData(ClipboardMime.Text, payload.ToArray()));
                    _clipboard.Write(legacy);
                }
                return true;

            case RequestMessageType:
                if (_started) SendLocalClipboard(explicitRequest: true);
                return true;

            default:
                return false;
        }
    }

    private void OnClipboardChanged()
    {
        // Programs often update the clipboard several times for one copy.
        _debounce.Change(Math.Max(0, _config.DebounceMs), Timeout.Infinite);
    }

    private void SendLocalClipboard() => SendLocalClipboard(explicitRequest: false);

    private void SendLocalClipboard(bool explicitRequest)
    {
        try
        {
            var snapshot = _clipboard.Read(_config.IncludeImages, _config.IncludeRichText);
            if (snapshot != null && !_config.IncludeFiles) snapshot.Formats.RemoveAll(f => f.Mime == ClipboardMime.FileList);
            if (snapshot == null || snapshot.IsEmpty) return;

            if (snapshot.IsSecret && !_config.SyncSecrets)
            {
                _logger.LogInformation("Clipboard content marked as sensitive by its source; not sent");
                return;
            }

            var payload = EncodeWithinLimit(snapshot, explicitRequest);
            if (payload == null) return;

            var id = (uint)Interlocked.Increment(ref _transferId);
            var messages = ClipboardSyncProtocol.Frame(payload, _config.ChunkSize, id);
            foreach (var message in messages)
            {
                MessageReady?.Invoke(message);
            }
            if (!explicitRequest) Copied?.Invoke(messages);
            _logger.LogDebug("Clipboard sent: {Formats} ({Bytes} bytes)",
                string.Join(", ", snapshot.Formats.Select(f => f.Mime)), payload.Length);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send clipboard");
        }
    }

    private byte[]? EncodeWithinLimit(ClipboardSnapshot snapshot, bool explicitRequest)
    {
        if (snapshot.TotalBytes > _config.MaxPayloadBytes)
        {
            // Keep the text if the image is what makes it too large.
            snapshot.Formats.RemoveAll(f => f.Mime == ClipboardMime.Png);
            if (snapshot.IsEmpty || snapshot.TotalBytes > _config.MaxPayloadBytes)
            {
                _logger.LogWarning("Clipboard content is larger than {Max} bytes; not sent", _config.MaxPayloadBytes);
                return null;
            }
            _logger.LogInformation("Clipboard image is larger than {Max} bytes; sending text only", _config.MaxPayloadBytes);
        }

        var envelope = explicitRequest ? _guard.CreateForRequest(snapshot) : _guard.TryCreateOutgoing(snapshot);
        return envelope == null ? null : ClipboardSyncProtocol.Encode(envelope);
    }

    private void Apply(ReadOnlySpan<byte> payload)
    {
        var envelope = ClipboardSyncProtocol.Decode(payload, _config.MaxPayloadBytes);
        if (envelope == null)
        {
            _logger.LogWarning("Malformed clipboard message ({Bytes} bytes) ignored", payload.Length);
            return;
        }

        var snapshot = envelope.Snapshot;
        if (snapshot.IsSecret && !_config.SyncSecrets)
        {
            _logger.LogInformation("Sensitive clipboard content from peer ignored (SyncSecrets is off)");
            return;
        }
        if (!_config.IncludeImages) snapshot.Formats.RemoveAll(f => f.Mime == ClipboardMime.Png);
        if (!_config.IncludeRichText) snapshot.Formats.RemoveAll(f => f.Mime is ClipboardMime.Html or ClipboardMime.Rtf);
        snapshot.Formats.RemoveAll(f => f.Mime is not (ClipboardMime.Text or ClipboardMime.Html or ClipboardMime.Rtf or ClipboardMime.Png));
        if (snapshot.IsEmpty) return;

        if (!_guard.TryAcceptRemote(envelope))
        {
            _logger.LogDebug("Clipboard message from {Origin} #{Seq} skipped (own or already applied)", envelope.Origin, envelope.Sequence);
            return;
        }

        if (_clipboard.Write(snapshot))
        {
            _logger.LogInformation("Clipboard updated from peer: {Formats}", string.Join(", ", snapshot.Formats.Select(f => f.Mime)));
        }
        else
        {
            _logger.LogWarning("Clipboard could not be written");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _debounce.Dispose();
    }
}
