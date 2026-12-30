using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Synergy;

namespace UzakEkran.Agent.Network;

/// <summary>
/// A WebRTC connection to every other computer on the desk (docs/adr/021). The control plane
/// passes on only how they find each other ("kvm-signal"). Of two computers the one with the
/// lower ID calls. Events go as the packets of a sound track that carries no sound: they are
/// encrypted like sound, and leave at once. What was copied is no hurry and may be large: it
/// takes the connection's data channel.
/// </summary>
public sealed class KvmLinks : IKvmLinks, IDisposable
{
    /// <summary>
    /// The mouse does not stay on a computer that sent nothing for this long (ms). Over Wi-Fi
    /// and the internet a path may stall for a second or two and then go on.
    /// </summary>
    public const int SilenceMs = 3000;
    /// <summary>After this long the connection is given up and made anew (ms).</summary>
    public const int GiveUpMs = 10_000;

    private const int ConnectMs = 15_000;
    private const int MaxRetryMs = 30_000;
    /// <summary>So much of a copy is handed to the data channel ahead; the rest can still be called off.</summary>
    private const int MaxBuffered = 32 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly NetworkConfig _config;
    private readonly ILogger<KvmLinks> _logger;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, Link> _links = new();
    private readonly Dictionary<string, (long At, int Wait)> _retries = [];
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private KvmDesk _desk = KvmDesk.Empty;
    private volatile bool _disposed;

    /// <summary>Starts without connections.</summary>
    public KvmLinks(NetworkConfig config, ILogger<KvmLinks> logger)
    {
        _config = config;
        _logger = logger;
        _thread = new Thread(Run) { IsBackground = true, Name = "KVM links", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <inheritdoc />
    public event Action<string>? Opened;
    /// <inheritdoc />
    public event Action<string>? Closed;
    /// <inheritdoc />
    public event Action<string>? Silent;
    /// <inheritdoc />
    public event Action<string>? Heard;
    /// <inheritdoc />
    public event Action<string, KvmEvent>? Received;
    /// <inheritdoc />
    public event Action<string, int, int>? Pointed;
    /// <summary>Raised with each message that another computer gave to its <see cref="Share"/>.</summary>
    public event Action<string, byte[]>? Shared;
    /// <summary>Raised with a "kvm-signal" payload that must go to a computer.</summary>
    public event Action<string, JsonElement>? SignalReady;

    /// <summary>The computers that there is a connection to.</summary>
    public IReadOnlyList<string> Linked => _links.Values.Where(l => l.Open).Select(l => l.Id).Order().ToList();

    /// <summary>Sets which computers to be connected to.</summary>
    public void SetDesk(KvmDesk desk)
    {
        lock (_gate)
        {
            _desk = desk;
            _retries.Clear();
            foreach (var link in _links.Values.Where(l => desk.Find(l.Id) == null)) Close(link, "no longer on the desk");
            // Its agent may have started again; it knows nothing of this connection then.
            foreach (var link in _links.Values.Where(l => l.Quiet && desk.Find(l.Id)!.Online)) Close(link, "it is silent, and the control plane sees it");
        }
        _wake.Set();
    }

    /// <inheritdoc />
    public void Send(string id, KvmEvent e)
    {
        if (!_links.TryGetValue(id, out var link)) return;
        link.Stream.Send(e);
        _wake.Set();
    }

    /// <inheritdoc />
    public void Point(string id, int x, int y)
    {
        if (!_links.TryGetValue(id, out var link)) return;
        link.Stream.Point(x, y);
        _wake.Set();
    }

    /// <summary>
    /// Sends these to every connected computer, in the background and in order. What is left
    /// of an earlier call is not sent any more.
    /// </summary>
    public void Share(IReadOnlyList<byte[]> messages)
    {
        // An agent that is too old for this called without a channel.
        foreach (var link in _links.Values)
        {
            if (!link.Open || link.Channel is not { } channel) continue;
            lock (link.ToShare)
            {
                link.ToShare.Clear();
                foreach (var message in messages) link.ToShare.Enqueue(message);
                if (link.Sharing) continue;
                link.Sharing = true;
            }
            _ = Task.Run(() => ShareAsync(link, channel));
        }
    }

    private async Task ShareAsync(Link link, RTCDataChannel channel)
    {
        try
        {
            while (true)
            {
                while (!link.Gone && (channel.readyState == RTCDataChannelState.connecting || channel.bufferedAmount > MaxBuffered)) await Task.Delay(10);
                lock (link.ToShare)
                {
                    if (link.Gone || !link.ToShare.TryDequeue(out var message))
                    {
                        link.Sharing = false;
                        return;
                    }
                    channel.send(message);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send what was copied to {Computer}", link.Id);
            lock (link.ToShare) link.Sharing = false;
        }
    }

    private void Use(Link link, RTCDataChannel channel)
    {
        channel.onmessage += (_, _, message) =>
        {
            if (!link.Gone && message.Length > 0) Shared?.Invoke(link.Id, message);
        };
        link.Channel = channel;
    }

    /// <summary>Takes a "kvm-signal" payload that another computer sent.</summary>
    public void Signal(string from, JsonElement payload)
    {
        try
        {
            if (payload.Deserialize<SignalPayload>(Json) is not { Session.Length: > 0 } signal) return;
            lock (_gate)
            {
                if (_disposed) return;
                if (signal.Kind == "offer" && signal.Sdp != null)
                {
                    Answer(from, signal);
                    return;
                }
                // What is left of an earlier attempt is not for this one.
                if (!_links.TryGetValue(from, out var link) || link.Session != signal.Session) return;
                if (signal.Kind == "answer" && signal.Sdp != null) Describe(link, RTCSdpType.answer, signal.Sdp);
                else if (signal is { Kind: "ice", Candidate: { } candidate })
                {
                    if (link.Early is { } early) early.Add(candidate);
                    else link.Connection.addIceCandidate(candidate);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not use a signal from {Computer}", from);
        }
    }

    private void Call(string id)
    {
        var link = Create(id, Guid.NewGuid().ToString("N"));
        // Before there is a connection this does not wait.
        Use(link, link.Connection.createDataChannel("clipboard", new RTCDataChannelInit { ordered = true }).GetAwaiter().GetResult());
        var offer = link.Connection.createOffer();
        link.Connection.setLocalDescription(offer);
        Tell(link, new SignalPayload("offer", link.Session, offer.sdp));
        SendCandidates(link);
    }

    private void Answer(string from, SignalPayload offer)
    {
        if (_links.TryGetValue(from, out var old)) Close(old, "it calls again");
        var link = Create(from, offer.Session);
        link.Connection.ondatachannel += channel => Use(link, channel);
        Describe(link, RTCSdpType.offer, offer.Sdp!);
        var answer = link.Connection.createAnswer();
        link.Connection.setLocalDescription(answer);
        Tell(link, new SignalPayload("answer", link.Session, answer.sdp));
        SendCandidates(link);
    }

    private Link Create(string id, string session)
    {
        var connection = PeerConnections.Create(WebRtcClient.BuildRtcConfiguration(_config, _logger), _logger);
        connection.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU), MediaStreamStatusEnum.SendRecv));
        var link = new Link(id, session, connection, new EventStream(
            e => Received?.Invoke(id, e),
            (x, y) => Pointed?.Invoke(id, x, y)));
        _links[id] = link;

        connection.onicecandidate += candidate =>
        {
            if (candidate != null && !link.Hold.TryHold(candidate)) SendCandidate(link, candidate);
        };
        connection.onconnectionstatechange += state =>
        {
            if (state == RTCPeerConnectionState.connected) Open(link);
            else if (state is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed) Close(link, $"connection {state}");
        };
        connection.OnRtpPacketReceived += (_, _, packet) =>
        {
            if (link.Gone) return;
            var silence = Now - link.HeardAt;
            var lost = (ushort)(packet.Header.SequenceNumber - link.LastPacket - 1);
            link.HeardAt = Now;
            link.LastPacket = packet.Header.SequenceNumber;
            // The other side may be ready, and send, a moment before this one is.
            if (!link.Open) Open(link);
            else if (link.Quiet) Hear(link, silence, lost);
            if (link.Stream.Received(packet.Payload)) _wake.Set();
        };
        return link;
    }

    private void Describe(Link link, RTCSdpType type, string sdp)
    {
        var result = link.Connection.setRemoteDescription(new RTCSessionDescriptionInit { type = type, sdp = SdpCandidates.WithoutEnd(sdp) });
        if (result != SetDescriptionResultEnum.OK) _logger.LogWarning("{Type} from {Computer} not accepted: {Result}", type, link.Id, result);
        var early = link.Early;
        link.Early = null;
        foreach (var candidate in early ?? []) link.Connection.addIceCandidate(candidate);
    }

    private void SendCandidates(Link link)
    {
        foreach (var candidate in link.Hold.Release()) SendCandidate(link, candidate);
    }

    private void SendCandidate(Link link, RTCIceCandidate candidate) => Tell(link, new SignalPayload("ice", link.Session, Candidate: new RTCIceCandidateInit
    {
        candidate = candidate.candidate,
        sdpMid = candidate.sdpMid ?? "0",
        sdpMLineIndex = candidate.sdpMLineIndex,
        usernameFragment = candidate.usernameFragment,
    }));

    private void Tell(Link link, SignalPayload payload) =>
        SignalReady?.Invoke(link.Id, JsonSerializer.SerializeToElement(payload, Json));

    private void Open(Link link)
    {
        lock (_gate)
        {
            if (link.Open || link.Gone) return;
            link.HeardAt = Now;
            _retries.Remove(link.Id);
            // The address shows the way: the local network, Tailscale (100.64.0.0/10) or the internet.
            var there = link.Connection.GetRtpChannel()?.NominatedEntry?.RemoteCandidate;
            _logger.LogInformation("Connected to {Computer} for the shared mouse, at {Remote} ({RemoteType})", link.Id, there?.DestinationEndPoint, there?.type);
            Opened?.Invoke(link.Id);
            link.Open = true;
        }
        _wake.Set();
    }

    /// <summary>Nothing came for <see cref="SilenceMs"/>. The connection stays: mostly the path is back soon.</summary>
    private void Quiet(Link link)
    {
        lock (_gate)
        {
            if (link.Quiet || link.Gone || Now - link.HeardAt <= SilenceMs) return;
            link.Quiet = true;
            _logger.LogInformation("{Computer} is silent; the mouse waits for it", link.Id);
            Silent?.Invoke(link.Id);
        }
    }

    private void Hear(Link link, long silence, int lost)
    {
        lock (_gate)
        {
            if (!link.Quiet || link.Gone) return;
            link.Quiet = false;
            // None lost: the path, or one of the computers, only stood still.
            _logger.LogInformation("{Computer} is heard again after {Silence} ms, {Lost} packets were lost", link.Id, silence, lost);
            Heard?.Invoke(link.Id);
        }
    }

    private void Close(Link link, string why)
    {
        lock (_gate)
        {
            if (link.Gone) return;
            link.Gone = true;
            _links.TryRemove(new KeyValuePair<string, Link>(link.Id, link));
            var wait = _retries.TryGetValue(link.Id, out var last) ? Math.Min(last.Wait * 2, MaxRetryMs) : 1000;
            _retries[link.Id] = (Now + wait, wait);
            _logger.LogInformation("Shared mouse connection to {Computer} ended: {Reason}", link.Id, why);
            if (link.Open) Closed?.Invoke(link.Id);
            link.Open = false;
        }
        link.Connection.close();
        link.Connection.Dispose();
    }

    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    private void Run()
    {
        while (!_disposed)
        {
            var wait = 1000;
            try
            {
                foreach (var link in _links.Values.Where(l => l.Open))
                {
                    if (Now - link.HeardAt > GiveUpMs)
                    {
                        Close(link, "it went silent");
                        continue;
                    }
                    if (!link.Quiet && Now - link.HeardAt > SilenceMs) Quiet(link);
                    if (link.Stream.Next(Now) is { } packet) link.Connection.SendRtpRaw(SDPMediaTypesEnum.audio, packet, link.Timestamp++, 0, 0);
                    wait = Math.Min(wait, link.Stream.DueIn(Now));
                }
                if (Now >= _checkAt) Check();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Shared mouse connections");
                wait = Math.Max(wait, 10);
            }
            if (wait > 0) _wake.WaitOne(wait);
        }
    }

    private long _checkAt;

    /// <summary>Calls the computers that are not connected, and gives up on calls without an answer.</summary>
    private void Check()
    {
        _checkAt = Now + 500;
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var link in _links.Values.Where(l => !l.Open && Now - l.HeardAt > ConnectMs)) Close(link, "no path to it was found");
            foreach (var other in _desk.Others)
            {
                if (!other.Online || string.CompareOrdinal(_desk.Self, other.Id) > 0 || _links.ContainsKey(other.Id)) continue;
                if (!_retries.TryGetValue(other.Id, out var retry) || Now >= retry.At) Call(other.Id);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var link in _links.Values) Close(link, "the agent stops");
        }
        _wake.Set();
        _thread.Join(2000);
    }

    private sealed class Link(string id, string session, RTCPeerConnection connection, EventStream stream)
    {
        public string Id { get; } = id;
        public string Session { get; } = session;
        public RTCPeerConnection Connection { get; } = connection;
        public EventStream Stream { get; } = stream;
        public LocalCandidateHold<RTCIceCandidate> Hold { get; } = new();
        /// <summary>Candidates that came before the description; null once it is set.</summary>
        public List<RTCIceCandidateInit>? Early { get; set; } = [];
        public uint Timestamp { get; set; }
        /// <summary>For what is shared; null while the other side has not opened one.</summary>
        public volatile RTCDataChannel? Channel;
        /// <summary>Messages that <see cref="Channel"/> did not get yet. Its lock also guards <see cref="Sharing"/>.</summary>
        public Queue<byte[]> ToShare { get; } = new();
        public bool Sharing;
        /// <summary>When it last sent something; before that, when it was called.</summary>
        public long HeardAt { get => Volatile.Read(ref _heardAt); set => Volatile.Write(ref _heardAt, value); }
        /// <summary>The number of the last packet that came.</summary>
        public ushort LastPacket { get; set; }
        /// <summary>Open, but nothing came for a while.</summary>
        public volatile bool Quiet;
        public volatile bool Open;
        public volatile bool Gone;
        private long _heardAt = Now;
    }

    private sealed record SignalPayload(string Kind, string Session, string? Sdp = null, RTCIceCandidateInit? Candidate = null);
}
