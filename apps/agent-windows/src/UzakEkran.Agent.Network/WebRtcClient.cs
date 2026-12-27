using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Encoders;
using UzakEkran.Agent.Capture;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Input;
using UzakEkran.Agent.Input.Clipboard;
using UzakEkran.Agent.FileTransfer;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using EncodeIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;
using CoreMouseButton = UzakEkran.Agent.Core.Abstractions.MouseButton;
using IAudioEncoder = UzakEkran.Agent.Core.Abstractions.IAudioEncoder;

namespace UzakEkran.Agent.Network;

/// <summary>
/// WebRTC client for peer-to-peer connections via control plane signaling.
/// Uses SIPSorcery for WebRTC implementation with SharpDX for media.
/// </summary>
public sealed class WebRtcClient : IDisposable, ISynergyTransport
{
    private readonly ILogger<WebRtcClient> _logger;
    private readonly NetworkConfig _config;
    private readonly ICapturer _capturer;
    private readonly IInputInjection _inputInjector;
    private readonly HeldInput _heldInput = new();
    private volatile FrameGeometry? _inputGeometry;
    private readonly HttpClient _httpClient;
    private static readonly JsonSerializerOptions SessionDescriptionJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private RTCPeerConnection? _peerConnection;
    private ClientWebSocket? _signalingSocket;
    private CancellationTokenSource? _cts;
    private Task? _signalingTask;
    private Task? _keepAliveTask;

    private readonly ConcurrentDictionary<string, RTCDataChannel> _dataChannels = new();
    // Candidates that came before the offer (or answer) of the panel they are from.
    private readonly ConcurrentQueue<(string? PeerId, RTCIceCandidateInit Candidate)> _pendingIceCandidates = new();
    // The current peer connection's own candidates, held until its answer (or offer) is sent.
    private LocalCandidateHold<RTCIceCandidate> _localCandidates = new();
    private volatile bool _remoteDescriptionSet;
    private volatile bool _isConnected = false;
    private int _abrLoopStarted;
    private string _nodeId = string.Empty;
    private string _peerId = string.Empty;
    private readonly ControlPlaneAuthClient? _auth;
    private readonly ClipboardSyncService? _clipboardSync;
    private readonly FileTransferService? _fileTransfer;
    private string _controlPlaneUrl = string.Empty;

    // File transfer state
    private readonly ConcurrentDictionary<string, FileTransferState> _fileTransfers = new();
    private readonly EncodeIVideoEncoder? _videoEncoder;
    private readonly BitrateController? _bitrateController;
    private SynergyManager? _synergyManager;
    private readonly ISessionRecorder? _sessionRecorder;
    private uint _rtpTimestamp = 0;
    private CapturerVideoSource? _videoSource;
    private MediaStreamTrack? _videoTrack;

    // Sound: sent only to a panel whose offer asks for audio (see AddAudioTrackIfOffered).
    private readonly AudioSender? _audioSender;
    private RTCPeerConnection? _audioPeerConnection;

    public event Action<string>? Connected;
    public event Action<string>? Disconnected;
    public event Action<string, byte[]>? DataReceived;

    /// <summary>
    /// Connects incoming "synergy" data-channel messages to the KVM manager.
    /// </summary>
    public void AttachSynergyManager(SynergyManager manager) => _synergyManager = manager;

    private SelfUpdate? _selfUpdate;
    private UpdateStatus? _reportedUpdate;

    public void AttachSelfUpdate(SelfUpdate update) => _selfUpdate = update;

    private IWakeOnLanService? _wakeOnLan;
    private string? _reportedNetworks;

    public void AttachWakeOnLan(IWakeOnLanService service) => _wakeOnLan = service;

    private RecordingRequests? _recordings;

    /// <summary>Lets the panel list, watch and delete this computer's recordings.</summary>
    public void AttachRecordings(IRecordingLibrary library) =>
        _recordings = new RecordingRequests(library, _httpClient, GetAccessTokenAsync, _logger);

    /// <summary>
    /// Send Synergy data via the "synergy" data channel
    /// </summary>
    public void SendSynergyData(byte[] data)
    {
        if (!_dataChannels.TryGetValue("synergy", out var channel))
        {
            _logger.LogWarning("Synergy data channel not found");
            return;
        }

        try
        {
            channel.send(data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Synergy data");
        }
    }

    /// <summary>
    /// Sends Synergy protocol data (implements ISynergyTransport)
    /// </summary>
    public void Send(byte[] data)
    {
        SendSynergyData(data);
    }

    /// <summary>
    /// Sends data to the remote peer (async) - implements ISynergyTransport
    /// </summary>
    public async Task SendAsync(string peerId, byte[] data, CancellationToken ct = default)
    {
        if (!_dataChannels.TryGetValue("synergy", out var channel))
        {
            _logger.LogWarning("Synergy data channel not found for SendAsync");
            return;
        }

        try
        {
            if (channel.readyState == RTCDataChannelState.open)
            {
                channel.send(data);
            }
            else
            {
                _logger.LogWarning("Synergy channel not open, readyState: {State}", channel.readyState);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send data async to {PeerId}", peerId);
        }
        await Task.CompletedTask;
    }

    /// <summary>
    /// Sends Mesh VPN control data via the "meshvpn" data channel
    /// </summary>
    public void SendMeshVpnData(byte[] data)
    {
        if (!_dataChannels.TryGetValue("meshvpn", out var channel))
        {
            _logger.LogWarning("Mesh VPN data channel not found");
            return;
        }

        try
        {
            channel.send(data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Mesh VPN data");
        }
    }

    public WebRtcClient(
        ILogger<WebRtcClient> logger,
        IOptions<NetworkConfig> config,
        ICapturer capturer,
        IInputInjection inputInjector,
        HttpClient httpClient,
        EncodeIVideoEncoder? videoEncoder = null,
        BitrateController? bitrateController = null,
        SynergyManager? synergyManager = null,
        ControlPlaneAuthClient? authClient = null,
        ClipboardSyncService? clipboardSync = null,
        FileTransferService? fileTransfer = null,
        ISessionRecorder? sessionRecorder = null,
        IAudioCapture? audioCapture = null,
        IAudioEncoder? audioEncoder = null,
        AudioConfig? audioConfig = null,
        Func<bool>? inRemoteDesktop = null)
    {
        _logger = logger;
        _inRemoteDesktop = inRemoteDesktop ?? ConsoleReturn.InRemoteDesktop;
        _config = config.Value;
        _capturer = capturer;
        _inputInjector = inputInjector;
        _httpClient = httpClient;
        _videoEncoder = videoEncoder;
        _bitrateController = bitrateController;
        _synergyManager = synergyManager;
        _sessionRecorder = sessionRecorder;
        if (_sessionRecorder != null)
        {
            _sessionRecorder.StateChanged += WakeStateReport;
        }
        _auth = authClient;
        _clipboardSync = clipboardSync;
        if (_clipboardSync != null)
        {
            _clipboardSync.MessageReady += SendClipboardMessage;
        }
        _fileTransfer = fileTransfer;
        if (_fileTransfer != null)
        {
            _fileTransfer.MessageReady += SendFileMessage;
        }
        if (audioCapture != null && audioEncoder != null && audioConfig is { Enabled: true })
        {
            if (string.Equals(audioEncoder.CodecName, "opus", StringComparison.OrdinalIgnoreCase))
            {
                _audioSender = new AudioSender(audioCapture, audioEncoder, audioConfig, _logger);
            }
            else
            {
                _logger.LogWarning("Audio encoder {Codec} cannot be sent over WebRTC (only Opus); sound is off", audioEncoder.CodecName);
            }
        }
    }

    /// <summary>
    /// Sends a complete file-protocol message (type byte included) on the "file" channel.
    /// Dropped when no peer is connected; the panel resumes the transfer after reconnecting.
    /// </summary>
    private void SendFileMessage(byte[] message)
    {
        if (!_dataChannels.TryGetValue("file", out var channel) || channel.readyState != RTCDataChannelState.open)
        {
            return;
        }
        try
        {
            channel.send(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send file message");
        }
    }

    /// <summary>
    /// Sends a complete clipboard data-channel message (type byte included).
    /// Dropped when no peer is connected.
    /// </summary>
    private void SendClipboardMessage(byte[] message)
    {
        if (!_dataChannels.TryGetValue("clipboard", out var channel) || channel.readyState != RTCDataChannelState.open)
        {
            return;
        }
        try
        {
            channel.send(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send clipboard message");
        }
    }

    public async Task<bool> ConnectAsync(string nodeId, string controlPlaneUrl, CancellationToken cancellationToken = default)
    {
        _nodeId = nodeId;
        _controlPlaneUrl = controlPlaneUrl;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            Console.WriteLine($"[WebRtcClient] === ConnectAsync called for NodeId={nodeId}, ControlPlaneUrl={controlPlaneUrl} ===");
            _logger.LogInformation("=== ConnectAsync called for NodeId={NodeId}, ControlPlaneUrl={ControlPlaneUrl} ===", nodeId, controlPlaneUrl);

            // Get a node token (registers with the control plane on first use).
            var accessToken = await GetAccessTokenAsync(_cts.Token);
            if (accessToken == null)
            {
                _logger.LogError("Could not get a node token from the control plane: {Reason}", _auth?.LastResult?.Message ?? "no auth client");
                return false;
            }

            // Connect to control plane WebSocket for signaling (legacy endpoint)
            Console.WriteLine($"[WebRtcClient] Connecting to WebSocket...");
            _signalingSocket = new ClientWebSocket();

            // ClientWebSocket owns the Upgrade/Connection/Sec-WebSocket-* handshake headers.
            // Do not probe this endpoint with HttpClient: it upgrades a second, unconsumed
            // connection and leaves an orphan WebSocket registered for the same node.
            _signalingSocket.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
            _signalingSocket.Options.CollectHttpResponseDetails = true;
            _signalingSocket.Options.SetRequestHeader("User-Agent", "UzakEkran-Agent/1.0");
            _signalingSocket.Options.SetRequestHeader("Connection", "keep-alive");
            _signalingSocket.Options.SetRequestHeader("Upgrade", "websocket");
            _signalingSocket.Options.SetRequestHeader("Sec-WebSocket-Protocol", "json");

            var wsUrl = controlPlaneUrl.Replace("http", "ws") + $"/api/v1/ws?token={Uri.EscapeDataString(accessToken)}";
            Console.WriteLine("[WebRtcClient] Connecting to control plane WebSocket...");
            _logger.LogInformation("Connecting to control plane WebSocket endpoint");
            await _signalingSocket.ConnectAsync(new Uri(wsUrl), _cts.Token);

            Console.WriteLine("[WebRtcClient] Connected to control plane signaling");
            _logger.LogInformation("Connected to control plane signaling");

            // Send initial join message to announce presence
            await SendSignalingMessage(new SignalingMessage { Type = "join", Target = "panel" });
            await SendRemoteDesktopInfoAsync();
            await SendAgentInfoAsync();
            _ = SendNetworksAsync(newConnection: true);
            await SendRecordingInfoAsync();

            // Initialize WebRTC peer connection
            await InitializePeerConnectionAsync();

            // Read signaling messages and send keep-alives on this socket.
            StartSignalingLoops(_signalingSocket);

            // Start capturer
            _capturer.FrameCaptured += OnFrameCaptured;
            await _capturer.StartAsync();

            Connected?.Invoke(_peerId);

            // Start connection monitor for auto-reconnect
            _ = Task.Run(MonitorConnectionAsync, _cts.Token);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to {NodeId}", nodeId);
            return false;
        }
    }

    /// <summary>
    /// Returns a valid node access token, refreshing or re-registering when needed.
    /// </summary>
    private async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_auth == null)
        {
            _logger.LogError("No ControlPlaneAuthClient configured; cannot authenticate to the control plane");
            return null;
        }
        return await _auth.GetAccessTokenAsync(cancellationToken);
    }

    /// <summary>
    /// ICE servers and options for a panel session's RTCPeerConnection.
    /// </summary>
    public static RTCConfiguration BuildRtcConfiguration(NetworkConfig config, ILogger logger)
    {
        var iceServers = new List<RTCIceServer>();

        // Add STUN servers
        if (!string.IsNullOrWhiteSpace(config.StunServers))
        {
            foreach (var stunUrl in config.StunServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                iceServers.Add(new RTCIceServer { urls = stunUrl.Trim() });
            }
        }

        // Add TURN servers from JSON
        if (!string.IsNullOrWhiteSpace(config.TurnServersJson) && config.TurnServersJson != "[]")
        {
            try
            {
                var turnServers = System.Text.Json.JsonSerializer.Deserialize<List<TurnServerConfig>>(config.TurnServersJson);
                if (turnServers != null)
                {
                    foreach (var turn in turnServers)
                    {
                        if (!string.IsNullOrWhiteSpace(turn.Urls))
                        {
                            var iceServer = new RTCIceServer { urls = turn.Urls };
                            if (!string.IsNullOrWhiteSpace(turn.Username))
                                iceServer.username = turn.Username;
                            if (!string.IsNullOrWhiteSpace(turn.Credential))
                                iceServer.credential = turn.Credential;
                            iceServers.Add(iceServer);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to parse TURN servers JSON");
            }
        }

        return new RTCConfiguration
        {
            iceServers = iceServers,
            iceTransportPolicy = ParseIceTransportPolicy(config.IceTransportPolicy),
            iceCandidatePoolSize = 10,
            // SIPSorcery offers by default only the addresses of the interface with the
            // default route (the home Wi-Fi). A panel that reaches this PC only over another
            // network, such as Tailscale or a separate Wi-Fi with client isolation, then
            // never connects: the agent stays online but the video fails after ~15 s.
            X_ICEIncludeAllInterfaceAddresses = config.IceIncludeAllInterfaces
        };
    }

    private async Task InitializePeerConnectionAsync()
    {
        var config = BuildRtcConfiguration(_config, _logger);

        _remoteDescriptionSet = false;
        var candidateHold = new LocalCandidateHold<RTCIceCandidate>();
        _localCandidates = candidateHold;
        var peerConnection = new RTCPeerConnection(config);
        _peerConnection = peerConnection;

        var iceChecks = new IceCheckLog();
        var iceChannel = peerConnection.GetRtpChannel();
        iceChannel.OnStunMessageReceived += (message, remote, _) => iceChecks.Received(message.Header.MessageType, remote);
        iceChannel.OnStunMessageSent += (message, remote, _) => iceChecks.Sent(message.Header.MessageType, remote);

        _peerConnection.onconnectionstatechange += state =>
        {
            _logger.LogInformation("WebRTC connection state: {State}", state);
            if (state == RTCPeerConnectionState.closed && peerConnection.iceConnectionState == RTCIceConnectionState.checking)
            {
                _logger.LogWarning("The panel gave up before a path was found; {IceChecks}", iceChecks.Summary());
            }
            if (!ReferenceEquals(peerConnection, _peerConnection))
            {
                // A connection replaced by a new panel session: its late events must not
                // stop the new session's video or release its keys.
                return;
            }
            _videoSource?.SetPeerConnected(state == RTCPeerConnectionState.connected);
            _isConnected = state == RTCPeerConnectionState.connected;
            if (state != RTCPeerConnectionState.connected)
            {
                _audioSender?.Stop();
            }
            if (state == RTCPeerConnectionState.connected)
            {
                if (_audioSender != null && ReferenceEquals(_audioPeerConnection, peerConnection))
                {
                    _audioSender.Start((duration, sample) => peerConnection.SendAudio(duration, sample));
                }
                // A modifier left down by an earlier session (or before an agent restart)
                // would make every key of this session a shortcut.
                if (_inputInjector is InputInjector injector)
                {
                    var released = injector.ReleaseStuckModifiers();
                    if (released > 0)
                    {
                        _logger.LogInformation("Released {Count} modifier keys left down before this session", released);
                    }
                }
                Connected?.Invoke(_peerId);

                // A new viewer starts from the configured bitrate, not from what the last one's
                // network allowed; the loop (one for the client's whole life) lowers it again if the
                // new viewer's reports show loss.
                if (_bitrateController != null)
                {
                    _bitrateController.Reset();
                    _videoEncoder?.UpdateBitrate(_bitrateController.GetTargetBitrateKbps());
                    if (Interlocked.Exchange(ref _abrLoopStarted, 1) == 0)
                    {
                        _ = Task.Run(AdaptiveBitrateLoopAsync);
                    }
                }
            }
            else if (state == RTCPeerConnectionState.disconnected || state == RTCPeerConnectionState.failed)
            {
                ReleaseHeldInput($"connection {state}");
                Disconnected?.Invoke(_peerId);
            }
            else if (state == RTCPeerConnectionState.closed)
            {
                ReleaseHeldInput("connection closed");
            }
        };

        _peerConnection.ondatachannel += channel =>
        {
            _logger.LogInformation("Data channel opened: {Label}", channel.label);
            SetupDataChannel(channel);
        };

        // Create data channels for input, file transfer, clipboard
        var inputChannel = await _peerConnection.createDataChannel("input", new RTCDataChannelInit { ordered = true });
        SetupDataChannel(inputChannel);

        var fileChannel = await _peerConnection.createDataChannel("file", new RTCDataChannelInit { ordered = true });
        SetupDataChannel(fileChannel);

        var clipboardChannel = await _peerConnection.createDataChannel("clipboard", new RTCDataChannelInit { ordered = true });
        SetupDataChannel(clipboardChannel);

        // Create data channel for Synergy (KVM switching)
        var synergyChannel = await _peerConnection.createDataChannel("synergy", new RTCDataChannelInit { ordered = true });
        SetupDataChannel(synergyChannel);

        // Create data channel for Mesh VPN control messages
        var meshVpnChannel = await _peerConnection.createDataChannel("meshvpn", new RTCDataChannelInit { ordered = true });
        SetupDataChannel(meshVpnChannel);

        // Video: screen capture -> H.264 (GPU) or VP8 (libvpx) -> RTP. The track offers only codecs the
        // encoder produces, narrowed to one per offer (NarrowVideoCodecToOffer), so SIPSorcery always
        // packetizes the encoder output as what it really is.
        _videoSource?.Dispose();
        var videoSource = new CapturerVideoSource(_capturer, _logger, _videoEncoder);
        _videoSource = videoSource;
        // Desktop Duplication gives a frame only when the screen changes. A new session's
        // source would otherwise wait, black, for the next change: start it from the last one.
        if (Volatile.Read(ref _lastCapturedFrame) is { } lastFrame)
        {
            videoSource.Seed(lastFrame);
        }
        videoSource.SetFrameRate(_config.TargetFrameRate, _config.TargetBitrateKbps);
        var videoTrack = new MediaStreamTrack(videoSource.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly);
        _videoTrack = videoTrack;

        await videoSource.InitialiseVideoSourceDevice();
        await videoSource.StartVideo();

        long sentVideoFrames = 0;
        int loggedVideoSendError = 0;

        _peerConnection.addTrack(videoTrack);

        _peerConnection.OnVideoFormatsNegotiated += formats =>
        {
            if (formats.Count > 0)
            {
                videoSource.SetVideoSourceFormat(formats[0]);
            }
        };

        // The browser asks for a keyframe (PLI/FIR) when it joins late or loses packets, and its
        // receiver reports tell how much of the video it lost: the adaptive bitrate controller's input.
        var videoSsrc = videoTrack.Ssrc;
        _peerConnection.OnReceiveReport += (_, media, report) =>
        {
            if (IsKeyframeRequest(report))
            {
                videoSource.ForceKeyFrame();
            }

            if (_bitrateController != null && media == SDPMediaTypesEnum.video)
            {
                var feedback = RtcpFeedbackReader.FromReport(report, videoSsrc);
                if (feedback != null)
                {
                    _bitrateController.OnRtcpFeedback(feedback);
                }
            }
        };

        videoSource.OnVideoSourceEncodedSample += (elapsedRtpUnits, sample) =>
        {
            var peerConnection = _peerConnection;
            if (peerConnection == null) return;

            try
            {
                SendVideoFrame(peerConnection, elapsedRtpUnits, sample);
                _rtpTimestamp += elapsedRtpUnits;

                var sent = Interlocked.Increment(ref sentVideoFrames);
                if (sent == 1)
                {
                    _logger.LogInformation("First encoded video frame sent to peer ({Bytes} bytes)", sample.Length);
                }

                _sessionRecorder?.AddFrame(VideoCodecNegotiation.CodecName(videoSource.ActiveCodec), sample, elapsedRtpUnits);
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref loggedVideoSendError, 1) == 0)
                {
                    _logger.LogWarning(ex, "Could not send encoded video frame to peer");
                }
            }
        };

        // Set up ICE candidate handler
        _peerConnection.onicecandidate += candidate =>
        {
            if (candidate != null && candidate.candidate != null)
            {
                // Information, not Debug: which addresses were offered is the first question
                // when a panel sees the PC online but gets no video.
                _logger.LogInformation("ICE local candidate: {Candidate}", candidate.candidate);
                if (candidateHold.TryHold(candidate)) return;
                _ = SendLocalCandidate(candidate);
            }
        };

        _peerConnection.oniceconnectionstatechange += state =>
        {
            var pair = state == RTCIceConnectionState.connected
                ? peerConnection.GetRtpChannel()?.NominatedEntry
                : null;
            if (pair != null)
            {
                // The local side is the socket bound to the any address; the panel's address
                // shows the route (100.64.0.0/10 = Tailscale).
                _logger.LogInformation("ICE connected: panel at {Remote} ({RemoteType}), local port {LocalPort}",
                    pair.RemoteCandidate?.DestinationEndPoint, pair.RemoteCandidate?.type, pair.LocalCandidate?.port);
            }
            else
            {
                _logger.LogInformation("ICE connection state: {State}", state);
                if (state == RTCIceConnectionState.failed)
                {
                    _logger.LogWarning("ICE failed; {IceChecks}", iceChecks.Summary());
                }
            }
        };
        _peerConnection.onicecandidateerror += (candidate, error) =>
            _logger.LogWarning("ICE candidate error {Candidate}: {Error}", candidate?.candidate, error);
    }

    private void SetupDataChannel(RTCDataChannel channel)
    {
        _dataChannels[channel.label] = channel;

        channel.onopen += () =>
        {
            _logger.LogInformation("Data channel opened: {Label}", channel.label);
            // Repeat "Send to" offers made while no panel was connected.
            if (channel.label == "file") _fileTransfer?.PeerConnected();
            if (channel.label == FastMoveLabel) GreetOnMoveChannel(channel);
            if (channel.label == InputLabel) _ = ReportScreenStateAsync(channel);
        };
        if (channel.label == "file" && channel.readyState == RTCDataChannelState.open)
        {
            _fileTransfer?.PeerConnected();
        }
        if (channel.label == FastMoveLabel && channel.readyState == RTCDataChannelState.open)
        {
            GreetOnMoveChannel(channel);
        }
        if (channel.label == InputLabel && channel.readyState == RTCDataChannelState.open)
        {
            _ = ReportScreenStateAsync(channel);
        }

        // Handle messages (both text and binary via the same delegate)
        channel.onmessage += (RTCDataChannel dc, DataChannelPayloadProtocols protocol, byte[] data) =>
        {
            if (data == null || data.Length == 0) return;

            _logger.LogTrace("onmessage: label={Label}, protocol={Protocol}, data.Length={Length}", channel.label, protocol, data.Length);

            // ISynergyTransport aboneleri için
            DataReceived?.Invoke(_peerId, data);

            // Check if it's text (string) or binary payload
            if (protocol == DataChannelPayloadProtocols.WebRTC_String || protocol == DataChannelPayloadProtocols.WebRTC_String_Partial)
            {
                var text = System.Text.Encoding.UTF8.GetString(data);
                if (!string.IsNullOrEmpty(text))
                {
                    HandleTextMessage(channel.label, text);
                }
            }
            else if (protocol == DataChannelPayloadProtocols.WebRTC_Binary || protocol == DataChannelPayloadProtocols.WebRTC_Binary_Partial)
            {
                HandleBinaryMessage(channel.label, data);
            }
        };

        channel.onclose += () =>
        {
            _logger.LogInformation("Data channel closed: {Label}", channel.label);
            _dataChannels.TryRemove(channel.label, out _);
        };

        channel.onerror += (error) =>
        {
            _logger.LogError("Data channel error ({Label}): {Error}", channel.label, error);
        };
    }

    private void HandleTextMessage(string label, string text)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<SignalingMessage>(text);
            if (msg != null)
            {
                HandleSignalingMessage(msg);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse signaling message");
        }
    }

    /// <summary>
    /// Mouse moves from the panel, unordered and never resent: on a lossy link a lost move on
    /// the ordered "input" channel held every later one back. The panel uses it once the
    /// agent greets on it, so a panel talking to an older agent keeps using "input".
    /// </summary>
    private const string FastMoveLabel = "input-move";
    private readonly MoveSequence _moveSequence = new();

    private const string InputLabel = "input";

    /// <summary>False while the capturer sends a stand-in for a screen Windows does not show it.</summary>
    private volatile bool _screenAvailable = true;

    private readonly Func<bool> _inRemoteDesktop;
    private readonly SemaphoreSlim _screenStateChanged = new(0, 1);
    private RTCDataChannel? _screenStateChannel;
    private const int ScreenStateIntervalMs = 500;

    /// <summary>The id of the screen in the picture; null until the first frame.</summary>
    private volatile string? _shownDisplay;

    /// <summary>
    /// Tells the panel whether the picture is the screen, so that it can say "locked" in words
    /// instead of showing the stand-in, and whether Remote Desktop shows this Windows session:
    /// then this picture is also the private mode's, which takes it from here because it is
    /// smoother (docs/adr/007). Also which screens the computer has, for the panel to choose from.
    /// Told once and at every change. A panel that does not know a message, or its last byte,
    /// ignores it.
    /// </summary>
    private async Task ReportScreenStateAsync(RTCDataChannel channel)
    {
        if (Interlocked.Exchange(ref _screenStateChannel, channel) == channel)
        {
            return; // reported to already
        }
        try
        {
            byte[]? told = null;
            RecordingState? toldRecording = null;
            byte[]? toldDisplays = null;
            while (channel.readyState == RTCDataChannelState.open && _screenStateChannel == channel)
            {
                var remote = _inRemoteDesktop();
                _capturer.PointerDrawnByViewer = remote; // the private mode's window does
                var state = new[]
                {
                    (byte)DataChannelMessageType.ScreenState,
                    _screenAvailable ? (byte)1 : (byte)0,
                    remote ? (byte)1 : (byte)0,
                };
                if (told == null || !state.AsSpan().SequenceEqual(told))
                {
                    channel.send(state);
                    told = state;
                    _logger.LogInformation("Told the panel: screen available {Available}, shown in Remote Desktop {Remote}", state[1] == 1, remote);
                }
                if (_sessionRecorder?.State is { } recording && recording with { ElapsedMs = 0 } != toldRecording)
                {
                    channel.send(RecordingMessages.State(recording));
                    toldRecording = recording with { ElapsedMs = 0 };
                }
                var displays = _capturer.AvailableDisplays;
                var list = DisplayMessages.List(displays, _shownDisplay);
                if (displays.Count > 0 && (toldDisplays == null || !list.AsSpan().SequenceEqual(toldDisplays)))
                {
                    channel.send(list);
                    toldDisplays = list;
                    _logger.LogInformation("Told the panel: {Count} screens, {Display} in the picture", displays.Count, _shownDisplay);
                }
                await _screenStateChanged.WaitAsync(ScreenStateIntervalMs, _cts.Token);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopped reporting the screen state");
        }
    }

    /// <summary>Makes <see cref="ReportScreenStateAsync"/> look now.</summary>
    private void WakeStateReport()
    {
        try
        {
            if (_screenStateChanged.CurrentCount == 0) _screenStateChanged.Release();
        }
        catch (SemaphoreFullException)
        {
            // Another thread did it in between.
        }
    }

    private void GreetOnMoveChannel(RTCDataChannel channel)
    {
        _moveSequence.Reset();
        try
        {
            channel.send(new byte[] { 0 });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not greet on {Label}", channel.label);
        }
    }

    private void HandleBinaryMessage(string label, byte[] data)
    {
        try
        {
            if (data.Length < 1) return;

            // First byte is message type
            var msgType = (DataChannelMessageType)data[0];
            var payload = data.Length > 1 ? data[1..] : Array.Empty<byte>();

            // Input arrives with every mouse move; logging each one at Debug fills the log.
            _logger.Log(label is "input" or FastMoveLabel ? LogLevel.Trace : LogLevel.Debug,
                "HandleBinaryMessage: label={Label}, msgType={MsgType}, payload.Length={Length}", label, msgType, payload.Length);

            switch (label)
            {
                case "input":
                    // A move with a sequence number (13 bytes) is sent ahead of a click.
                    if (msgType == DataChannelMessageType.MouseMove && payload.Length >= 12 &&
                        !_moveSequence.Accept(BitConverter.ToUInt32(payload, 8)))
                    {
                        break;
                    }
                    HandleInputMessage(msgType, payload);
                    break;
                case FastMoveLabel:
                    // Unordered and never resent: drop a move older than one already applied.
                    if (msgType == DataChannelMessageType.MouseMove && payload.Length >= 12 &&
                        _moveSequence.Accept(BitConverter.ToUInt32(payload, 8)))
                    {
                        HandleInputMessage(msgType, payload);
                    }
                    break;
                case "file":
                    // Protocol v1 (0x40-0x4B) goes to FileTransferService; 0x10-0x14 is the
                    // older single-file upload used by the test pages.
                    if (_fileTransfer != null && _fileTransfer.HandleMessage(data)) break;
                    HandleFileMessage(msgType, payload);
                    break;
                case "clipboard":
                    HandleClipboardMessage(msgType, payload);
                    break;
                case "synergy":
                    HandleSynergyMessage(data);
                    break;
                case "meshvpn":
                    HandleMeshVpnMessage(data);
                    break;
                default:
                    _logger.LogWarning("Unknown channel label: {Label}, msgType={MsgType}", label, msgType);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle binary message on channel {Label}", label);
        }
    }

    /// <summary>
    /// Releases the keys and buttons the panel left pressed when its session ends.
    /// </summary>
    private void ReleaseHeldInput(string reason)
    {
        var (keys, buttons) = _heldInput.TakeAll();
        if (_inputInjector == null || (keys.Count == 0 && buttons.Count == 0)) return;

        _logger.LogInformation("Releasing {Keys} keys and {Buttons} mouse buttons left pressed ({Reason})",
            keys.Count, buttons.Count, reason);
        foreach (var key in keys)
        {
            _inputInjector.InjectKeyUp(key.VirtualKey, key.ScanCode, key.Extended);
        }
        foreach (var button in buttons)
        {
            _inputInjector.InjectMouseUp((CoreMouseButton)button);
        }
    }

    private void HandleInputMessage(DataChannelMessageType msgType, byte[] payload)
    {
        if (_inputInjector == null) return;

        switch (msgType)
        {
            case DataChannelMessageType.MouseMove:
                if (payload.Length >= 8)
                {
                    // Pixels of the video the panel shows; the injector wants desktop pixels.
                    int x = BitConverter.ToInt32(payload, 0);
                    int y = BitConverter.ToInt32(payload, 4);
                    var geometry = _inputGeometry;
                    if (geometry != null)
                    {
                        (x, y) = RemoteInput.VideoToFrame(x, y, geometry.VideoWidth, geometry.VideoHeight, geometry.Width, geometry.Height);
                        (x, y) = RemoteInput.FrameToDesktop(x, y, geometry.Left, geometry.Top, geometry.Width, geometry.Height);
                    }
                    _inputInjector.InjectMouseMove(x, y);
                    _videoSource?.NoteInput();
                }
                break;
            case DataChannelMessageType.MouseDown:
                if (payload.Length >= 1)
                {
                    var button = (CoreMouseButton)payload[0];
                    _heldInput.ButtonDown(payload[0]);
                    _inputInjector.InjectMouseDown(button);
                }
                break;
            case DataChannelMessageType.MouseUp:
                if (payload.Length >= 1)
                {
                    var button = (CoreMouseButton)payload[0];
                    _heldInput.ButtonUp(payload[0]);
                    _inputInjector.InjectMouseUp(button);
                }
                break;
            case DataChannelMessageType.MouseWheel:
                if (payload.Length >= 8)
                {
                    // Panel: browser deltaX, deltaY in pixels. Vertical scrolling only.
                    int delta = RemoteInput.BrowserWheelToWindows(BitConverter.ToInt32(payload, 4));
                    if (delta != 0)
                    {
                        _inputInjector.InjectMouseWheel(delta);
                    }
                }
                else if (payload.Length >= 4)
                {
                    // Older senders: a Windows wheel delta.
                    _inputInjector.InjectMouseWheel(BitConverter.ToInt32(payload, 0));
                }
                break;
            case DataChannelMessageType.KeyDown:
                if (payload.Length >= 2)
                {
                    ushort vk = BitConverter.ToUInt16(payload, 0);
                    ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                    bool extended = payload.Length >= 5 && payload[4] != 0;
                    _heldInput.KeyDown(new HeldInput.HeldKey(vk, scanCode, extended));
                    _inputInjector.InjectKeyDown(vk, scanCode, extended);
                }
                break;
            case DataChannelMessageType.KeyUp:
                if (payload.Length >= 2)
                {
                    ushort vk = BitConverter.ToUInt16(payload, 0);
                    ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                    bool extended = payload.Length >= 5 && payload[4] != 0;
                    _heldInput.KeyUp(new HeldInput.HeldKey(vk, scanCode, extended));
                    _inputInjector.InjectKeyUp(vk, scanCode, extended);
                }
                break;
            case DataChannelMessageType.TextInput:
                var text = System.Text.Encoding.UTF8.GetString(payload);
                _inputInjector.InjectText(text);
                break;
            case DataChannelMessageType.SelectDisplay:
                if (DisplayMessages.Selected(payload, _capturer.AvailableDisplays) is { } display)
                {
                    _logger.LogInformation("The panel chose screen {Display}", display.Id);
                    _capturer.SelectDisplay(display.Id);
                }
                else
                {
                    _logger.LogWarning("The panel chose a screen this computer does not have");
                }
                break;
            case DataChannelMessageType.RecordingControl:
                if (payload.Length < 1 || _sessionRecorder == null) break;
                if (payload[0] == 1)
                {
                    _sessionRecorder.Start();
                    _videoSource?.ForceKeyFrame(); // a recording begins with one
                }
                else if (payload[0] == 0)
                {
                    _sessionRecorder.Stop();
                }
                break;
        }
    }

    private void HandleFileMessage(DataChannelMessageType msgType, byte[] payload)
    {
        // File transfer protocol:
        // Type 0x10: FileStart (filename, filesize)
        // Type 0x11: FileChunk (offset, data)
        // Type 0x12: FileEnd (checksum)
        // Type 0x13: FileRequest (request file)
        // Type 0x14: FileAck (acknowledge)

        _logger.LogDebug("File message received: {Type}, {Length} bytes", msgType, payload.Length);

        try
        {
            switch (msgType)
            {
                case DataChannelMessageType.FileStart:
                    HandleFileStart(payload);
                    break;
                case DataChannelMessageType.FileChunk:
                    HandleFileChunk(payload);
                    break;
                case DataChannelMessageType.FileEnd:
                    HandleFileEnd(payload);
                    break;
                case DataChannelMessageType.FileRequest:
                    HandleFileRequest(payload);
                    break;
                case DataChannelMessageType.FileAck:
                    // Handle ack if needed
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling file message: {Type}", msgType);
        }
    }

    private void HandleFileStart(byte[] payload)
{

    _logger.LogInformation("HandleFileStart called, payload length: {Length}", payload.Length);


    _logger.LogInformation("HandleFileStart called, payload length: {Length}", payload.Length);

    if (payload.Length < 10)
    {
        _logger.LogWarning("HandleFileStart: payload too short ({Length} bytes)", payload.Length);
        return; // min: nameLen(2) + name(1+) + size(8)
    }

    var nameLen = BitConverter.ToUInt16(payload, 0);
    _logger.LogInformation("HandleFileStart: nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);

    if (payload.Length < 2 + nameLen + 8)
    {
        _logger.LogWarning("HandleFileStart: payload too short for nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);
        return;
    }

    var fileName = System.Text.Encoding.UTF8.GetString(payload, 2, nameLen);
    var fileSize = BitConverter.ToInt64(payload, 2 + nameLen);

    _logger.LogInformation("File transfer started: {FileName} ({FileSize} bytes)", fileName, fileSize);

    // Create temp file path - sanitize filename
    var safeFileName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
    var tempPath = Path.Combine(Path.GetTempPath(), "uzek_transfer_" + Guid.NewGuid().ToString("N") + "_" + safeFileName);

    _logger.LogInformation("Creating temp file at: {TempPath}", tempPath);

    FileStream fileStream = null;
    try
    {
        fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write);
        _logger.LogInformation("FileStream created successfully");
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to create FileStream at {TempPath}", tempPath);
        return;
    }

    var state = new FileTransferState
    {
        FileName = fileName,
        FileSize = fileSize,
        TempPath = tempPath,
        ReceivedBytes = 0,
        FileStream = fileStream
    };

    _fileTransfers.TryAdd(state.TempPath, state);

    _logger.LogInformation("File transfer state created and stored, key={Key}", state.TempPath);

    // Send ACK
    SendFileAck();

}

    private void HandleFileChunk(byte[] payload)
{

    if (payload.Length < 8)
    {
        return; // offset(8)
    }

    var offset = BitConverter.ToInt64(payload, 0);
    var data = payload.Skip(8).ToArray();

    // Find the transfer state by finding the one with matching offset
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == offset && s.FileStream != null);
    if (state == null)
    {
        _logger.LogWarning("HandleFileChunk: No state found for offset {Offset}", offset);
        return;
    }

    state.FileStream.Write(data, 0, data.Length);
    state.FileStream.Flush(); // Ensure data is written to disk
    state.ReceivedBytes += data.Length;

    _logger.LogDebug("File chunk received: {Received}/{Total} bytes", state.ReceivedBytes, state.FileSize);


    // Send ACK
    SendFileAck();
}

private void HandleFileEnd(byte[] payload)
{

    // Find the transfer that's complete (ReceivedBytes == FileSize)
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == s.FileSize && s.FileStream != null);
    if (state == null)
    {
        _logger.LogWarning("HandleFileEnd: No completed transfer found");
        return;
    }

    state.FileStream?.Flush();
    state.FileStream?.Dispose();
    state.FileStream = null;

    _logger.LogInformation("File transfer completed: {FileName} saved to {Path}", state.FileName, state.TempPath);

    // Older single-file uploads carry no usable checksum; move them next to verified
    // uploads so the user finds them in one place.
    var finalPath = state.TempPath;
    if (_fileTransfer != null)
    {
        try
        {
            Directory.CreateDirectory(_fileTransfer.IncomingDirectory);
            finalPath = PathPolicy.UniquePath(_fileTransfer.IncomingDirectory, PathPolicy.SafeFileName(state.FileName));
            File.Move(state.TempPath, finalPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not move {TempPath} to the incoming folder", state.TempPath);
            finalPath = state.TempPath;
        }
    }
    _logger.LogInformation("Legacy upload saved to {Path}", finalPath);

    _fileTransfers.TryRemove(state.TempPath, out _);

    // Send ACK
    SendFileAck();
}

    private void HandleFileRequest(byte[] payload)
    {
        var path = System.Text.Encoding.UTF8.GetString(payload);
        _logger.LogInformation("File request received: {Path}", path);

        // TODO: Implement file request - read file and send back
        // For now, just log
    }

    private void SendFileAck()
    {
        var ack = new byte[] { (byte)DataChannelMessageType.FileAck };
        if (_dataChannels.TryGetValue("file", out var channel))
        {
            try
            {
                channel.send(ack);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send file ACK");
            }
        }
    }

    private void HandleClipboardMessage(DataChannelMessageType msgType, byte[] payload)
    {
        // Clipboard sync (see ClipboardSyncProtocol):
        //   0x24 ClipboardSync  - origin, sequence, secret flag, text/HTML/RTF/PNG
        //   0x25 ClipboardChunk - slice of a large ClipboardSync payload
        //   0x20 ClipboardText  - legacy plain text from older panels
        //   0x23 ClipboardRequest - peer asks for the current clipboard
        _logger.LogDebug("Clipboard message received: {Type}, {Length} bytes", msgType, payload.Length);

        if (_clipboardSync == null)
        {
            _logger.LogDebug("Clipboard sync not available, ignoring clipboard message");
            return;
        }

        try
        {
            if (!_clipboardSync.HandleMessage((byte)msgType, payload))
            {
                _logger.LogDebug("Unsupported clipboard message type {Type}", msgType);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle clipboard message: {Type}", msgType);
        }
    }

    private void HandleSynergyMessage(byte[] data)
    {
        if (_synergyManager == null)
        {
            _logger.LogDebug("Synergy manager not available, ignoring synergy message");
            return;
        }

        try
        {
            // Parse the synergy protocol message
            // Format: version(1) + type(1) + payloadLength(4) + messageId(36) + payload
            if (data.Length < 42)
            {
                _logger.LogWarning("Synergy message too short: {Length} bytes", data.Length);
                return;
            }

            var version = data[0];
            if (version != 2) // PROTOCOL_VERSION
            {
                _logger.LogWarning("Unsupported Synergy protocol version: {Version}", version);
                return;
            }

            var type = (SynergyMessageType)data[1];

            // Read payload length (big-endian)
            var payloadLength = (data[2] << 24) | (data[3] << 16) | (data[4] << 8) | data[5];

            if (data.Length < 42 + payloadLength)
            {
                _logger.LogWarning("Synergy message payload truncated: expected {Expected}, got {Actual}",
                    42 + payloadLength, data.Length);
                return;
            }

            // Read message ID (36 bytes)
            var msgIdBytes = new byte[36];
            Array.Copy(data, 6, msgIdBytes, 0, 36);
            var messageId = System.Text.Encoding.UTF8.GetString(msgIdBytes, 0, 36).TrimEnd('\0');

            // Read payload
            var payloadBytes = new byte[payloadLength];
            Array.Copy(data, 42, payloadBytes, 0, payloadLength);

            _logger.LogDebug("Received Synergy message: Type={Type}, MessageId={MessageId}, PayloadLength={Length}",
                type, messageId, payloadLength);

            // Route to SynergyManager
            _ = _synergyManager.HandleMessageAsync(type, payloadBytes, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle Synergy message");
        }
    }

    private void HandleMeshVpnMessage(byte[] data)
    {
        try
        {
            var json = System.Text.Encoding.UTF8.GetString(data);
            var msg = System.Text.Json.JsonSerializer.Deserialize<MeshVpnControlMessage>(json);
            if (msg != null)
            {
                _logger.LogDebug("Received MeshVpn control message: {Type} from {FromNodeId}", msg.Type, msg.FromNodeId);
                // Forward to MeshVpnManager via event or callback
                // This would be handled by the MeshVpnManager which subscribes to this
                MeshVpnMessageReceived?.Invoke(msg);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle MeshVpn message");
        }
    }

    /// <summary>
    /// Event for Mesh VPN control messages received via WebRTC data channel
    /// </summary>
    public event Action<MeshVpnControlMessage>? MeshVpnMessageReceived;

    /// <summary>
    /// Send input event to remote peer via data channel
    /// </summary>
    public void SendInputEvent(string channelLabel, DataChannelMessageType msgType, byte[] payload)
    {
        if (!_dataChannels.TryGetValue(channelLabel, out var channel))
        {
            _logger.LogWarning("Data channel {Label} not found", channelLabel);
            return;
        }

        var message = new byte[1 + payload.Length];
        message[0] = (byte)msgType;
        payload.CopyTo(message, 1);

        try
        {
            channel.send(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send input event on channel {Label}", channelLabel);
        }
    }

    /// <summary>
    /// Send file data to remote peer
    /// </summary>
    public void SendFileData(string channelLabel, DataChannelMessageType msgType, byte[] payload)
    {
        if (!_dataChannels.TryGetValue(channelLabel, out var channel))
        {
            _logger.LogWarning("Data channel {Label} not found", channelLabel);
            return;
        }

        var message = new byte[1 + payload.Length];
        message[0] = (byte)msgType;
        payload.CopyTo(message, 1);

        try
        {
            channel.send(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send file data on channel {Label}", channelLabel);
        }
    }

    /// <summary>
    /// Send clipboard data to remote peer
    /// </summary>
    public void SendClipboardData(string channelLabel, DataChannelMessageType msgType, byte[] payload)
    {
        if (!_dataChannels.TryGetValue(channelLabel, out var channel))
        {
            _logger.LogWarning("Data channel {Label} not found", channelLabel);
            return;
        }

        var message = new byte[1 + payload.Length];
        message[0] = (byte)msgType;
        payload.CopyTo(message, 1);

        try
        {
            channel.send(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send clipboard data on channel {Label}", channelLabel);
        }
    }

    // fromServer: it came over the signaling socket, not from a peer's data channel.
    private void HandleSignalingMessage(SignalingMessage msg, bool fromServer = false)
    {
        switch (msg.Type)
        {
            case "offer":
                _ = HandleOffer(msg);
                break;
            case "answer":
                _ = HandleAnswer(msg);
                break;
            case "ice-candidate":
                _ = HandleIceCandidate(msg);
                break;
            case "desktop-release":
                _ = HandleDesktopRelease();
                break;
            case "update":
                // Only the server asks: it adds peerId to what it relays from other peers.
                if (fromServer && string.IsNullOrEmpty(msg.PeerId))
                {
                    _ = HandleUpdate(msg.Version);
                }
                break;
            case "recording-request":
                if (fromServer && string.IsNullOrEmpty(msg.PeerId) && msg.Payload is { } recordingRequest)
                {
                    _ = _recordings?.HandleAsync(recordingRequest, _controlPlaneUrl);
                }
                break;
            case "wake":
                if (fromServer && string.IsNullOrEmpty(msg.PeerId) && msg.Payload is { } wake)
                {
                    _ = HandleWake(wake);
                }
                break;
            case "allowed-users":
                if (fromServer && string.IsNullOrEmpty(msg.PeerId) && msg.Payload is { } allowed)
                {
                    EndSessionIfLost(allowed);
                }
                break;
            case "peer-connected":
                _peerId = msg.PeerId;
                Connected?.Invoke(_peerId);
                break;
            case "peer-disconnected":
                Disconnected?.Invoke(msg.PeerId);
                break;
            case "pong":
                // Keepalive response - connection is alive
                _logger.LogDebug("Received pong from {PeerId}", msg.PeerId);
                break;
            case "ping":
                // Server sent ping, respond with pong
                _logger.LogDebug("Received ping from {PeerId}, sending pong", msg.PeerId);
                _ = SendSignalingMessage(new SignalingMessage
                {
                    Type = "pong",
                    PeerId = _nodeId,
                    Target = msg.PeerId
                });
                break;
        }
    }

    /// <summary>Ends the session of an account that may no longer use this computer.</summary>
    private void EndSessionIfLost(JsonElement allowed)
    {
        var peerId = _peerId;
        if (!SessionAccess.IsLost(peerId, allowed)) return;
        _logger.LogInformation("{PeerId} may no longer use this computer: ending the session", peerId);
        // An offer that is being answered right now is then answered to nobody.
        _peerId = string.Empty;
        _peerConnection?.close();
        Disconnected?.Invoke(peerId);
    }

    private async Task HandleOffer(SignalingMessage msg)
    {
        try
        {
            if (_peerConnection == null) return;

            _peerId = msg.PeerId ?? string.Empty;
            if (string.IsNullOrWhiteSpace(_peerId) || msg.Payload == null)
            {
                _logger.LogWarning("Ignoring offer without peer ID or SDP payload");
                return;
            }

            var offer = JsonSerializer.Deserialize<RTCSessionDescriptionInit>(msg.Payload.Value.GetRawText(), SessionDescriptionJsonOptions);
            if (offer == null)
            {
                _logger.LogWarning("Could not deserialize offer from {PeerId}", _peerId);
                return;
            }

            // Every panel session (also a reloaded page) starts with a new offer and gets a
            // connection of its own. SIPSorcery cannot renegotiate ICE/DTLS on a connection
            // that already had a session, so a second offer used to get an answer that never
            // connected. Nor is the connection made at the agent's start used: on 22 and 23 Dec
            // 2026 the first session on it found no path in five of six cases (it was 46 s to
            // 67 min old; the one that worked was 15 s old), and the next session, on a new
            // connection, always did. Why is not known; IceCheckLog is there to tell. Done
            // before the first await, so the ICE candidates that follow the offer are queued for
            // the new connection.
            _logger.LogInformation("New session from {PeerId}: starting a new peer connection", _peerId);
            _remoteDescriptionSet = false;
            ReleaseHeldInput("new panel session");
            _audioSender?.Stop();
            var previous = _peerConnection;
            previous.close();
            previous.Dispose();
            await InitializePeerConnectionAsync();

            AddAudioTrackIfOffered(_peerConnection, offer.sdp);
            NarrowVideoCodecToOffer(offer.sdp);
            var playoutDelayId = UseZeroPlayoutDelay(offer.sdp);

            _logger.LogInformation("Applying WebRTC offer from {PeerId}", _peerId);
            var applied = _peerConnection.setRemoteDescription(offer);
            if (applied != SetDescriptionResultEnum.OK)
            {
                _logger.LogWarning("The offer was not accepted: {Result}", applied);
            }
            _remoteDescriptionSet = true;
            ApplyPendingIceCandidates();

            var answer = _peerConnection.createAnswer(new RTCAnswerOptions());
            _peerConnection.setLocalDescription(answer);
            // The browser only asks for keyframes (PLI/FIR) if our SDP says we take them.
            var answerSdp = SdpCandidates.MoveToFirstSection(SdpFeedback.AddKeyframeRequests(answer.sdp));
            if (playoutDelayId is int pdId)
            {
                answerSdp = PlayoutDelay.AddToAnswer(answerSdp, pdId);
            }
            var sentAnswer = new RTCSessionDescriptionInit { type = answer.type, sdp = answerSdp };
            await SendSignalingMessage(new SignalingMessage
            {
                Type = "answer",
                PeerId = _nodeId,
                Payload = JsonSerializer.SerializeToElement(sentAnswer, SessionDescriptionJsonOptions),
                Target = _peerId
            });

            _logger.LogInformation("WebRTC answer sent to {PeerId}", _peerId);
            await SendHeldCandidatesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle WebRTC offer from {PeerId}", msg.PeerId);
        }
    }

    /// <summary>
    /// Leaves the video track with the one codec this session uses (H.264 when the agent has a
    /// working encoder and the browser takes it, VP8 otherwise). SIPSorcery answers in the
    /// offerer's codec order, which puts VP8 first in Chrome, so both codecs on the track would
    /// always end in VP8.
    /// </summary>
    private void NarrowVideoCodecToOffer(string? sdp)
    {
        var track = _videoTrack;
        var source = _videoSource;
        if (track == null || source == null)
        {
            return;
        }

        var format = source.SelectFormatForOffer(sdp);
        var offered = string.Join(", ", VideoCodecNegotiation.OfferedVideoCodecs(sdp));
        track.Capabilities.Clear();
        track.Capabilities.Add(new SDPAudioVideoMediaFormat(format));
        _logger.LogInformation("Video codec for this session: {Codec} (the panel offered: {Offered})", format.Codec, offered);
    }

    /// <summary>
    /// Puts the zero playout-delay extension on the video track when the browser offered it
    /// (see <see cref="PlayoutDelay"/>); returns its id for the answer, or null.
    /// </summary>
    private int? UseZeroPlayoutDelay(string? offerSdp)
    {
        var track = _videoTrack;
        if (track == null)
        {
            return null;
        }
        foreach (var key in track.HeaderExtensions.Where(e => e.Value.Uri == PlayoutDelay.Uri).Select(e => e.Key).ToList())
        {
            track.HeaderExtensions.Remove(key);
        }
        if (!_config.ZeroPlayoutDelay)
        {
            return null;
        }
        var id = PlayoutDelay.FindId(offerSdp);
        if (id is not int value || track.HeaderExtensions.ContainsKey(value))
        {
            _logger.LogInformation("Zero playout delay: not offered by the panel's browser");
            return null;
        }
        track.HeaderExtensions[value] = new PlayoutDelay.Extension(value);
        _logger.LogInformation("Zero playout delay: on (RTP header extension id {Id})", value);
        return value;
    }

    /// <summary>
    /// Sends an encoded frame, stamped <paramref name="elapsedRtpUnits"/> (90 kHz) after the
    /// previous one.
    /// <para>
    /// SIPSorcery stamps a frame with the track's RTP clock and only then advances that clock, by
    /// the duration passed with the frame. The time since the previous frame has to be added first,
    /// so that timestamps match the capture times even when the screen is still for a while. The
    /// clock has no public setter; sending an empty VP8 frame advances it and sends no packet,
    /// whatever the codec of the session. SendVideo with an empty sample does the same in a VP8
    /// session only: in an H.264 session it does nothing, so every frame had the same timestamp
    /// and the browser decoded all of them but showed only a few a second.
    /// </para>
    /// </summary>
    public static void SendVideoFrame(RTPSession session, uint elapsedRtpUnits, byte[] sample)
    {
        if (elapsedRtpUnits > 0)
        {
            session.VideoStream?.SendVp8Frame(elapsedRtpUnits, 0, Array.Empty<byte>());
        }
        session.SendVideo(0, sample);
    }

    /// <summary>
    /// Adds the send-only Opus track when the panel's offer asks for audio. Done per offer,
    /// not with the video track: an older panel offers no audio, and an answer with an audio
    /// m-line its offer lacks would be rejected by the browser, picture and all.
    /// </summary>
    private void AddAudioTrackIfOffered(RTCPeerConnection peerConnection, string? sdp)
    {
        if (_audioSender == null || ReferenceEquals(_audioPeerConnection, peerConnection))
        {
            return;
        }
        if (!AudioSender.OfferReceivesAudio(sdp))
        {
            _logger.LogInformation("The panel did not ask for audio (older panel?); sending picture only");
            return;
        }

        peerConnection.addTrack(CreateAudioTrack());
        _audioPeerConnection = peerConnection;
    }

    /// <summary>
    /// The agent's audio track: Opus only. The rtpmap is always opus/48000/2 (RFC 7587); the
    /// answer takes the panel's payload type and fmtp, so stereo=1 from the panel stays.
    /// </summary>
    public static MediaStreamTrack CreateAudioTrack() =>
        new(new AudioFormat(AudioCodecsEnum.OPUS, 111, 48000, 2, "minptime=10;useinbandfec=1"), MediaStreamStatusEnum.SendOnly);

public async Task<bool> InitiateConnectionAsync(string targetPeerId)
{
    if (_peerConnection == null)
    {
        _logger.LogError("Peer connection not initialized");
        return false;
    }

    try
    {
        _logger.LogInformation("Initiating connection to {TargetPeer}", targetPeerId);

        // Create offer
        var offer = _peerConnection.createOffer(new RTCOfferOptions());
        await _peerConnection.setLocalDescription(offer);

        // Send offer to target peer via signaling; with keyframe-request feedback (see SdpFeedback).
        var sentOffer = new RTCSessionDescriptionInit { type = offer.type, sdp = SdpFeedback.AddKeyframeRequests(offer.sdp) };
        await SendSignalingMessage(new SignalingMessage
        {
            Type = "offer",
            PeerId = _nodeId,
            Payload = JsonSerializer.SerializeToElement(sentOffer, SessionDescriptionJsonOptions),
            Target = targetPeerId
        });

        _logger.LogInformation("Offer sent to {TargetPeer}", targetPeerId);
        await SendHeldCandidatesAsync();
        return true;
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to initiate connection to {TargetPeer}", targetPeerId);
        return false;
    }
}

    private async Task HandleAnswer(SignalingMessage msg)
    {
        if (_peerConnection == null) return;
        if (!string.IsNullOrWhiteSpace(msg.PeerId))
        {
            _peerId = msg.PeerId;
        }
        if (msg.Payload == null) return;
        var answer = JsonSerializer.Deserialize<RTCSessionDescriptionInit>(msg.Payload.Value.GetRawText(), SessionDescriptionJsonOptions);
        if (answer != null)
        {
            _peerConnection.setRemoteDescription(answer);
            _remoteDescriptionSet = true;
            ApplyPendingIceCandidates();
        }
    }

    private Task SendLocalCandidate(RTCIceCandidate candidate) =>
        SendSignalingMessage(new SignalingMessage
        {
            Type = "ice-candidate",
            PeerId = _nodeId,
            Target = _peerId,
            Payload = JsonSerializer.SerializeToElement(new
            {
                candidate = ToBrowserCandidate(candidate.candidate),
                sdpMid = candidate.sdpMid,
                sdpMLineIndex = candidate.sdpMLineIndex
            })
        });

    /// <summary>
    /// SIPSorcery writes a candidate without the "candidate:" prefix ("2318853706 1 udp ...
    /// typ host"); a browser refuses it ("Error processing ICE candidate"), which left a panel
    /// outside this PC's LAN with none of its addresses.
    /// </summary>
    public static string ToBrowserCandidate(string candidate)
    {
        var trimmed = candidate.Trim();
        return trimmed.Length == 0 || trimmed.StartsWith("candidate:", StringComparison.Ordinal)
            ? trimmed
            : "candidate:" + trimmed;
    }

    /// <summary>
    /// Sends the candidates found while the description was being made, now that the other
    /// side has the description they belong to.
    /// </summary>
    private async Task SendHeldCandidatesAsync()
    {
        foreach (var candidate in _localCandidates.Release())
        {
            await SendLocalCandidate(candidate);
        }
    }

    private async Task HandleIceCandidate(SignalingMessage msg)
    {
        if (_peerConnection == null || msg.Payload == null) return;
        var candidate = JsonSerializer.Deserialize<RTCIceCandidateInit>(msg.Payload.Value.GetRawText());
        // A browser without camera permission hides its host addresses behind .local names that
        // the agent cannot resolve; the agent then learns the panel's address from its checks.
        _logger.LogInformation("ICE remote candidate: {Candidate}", candidate?.candidate);
        // A new panel's candidate may overtake its offer: it is not for the current session.
        if (!_remoteDescriptionSet || !IsCurrentPeer(msg.PeerId))
        {
            _pendingIceCandidates.Enqueue((msg.PeerId, candidate));
            _logger.LogDebug("Queued ICE candidate until its session description is set");
            return;
        }

        _peerConnection.addIceCandidate(candidate);
    }

    private void ApplyPendingIceCandidates()
    {
        if (_peerConnection == null) return;
        while (_pendingIceCandidates.TryDequeue(out var pending))
        {
            // The rest are late ones of an earlier panel.
            if (IsCurrentPeer(pending.PeerId)) _peerConnection.addIceCandidate(pending.Candidate);
        }
    }

    /// <summary>Each panel session signals from an address of its own; an old peer may send none.</summary>
    private bool IsCurrentPeer(string? peerId) => string.IsNullOrEmpty(peerId) || peerId == _peerId;

    /// <summary>
    /// Starts the message reader and the keep-alive of one signaling socket. Both end with
    /// that socket, so every socket MonitorConnectionAsync reconnects with needs its own:
    /// without a reader the agent stays "online" in the panel but never sees an offer.
    /// </summary>
    private void StartSignalingLoops(ClientWebSocket socket)
    {
        var token = _cts!.Token;
        _signalingTask = Task.Run(() => SignalingLoopAsync(socket, token), token);
        _keepAliveTask = Task.Run(() => KeepAliveLoopAsync(socket, token), token);
    }

    private async Task SignalingLoopAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        // A message larger than the buffer (an offer with many codecs) arrives in parts.
        using var message = new MemoryStream();
        var consecutiveErrors = 0;
        const int maxConsecutiveErrors = 20;

        while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            try
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _logger.LogInformation("Signaling socket closed by server");
                    break;
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                var text = result.MessageType == WebSocketMessageType.Text
                    ? Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length)
                    : null;
                message.SetLength(0);

                if (text != null)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        _logger.LogDebug("Received empty message, skipping");
                        continue;
                    }
                    _logger.LogDebug("Received signaling message: {Text}", text);
                    // The server answered this connection: an update may keep this version.
                    _selfUpdate?.MarkHealthy();
                    HandleSignalingText(text);
                }

                // Reset error counter on successful receive
                consecutiveErrors = 0;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveErrors++;
                message.SetLength(0);
                _logger.LogError(ex, "Error in signaling loop (error {Count}/{Max}), continuing...", consecutiveErrors, maxConsecutiveErrors);

                // Don't break immediately on error, allow some retries
                if (consecutiveErrors >= maxConsecutiveErrors)
                {
                    _logger.LogError("Too many consecutive errors, breaking signaling loop");
                    break;
                }

                await Task.Delay(100, cancellationToken);
            }
        }

        if (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            // Nobody would read this socket any more, yet it looks open, so the monitor
            // would not reconnect. Drop it: the monitor then connects again with a new reader.
            _logger.LogWarning("Signaling reader stopped on an open socket; closing it to reconnect");
            socket.Abort();
        }
        _logger.LogInformation("Signaling loop ended");
    }

    private async Task KeepAliveLoopAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        // Send keep-alive every 10 seconds to minimize idle window
        // Control plane has a bug where idle timeout (60s) isn't reset by keep-alive messages
        // We still send ping to keep connection as alive as possible
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(10000, cancellationToken);

            if (socket.State != WebSocketState.Open)
            {
                _logger.LogWarning("KeepAlive: WebSocket connection lost (state: {State})", socket.State);
                break;
            }

            try
            {
                // Send ping for basic keep-alive (server responds with pong)
                var pingMsg = new SignalingMessage
                {
                    Type = "ping",
                    PeerId = _nodeId,
                    Target = "server",
                    Payload = JsonSerializer.SerializeToElement(new { timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() })
                };
                await SendSignalingMessage(pingMsg);
                _logger.LogDebug("KeepAlive: Sent application ping");
                await SendUpdateResultAsync();
                await SendNetworksAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "KeepAlive: Failed to send keep-alive, connection may be dead");
                break;
            }
        }
    }

    private async Task MonitorConnectionAsync()
    {
        // Fast reconnect (100ms) to minimize window where panel can't connect
        // Control plane closes idle connections after 60s despite keep-alive (bug)
        var reconnectDelay = TimeSpan.FromMilliseconds(100);
        var maxReconnectDelay = TimeSpan.FromSeconds(5);

        while (!_cts!.Token.IsCancellationRequested)
        {
            await Task.Delay(100, _cts.Token); // Check every 100ms for faster disconnect detection

            // Check if signaling socket is still open
            if (_signalingSocket?.State != WebSocketState.Open)
            {
                _logger.LogWarning("Signaling connection lost, attempting reconnect...");

                try
                {
                    // Dispose old socket
                    _signalingSocket?.Dispose();

                    // A ClientWebSocket that failed ConnectAsync cannot be reused. Create
                    // and dispose one socket per attempt, and only publish a connected socket.
                    // The token may have expired while connected (15 min by default):
                    // refresh it, or register again, before reconnecting.
                    var token = await GetAccessTokenAsync(_cts.Token)
                        ?? throw new InvalidOperationException("no node token: " + (_auth?.LastResult?.Message ?? "unknown"));
                    var wsUrl = _controlPlaneUrl.Replace("http", "ws") + $"/api/v1/ws?token={Uri.EscapeDataString(token)}";
                    var reconnected = false;
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        var candidate = new ClientWebSocket();
                        candidate.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
                        candidate.Options.CollectHttpResponseDetails = true;
                        candidate.Options.SetRequestHeader("User-Agent", "UzakEkran-Agent/1.0");
                        candidate.Options.SetRequestHeader("Connection", "keep-alive");
                        candidate.Options.SetRequestHeader("Upgrade", "websocket");
                        candidate.Options.SetRequestHeader("Sec-WebSocket-Protocol", "json");
                        candidate.Options.SetRequestHeader("Sec-WebSocket-Extensions", "permessage-deflate; client_max_window_bits");

                        try
                        {
                            await candidate.ConnectAsync(new Uri(wsUrl), _cts.Token);
                            _signalingSocket = candidate;
                            reconnected = true;
                            break;
                        }
                        catch (OperationCanceledException) when (_cts.Token.IsCancellationRequested)
                        {
                            candidate.Dispose();
                            throw;
                        }
                        catch (Exception ex)
                        {
                            candidate.Dispose();
                            var retryMs = Math.Min((attempt + 1) * 100, 1000); // 100ms, 200ms, 300ms, 400ms, 500ms
                            _logger.LogWarning(ex, "Reconnect attempt {Attempt}/5 failed; retrying in {Delay}ms", attempt + 1, retryMs);
                            await Task.Delay(TimeSpan.FromMilliseconds(retryMs), _cts.Token);
                        }
                    }

                    if (!reconnected)
                    {
                        throw new WebSocketException("All 5 WebSocket reconnect attempts failed.");
                    }

                    _logger.LogInformation("Reconnected to control plane signaling");

                    // The previous socket's reader and keep-alive ended with it.
                    StartSignalingLoops(_signalingSocket!);

                    // Re-send join message
                    await SendSignalingMessage(new SignalingMessage { Type = "join", Target = "panel" });
                    await SendRemoteDesktopInfoAsync();
                    await SendAgentInfoAsync();
                    _ = SendNetworksAsync(newConnection: true);
                    await SendRecordingInfoAsync();

                    // Reset reconnect delay on successful reconnect
                    reconnectDelay = TimeSpan.FromMilliseconds(100);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to reconnect, retrying in {Delay}ms", reconnectDelay.TotalMilliseconds);
                    // A refused handshake may mean the server no longer accepts our token
                    // (e.g. it restarted with a new JWT secret): renew it on the next try.
                    _auth?.InvalidateAccessToken();
                    await Task.Delay(reconnectDelay, _cts.Token);
                    reconnectDelay = TimeSpan.FromMilliseconds(Math.Min(reconnectDelay.TotalMilliseconds * 2, 5000));
                }
            }
        }
    }

    private CapturedFrame? _lastCapturedFrame;

    private void OnFrameCaptured(CapturedFrame frame)
    {
        if (frame.PixelData != null)
        {
            Volatile.Write(ref _lastCapturedFrame, frame);
        }

        var shown = frame.MonitorId ?? _shownDisplay; // a stand-in shows none
        if (_screenAvailable == frame.IsPlaceholder || shown != _shownDisplay)
        {
            _screenAvailable = !frame.IsPlaceholder;
            _shownDisplay = shown;
            if (_screenStateChanged.CurrentCount == 0) _screenStateChanged.Release();
        }

        // Frames are sent by CapturerVideoSource. Remember where the captured monitor is,
        // so remote mouse positions (frame pixels) can be put on the desktop.
        var current = _inputGeometry;
        var (videoWidth, videoHeight) = FrameVideoSize(frame, _config.MaxVideoHeight);
        if (current == null || current.Left != frame.DesktopLeft || current.Top != frame.DesktopTop ||
            current.Width != frame.DesktopWidth || current.Height != frame.DesktopHeight ||
            current.VideoWidth != videoWidth || current.VideoHeight != videoHeight)
        {
            _inputGeometry = new FrameGeometry(frame.DesktopLeft, frame.DesktopTop, frame.DesktopWidth, frame.DesktopHeight, videoWidth, videoHeight);
        }
    }

    /// <summary>
    /// The size the panel sees the frame at: the size the encoder scales it to. A frame the
    /// capturer already scaled on the GPU (NV12) is encoded at its own size; its
    /// <see cref="CapturedFrame.DesktopWidth"/> is still the monitor's size in desktop pixels.
    /// </summary>
    public static (int Width, int Height) FrameVideoSize(CapturedFrame frame, int maxVideoHeight)
    {
        return frame.PixelFormat == VideoPixelFormat.NV12
            ? (frame.Width, frame.Height)
            : VideoScaling.Fit(frame.Width, frame.Height, maxVideoHeight);
    }

    private sealed record FrameGeometry(int Left, int Top, int Width, int Height, int VideoWidth, int VideoHeight);

    // HandleSignalingText is no longer needed with Socket.IO (events are handled via On callbacks)
    // Kept for compatibility with data channel messages
    private void HandleSignalingText(string text)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<SignalingMessage>(text);
            if (msg != null)
            {
                HandleSignalingMessage(msg, fromServer: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse signaling message");
        }
    }

    /// <summary>Tells the control plane the running version and how the last update went.</summary>
    private async Task SendAgentInfoAsync()
    {
        if (_selfUpdate == null) return;
        await SendSignalingMessage(_selfUpdate.Info());
        _reportedUpdate = null;
        await SendUpdateResultAsync();
    }

    // guncelle.ps1 writes the result after watching the new agent for a while.
    private async Task SendUpdateResultAsync()
    {
        var result = _selfUpdate?.LastResult();
        if (result == null || result == _reportedUpdate || _signalingSocket?.State != WebSocketState.Open) return;
        await SendSignalingMessage(result);
        _reportedUpdate = result;
    }

    /// <summary>
    /// Tells the control plane which local networks this computer is on, so that another computer
    /// there can wake this one, and this one can wake others.
    /// </summary>
    private async Task SendNetworksAsync(bool newConnection = false)
    {
        if (_wakeOnLan == null) return;
        try
        {
            // Asking the router for its address can take seconds.
            var networks = await Task.Run(_wakeOnLan.Networks);
            var message = JsonSerializer.SerializeToElement(new { type = "network-info", networks });
            if (!newConnection && message.GetRawText() == _reportedNetworks) return;
            await SendSignalingMessage(message);
            _reportedNetworks = message.GetRawText();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not tell the control plane this computer's networks");
        }
    }

    /// <summary>Tells the control plane that this agent answers <see cref="RecordingRequests"/>.</summary>
    private async Task SendRecordingInfoAsync()
    {
        if (_recordings != null) await SendSignalingMessage(new { type = "recording-info" });
    }

    /// <summary>Another computer on this network is asleep and the panel wants it.</summary>
    private async Task HandleWake(JsonElement request)
    {
        if (_wakeOnLan == null) return;
        string? id = null;
        var error = string.Empty;
        try
        {
            id = request.GetProperty("id").GetString();
            await _wakeOnLan.WakeAsync(request.GetProperty("macs").Deserialize<string[]>() ?? []);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not wake another computer");
            error = ex.Message;
        }
        await SendSignalingMessage(new { type = "wake-result", id, error });
    }

    private async Task HandleUpdate(string? version)
    {
        if (_selfUpdate == null) return;
        var status = await Task.Run(() => _selfUpdate.Request(version));
        _logger.LogInformation("Update to {Version}: {State} {Reason}", status.Version, status.State, status.Message);
        await SendSignalingMessage(status);
    }

    /// <summary>Tells the control plane where the panel's private mode finds this computer.</summary>
    private async Task SendRemoteDesktopInfoAsync()
    {
        try
        {
            var info = RemoteDesktopInfo.Read();
            _logger.LogInformation("Remote Desktop (private mode): {State}, port {Port}", info.State, info.Port);
            await SendSignalingMessage(info);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the Remote Desktop settings");
        }
    }

    /// <summary>The panel leaves the private mode for the normal one; see <see cref="ConsoleReturn"/>.</summary>
    private async Task HandleDesktopRelease()
    {
        var result = await ConsoleReturn.RunAsync();
        if (result.Ok)
        {
            _logger.LogInformation("Windows session given back from Remote Desktop to this computer's screen");
        }
        else
        {
            _logger.LogWarning("Windows session not given back to this computer's screen: {Reason}", result.Error);
        }
        await SendSignalingMessage(result);
    }

    private async Task SendSignalingMessage<T>(T msg)
    {
        if (_signalingSocket?.State != WebSocketState.Open) return;

        try
        {
            var json = JsonSerializer.Serialize(msg);
            var bytes = Encoding.UTF8.GetBytes(json);
            await _signalingSocket!.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts!.Token);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send signaling message");
        }
    }

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();

        if (_signalingTask != null)
        {
            await Task.WhenAny(_signalingTask, Task.Delay(5000));
        }

        if (_keepAliveTask != null)
        {
            await Task.WhenAny(_keepAliveTask, Task.Delay(5000));
        }

        _capturer.FrameCaptured -= OnFrameCaptured;
        await _capturer.StopAsync();
        _audioSender?.Stop();

        if (_signalingSocket?.State == WebSocketState.Open)
        {
            try
            {
                await _signalingSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                // The control plane is already gone; there is nothing left to close politely.
                _logger.LogDebug(ex, "Signaling socket was already closed by the other side");
            }
        }

        _videoSource?.Dispose();
        _videoSource = null;

        _peerConnection?.close();
        _peerConnection?.Dispose();
        _peerConnection = null;

        _signalingSocket?.Dispose();
        _signalingSocket = null;

        Disconnected?.Invoke(_peerId);
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async Task DisposeAsync()
    {
        await DisconnectAsync();
        _cts?.Dispose();
    }

    /// <summary>
    /// Helper class to parse TURN server configuration from JSON
    /// </summary>
    internal class TurnServerConfig
    {
        [JsonPropertyName("urls")]
        public string Urls { get; set; } = string.Empty;

        [JsonPropertyName("username")]
        public string Username { get; set; } = string.Empty;

        [JsonPropertyName("credential")]
        public string Credential { get; set; } = string.Empty;
    }

    /// <summary>
    /// Parse ICE transport policy string to SIPSorcery enum
    /// </summary>
    internal static RTCIceTransportPolicy ParseIceTransportPolicy(string policy)
    {
        return policy?.ToLowerInvariant() switch
        {
            "relay" => RTCIceTransportPolicy.relay,
            _ => RTCIceTransportPolicy.all
        };
    }

    /// <summary>
    /// True for RTCP payload-specific feedback that asks for a new keyframe (PLI or FIR).
    /// </summary>
    public static bool IsKeyframeRequest(RTCPCompoundPacket? report)
    {
        var header = report?.Feedback?.Header;
        return header != null &&
               header.PacketType == RTCPReportTypesEnum.PSFB &&
               (header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI ||
                header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR);
    }

    /// <summary>
    /// Adaptive bitrate control loop - periodically updates encoder bitrate based on network conditions.
    /// </summary>
    private async Task AdaptiveBitrateLoopAsync()
    {
        _logger.LogInformation("Starting adaptive bitrate control loop");

        // The token of the client's run that started this loop; a later run starts its own loop.
        var token = _cts!.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(2000, token); // Update every 2 seconds

                    // Check if we're still connected (track via event)
                    if (_bitrateController != null && _isConnected)
                    {
                        var targetBitrate = _bitrateController.GetTargetBitrateKbps();

                        // Update encoder bitrate
                        _videoEncoder?.UpdateBitrate(targetBitrate);

                        _logger.LogDebug("ABR: Target bitrate = {Bitrate}kbps, State = {State}",
                            targetBitrate, _bitrateController.State);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in adaptive bitrate loop");
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _abrLoopStarted, 0);
        }

        _logger.LogInformation("Adaptive bitrate control loop stopped");
    }
}

public class SignalingMessage
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("peerId")]
    public string? PeerId { get; set; }

    [JsonPropertyName("payload")]
    public JsonElement? Payload { get; set; }

    [JsonPropertyName("target")]
    public string? Target { get; set; }

    /// <summary>"update": the agent version to install.</summary>
    [JsonPropertyName("version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Version { get; set; }
}

/// <summary>
/// Message types for data channel communication
/// </summary>
public enum DataChannelMessageType : byte
{
    // Input messages
    MouseMove = 0x01,
    MouseDown = 0x02,
    MouseUp = 0x03,
    MouseWheel = 0x04,
    KeyDown = 0x05,
    KeyUp = 0x06,
    TextInput = 0x07,
    Hotkey = 0x08,

    // File transfer messages
    FileStart = 0x10,
    FileChunk = 0x11,
    FileEnd = 0x12,
    FileRequest = 0x13,
    FileAck = 0x14,

    // Clipboard messages
    ClipboardText = 0x20,
    ClipboardImage = 0x21,
    ClipboardFiles = 0x22,
    ClipboardRequest = 0x23,
    ClipboardSync = 0x24,
    ClipboardChunk = 0x25,

    // Mesh VPN messages
    MeshVpnControl = 0x30,

    /// <summary>
    /// Agent to panel, on "input": a byte, 0 while Windows does not let the screen be captured;
    /// then a byte, 1 while Remote Desktop shows this Windows session (the private mode).
    /// </summary>
    ScreenState = 0x31,

    /// <summary>Agent to panel, on "input": the computer's screens; see <see cref="DisplayMessages"/>.</summary>
    DisplayList = 0x32,

    /// <summary>Panel to agent, on "input": show this screen; see <see cref="DisplayMessages"/>.</summary>
    SelectDisplay = 0x33,

    /// <summary>Panel to agent, on "input": a byte, 1 to start recording and 0 to stop.</summary>
    RecordingControl = 0x34,

    /// <summary>Agent to panel, on "input": see <see cref="RecordingMessages"/>.</summary>
    RecordingState = 0x35,
}

/// <summary>
/// Mesh VPN control message for WebRTC data channel
/// </summary>
public class MeshVpnControlMessage
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty; // "peer_config", "key_rotation", "derp_map", "ping", "pong"

    [JsonPropertyName("fromNodeId")]
    public string FromNodeId { get; set; } = string.Empty;

    [JsonPropertyName("toNodeId")]
    public string ToNodeId { get; set; } = string.Empty;

    [JsonPropertyName("payload")]
    public JsonElement? Payload { get; set; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [JsonPropertyName("messageId")]
    public string MessageId { get; set; } = Guid.NewGuid().ToString();
}

/// <summary>
/// File transfer state for tracking in-progress transfers
/// </summary>
internal class FileTransferState
{
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public long ReceivedBytes { get; set; }
    public string TempPath { get; set; } = string.Empty;
    public FileStream? FileStream { get; set; }
}

/// <summary>
/// SIPSorcery video source: screen capturer frames -> video encoder (H.264 on the GPU, or VP8 on
/// libvpx) -> encoded samples.
/// </summary>
/// <remarks>
/// <para>
/// Only codecs the agent can encode are offered in SDP, and before each answer the track is narrowed
/// to the one codec chosen for that session (<see cref="SelectFormatForOffer"/>), so SIPSorcery can
/// never packetize the encoder's output as a different codec. Encoding runs only while a peer is connected.
/// </para>
/// <para>
/// Desktop Duplication delivers a frame only when something on screen changes. The source keeps the
/// latest captured frame and a timer encodes it again when a frame was held back by the frame-rate
/// limit, when a keyframe was requested (new viewer, RTCP PLI/FIR), or when nothing was sent for a
/// second, so a viewer always ends up with the current picture and loss on a still screen gets noticed
/// and repaired.
/// </para>
/// <para>
/// <see cref="OnVideoSourceEncodedSample"/> passes, as its duration, the time since the previous sample
/// in 90 kHz units (0 for the first one), so RTP timestamps follow the wall clock.
/// </para>
/// </remarks>
public sealed class CapturerVideoSource : IVideoSource, IDisposable
{
    private const int RefreshTimerMs = 20;
    private const int IdleRefreshMs = 1000;

    private readonly ICapturer _capturer;
    private readonly ILogger _logger;
    private readonly EncodeIVideoEncoder? _videoEncoder;
    private readonly List<VideoFormat> _formats = new();
    private VideoFormat _encoderFormat;
    private readonly bool _encoderSupported;
    private readonly object _encodeLock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    // Encoding runs on its own thread. The capture loop only hands over the newest frame, so
    // capturing the next frame and encoding this one overlap (field: Celeron J4125, capture
    // and encode in series held the picture to 8-12 fps).
    private readonly Thread _encodeThread;
    private readonly AutoResetEvent _encodeSignal = new(false);

    private VideoFormat _currentFormat;
    private volatile bool _started;
    private volatile bool _paused;
    private volatile bool _peerConnected;
    private volatile bool _keyframeRequested = true;
    private volatile bool _disposed;
    private CapturedFrame? _latestFrame;
    private int _latestFrameDirty;
    private long _lastEncodeAtMs = -IdleRefreshMs;
    private readonly FrameRateLimit _rateLimit = new();
    private long _lastSentAtMs = -1;
    private long _framesSent;
    private int _encodeErrorLogged;
    private volatile int _targetFrameRate = 30;
    private int _targetBitrateKbps = 2000;
    private readonly VideoSendStats _sendStats = new();
    // UTC ticks of the oldest panel input not yet followed by a sent frame; 0 = none.
    private long _pendingInputTicks;

    /// <summary>
    /// A panel input was injected; the next frame captured after it is timed to its send
    /// (the "input" figures of the Video 10s log).
    /// </summary>
    public void NoteInput() => Interlocked.CompareExchange(ref _pendingInputTicks, DateTime.UtcNow.Ticks, 0);

    /// <summary>
    /// A keyframe at least this often, in case a request for one is lost. The browser's
    /// requests (PLI/FIR) reach the agent since the RTCP feedback was wired up (PR 36), so this
    /// is only a safety net. It used to be 3 s: a 720p screen keyframe is 30-120 KB, ten times
    /// a normal frame, and on a weak Wi-Fi each one arrived late enough that the browser's
    /// jitter buffer grew to cover it, holding back every frame (and the mouse on it).
    /// </summary>
    public const long KeyframeRefreshMs = 10000;

    /// <summary>
    /// On a slow CPU (field: Celeron J4125, software VP8) a keyframe costs 100+ ms and a
    /// forced one every 3 s stalled the picture and starved the audio. The refresh interval
    /// therefore stretches to this many times the recent keyframe encode time, up to
    /// <see cref="MaxKeyframeRefreshMs"/>; a fast PC (keyframe &lt; 100 ms) keeps 10 s.
    /// </summary>
    public const double KeyframeCostFactor = 100;
    public const long MaxKeyframeRefreshMs = 15000;
    private double _keyframeEncodeMsAvg;
    private long _lastKeyframeAtMs = long.MinValue / 2;
    private int _keyframeRequests;

    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;
#pragma warning disable CS0067 // Required by IVideoSource; this source only produces encoded samples.
    public event RawVideoSampleDelegate? OnVideoSourceRawSample;
    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;
#pragma warning restore CS0067
    public event SourceErrorDelegate? OnVideoSourceError;

    /// <summary>Raised when SDP negotiation picks the format to send.</summary>
    public event Action<VideoFormat>? OnVideoSourceFormatChanged;

    public CapturerVideoSource(ICapturer capturer, ILogger logger, EncodeIVideoEncoder? videoEncoder = null)
    {
        _capturer = capturer;
        _logger = logger;
        _videoEncoder = videoEncoder;

        // The codecs the encoder can produce, preferred first: H.264 (when the PC has a working
        // encoder) and VP8, which every browser decodes. SIPSorcery packetizes both.
        var codecs = videoEncoder is SelectableVideoEncoder selectable
            ? selectable.AvailableCodecs
            : videoEncoder != null ? new[] { videoEncoder.CodecName } : Array.Empty<string>();
        foreach (var codec in codecs)
        {
            if (codec.Equals("vp8", StringComparison.OrdinalIgnoreCase) || codec.Equals("h264", StringComparison.OrdinalIgnoreCase))
            {
                _formats.Add(VideoCodecNegotiation.FormatFor(codec));
            }
        }
        _encoderSupported = _formats.Count > 0;
        _encoderFormat = _encoderSupported ? _formats[0] : VideoCodecNegotiation.FormatFor("vp8");
        _currentFormat = _encoderFormat;

        if (videoEncoder == null)
        {
            _logger.LogError("No video encoder is registered; the peer will receive no video");
        }
        else if (!_encoderSupported)
        {
            _logger.LogError("Video encoder {Codec} is not supported by the video source; the peer will receive no video",
                videoEncoder.CodecName);
        }

        // Above the capture and the thread pool: a frame that waits here is a frame late.
        _encodeThread = new Thread(EncodeLoop) { IsBackground = true, Name = "Video encode", Priority = ThreadPriority.AboveNormal };
        _encodeThread.Start();
        _capturer.FrameCaptured += OnCapturerFrameCaptured;
    }

    /// <summary>Number of encoded frames handed to the peer connection.</summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    private bool IsSending => _started && !_paused && _peerConnected && !_disposed;

    public Task<VideoFormat?> InitialiseVideoSourceDevice()
    {
        if (_videoEncoder != null && _encoderSupported)
        {
            // The size is a first guess; the encoder follows the size of the captured frames.
            var initialized = _videoEncoder.Initialize(1920, 1080, _targetFrameRate, _targetBitrateKbps, _targetFrameRate * 10);
            if (initialized)
            {
                _logger.LogInformation("Video encoder ready: {Codec} (hardware: {Hardware})",
                    _videoEncoder.CodecName, _videoEncoder.IsHardwareAccelerated);
            }
            else
            {
                _logger.LogError("Video encoder {Codec} could not be initialized; the peer will receive no video",
                    _videoEncoder.CodecName);
                OnVideoSourceError?.Invoke($"Video encoder {_videoEncoder.CodecName} could not be initialized");
            }
        }

        return Task.FromResult<VideoFormat?>(_currentFormat);
    }

    public void SetVideoSourceFormat(VideoFormat format)
    {
        _currentFormat = format;
        if (_videoEncoder is SelectableVideoEncoder selectable &&
            _formats.Exists(f => f.Codec == format.Codec) &&
            selectable.Select(VideoCodecNegotiation.CodecName(format.Codec)))
        {
            _encoderFormat = _formats.Find(f => f.Codec == format.Codec);
        }

        if (format.Codec != _encoderFormat.Codec)
        {
            _logger.LogError("Negotiated video codec {Codec} does not match the encoder ({EncoderCodec})",
                format.Codec, _encoderFormat.Codec);
        }
        else
        {
            _logger.LogInformation("Video format negotiated: {Codec} (payload type {PayloadType})", format.Codec, format.FormatID);
        }

        _keyframeRequested = true;
        OnVideoSourceFormatChanged?.Invoke(format);
    }

    public List<VideoFormat> GetVideoSourceFormats() => new(_formats);

    /// <summary>The codec of the frames this source sends (after negotiation).</summary>
    public VideoCodecsEnum ActiveCodec => _encoderFormat.Codec;

    /// <summary>
    /// The one format to answer the browser's offer with: the first codec of
    /// <see cref="GetVideoSourceFormats"/> that the offer accepts (H.264 needs
    /// packetization-mode=1), VP8 when it names none of them. The encoder is switched to it.
    /// </summary>
    public VideoFormat SelectFormatForOffer(string? offerSdp)
    {
        if (!_encoderSupported)
        {
            return _encoderFormat;
        }

        var codecs = _formats.ConvertAll(f => VideoCodecNegotiation.CodecName(f.Codec));
        if (_videoEncoder is SelectableVideoEncoder selectable)
        {
            // An H.264 encoder that failed since the track was made is no longer offered.
            codecs = codecs.FindAll(c => selectable.AvailableCodecs.Contains(c));
        }
        var chosen = VideoCodecNegotiation.Choose(codecs, offerSdp);
        var format = _formats.Find(f => VideoCodecNegotiation.CodecName(f.Codec) == chosen);
        if (format.IsEmpty())
        {
            format = _encoderFormat;
        }
        SetVideoSourceFormat(format);
        return format;
    }

    public void SetFrameRate(double frameRate, int? bitrateKbps = null)
    {
        _targetFrameRate = Math.Clamp((int)Math.Round(frameRate), 1, 60);
        if (bitrateKbps is > 0)
        {
            _targetBitrateKbps = bitrateKbps.Value;
        }

        _logger.LogInformation("Video target: {FrameRate} fps, {Bitrate} kbps", _targetFrameRate, _targetBitrateKbps);

        _videoEncoder?.UpdateFrameRate(_targetFrameRate);
        _videoEncoder?.UpdateBitrate(_targetBitrateKbps);
    }

    public void SetMaxFrameRate(bool maxFrameRate)
    {
        // The frame rate comes from configuration (SetFrameRate).
    }

    /// <summary>
    /// Tells the source whether a peer is connected. Encoding (and the refresh timer) only run while
    /// one is; a new peer starts with a keyframe.
    /// </summary>
    public void SetPeerConnected(bool connected)
    {
        if (_disposed) return;

        _peerConnected = connected;
        _capturer.Watched = connected;
        if (connected)
        {
            _keyframeRequested = true;
            Interlocked.Exchange(ref _pendingInputTicks, 0);
            lock (_encodeLock) _sendStats.Reset();
            WakeEncoder();
            _logger.LogInformation("Video: peer connected, sending screen");
        }
        else
        {
            _logger.LogInformation("Video: peer gone, stopped encoding after {Frames} frames", FramesSent);
        }
    }

    public Task StartVideo()
    {
        _started = true;
        _paused = false;
        _keyframeRequested = true;
        return Task.CompletedTask;
    }

    public Task CloseVideo()
    {
        _started = false;
        return Task.CompletedTask;
    }

    public Task PauseVideo()
    {
        _paused = true;
        return Task.CompletedTask;
    }

    public Task ResumeVideo()
    {
        _paused = false;
        _keyframeRequested = true;
        return Task.CompletedTask;
    }

    public void RestrictFormats(Func<VideoFormat, bool> filter)
    {
        // The format is chosen per offer (SelectFormatForOffer).
    }

    public void ExternalVideoSourceRawSample(uint timestamp, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat)
    {
        // Frames come from the screen capturer, not from outside.
    }

    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage)
    {
        // Frames come from the screen capturer, not from outside.
    }

    /// <summary>Makes the next encoded frame a keyframe (e.g. after RTCP PLI/FIR from the browser).</summary>
    public void ForceKeyFrame()
    {
        Interlocked.Increment(ref _keyframeRequests);
        _keyframeRequested = true;
        WakeEncoder();
    }

    private void WakeEncoder()
    {
        try
        {
            if (!_disposed) _encodeSignal.Set();
        }
        catch (ObjectDisposedException)
        {
            // Disposed meanwhile; nothing to encode.
        }
    }

    public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;

    public bool IsVideoSourcePaused() => !_started || _paused;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _started = false;
        _capturer.FrameCaptured -= OnCapturerFrameCaptured;
        if (_peerConnected) _capturer.Watched = false;
        _encodeSignal.Set();
        if (Thread.CurrentThread != _encodeThread && _encodeThread.Join(TimeSpan.FromSeconds(2)))
        {
            _encodeSignal.Dispose();
        }
        lock (_encodeLock)
        {
            // Wait for an encode in progress; the encoder itself is owned by the DI container.
            _latestFrame = null;
        }
    }

    private void EncodeLoop()
    {
        while (!_disposed)
        {
            bool signalled;
            try
            {
                // While a peer is connected, wake regularly: a frame held back by the frame-rate
                // limit, a keyframe request and the idle refresh are all sent from here.
                signalled = _encodeSignal.WaitOne(_peerConnected ? RefreshTimerMs : Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            if (_disposed) return;
            TryEncode(fromTimer: !signalled);
        }
    }

    /// <summary>
    /// Gives the source a frame captured before it existed (the screen as it is now). On a
    /// still screen the capturer sends nothing new, and a new session would stay black.
    /// </summary>
    public void Seed(CapturedFrame frame) => OnCapturerFrameCaptured(frame);

    private void OnCapturerFrameCaptured(CapturedFrame frame)
    {
        if (frame.PixelData == null || frame.Width < 2 || frame.Height < 2)
        {
            return;
        }

        Volatile.Write(ref _latestFrame, frame);
        Interlocked.Exchange(ref _latestFrameDirty, 1);
        if (IsSending)
        {
            WakeEncoder();
        }
    }

    /// <summary>How often to force a keyframe, given the recent keyframe encode time.</summary>
    public static long KeyframeRefreshInterval(double keyframeEncodeMs) =>
        (long)Math.Clamp(keyframeEncodeMs * KeyframeCostFactor, KeyframeRefreshMs, MaxKeyframeRefreshMs);

    private void TryEncode(bool fromTimer)
    {
        var encoder = _videoEncoder;
        if (!IsSending || encoder == null || !_encoderSupported)
        {
            return;
        }

        // Only the encode thread encodes; the lock keeps Dispose and the stats reset out of it.
        if (!Monitor.TryEnter(_encodeLock))
        {
            return;
        }

        try
        {
            var frame = Volatile.Read(ref _latestFrame);
            if (frame == null || !IsSending)
            {
                return;
            }

            var now = _clock.ElapsedMilliseconds;
            var sinceLastEncode = now - _lastEncodeAtMs;
            var dirty = Volatile.Read(ref _latestFrameDirty) != 0;
            var keyframe = _keyframeRequested || now - _lastKeyframeAtMs >= KeyframeRefreshInterval(_keyframeEncodeMsAvg);

            var due = dirty || keyframe
                ? _rateLimit.IsDue(now, _targetFrameRate)
                : fromTimer && sinceLastEncode >= IdleRefreshMs;
            if (!due)
            {
                return;
            }

            Interlocked.Exchange(ref _latestFrameDirty, 0);
            _keyframeRequested = false;
            _lastEncodeAtMs = now;
            _rateLimit.Sent(now, _targetFrameRate);

            var encodeStart = Stopwatch.GetTimestamp();
            var encoded = encoder.EncodeFrame(frame, keyframe);
            var encodeMs = Stopwatch.GetElapsedTime(encodeStart).TotalMilliseconds;
            var data = encoded?.Data;
            if (data == null || data.Length == 0)
            {
                if (keyframe) _keyframeRequested = true;
                return;
            }

            var elapsedRtpUnits = _lastSentAtMs < 0 ? 0u : (uint)Math.Min(uint.MaxValue / 2, (now - _lastSentAtMs) * 90L);
            _lastSentAtMs = now;

            OnVideoSourceEncodedSample?.Invoke(elapsedRtpUnits, data);
            var sent = Interlocked.Increment(ref _framesSent);

            if (encoded!.IsKeyFrame)
            {
                _lastKeyframeAtMs = now;
                _keyframeEncodeMsAvg = _keyframeEncodeMsAvg <= 0
                    ? encodeMs
                    : _keyframeEncodeMsAvg * 0.7 + encodeMs * 0.3;
            }
            var sentAt = DateTime.UtcNow;
            _sendStats.RecordLatency((sentAt - frame.Timestamp).TotalMilliseconds);
            var inputTicks = Interlocked.Read(ref _pendingInputTicks);
            if (inputTicks != 0 && frame.Timestamp.Ticks >= inputTicks &&
                Interlocked.CompareExchange(ref _pendingInputTicks, 0, inputTicks) == inputTicks)
            {
                _sendStats.RecordInputLatency((sentAt.Ticks - inputTicks) / (double)TimeSpan.TicksPerMillisecond);
            }
            var report = _sendStats.Record(now, data.Length, encodeMs, encoded.IsKeyFrame);
            if (report is { } r)
            {
                LogSendReport(r);
            }
            if (sent == 1)
            {
                _logger.LogInformation("First video frame sent: {Width}x{Height}, {Bytes} bytes, keyframe {KeyFrame}",
                    frame.Width, frame.Height, data.Length, encoded!.IsKeyFrame);
            }
            else if (keyframe)
            {
                _logger.LogDebug("Keyframe {Count} sent: {Bytes} bytes", sent, data.Length);
            }

            // An asynchronous hardware encoder can have a second frame ready already. Send it
            // now (1 ms later on the RTP clock): held back to the next call, every frame from
            // then on would reach the screen one frame late, and the mouse lags behind.
            if (encoder is IVideoEncoderBacklog backlog)
            {
                while (backlog.TakePending() is { Data.Length: > 0 } pending)
                {
                    OnVideoSourceEncodedSample?.Invoke(90u, pending.Data);
                    sent = Interlocked.Increment(ref _framesSent);
                    if (pending.IsKeyFrame) _lastKeyframeAtMs = now;
                    if (_sendStats.Record(now, pending.Data.Length, 0, pending.IsKeyFrame) is { } pendingReport) LogSendReport(pendingReport);
                }
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _encodeErrorLogged, 1) == 0)
            {
                _logger.LogError(ex, "Video encoding failed");
            }
        }
        finally
        {
            Monitor.Exit(_encodeLock);
        }
    }

    // Stutter diagnosis: low fps with a high encode time means the CPU, a long gap with a
    // fast encoder means capture or the network; keyframe requests are the browser's PLI/FIR
    // after a loss.
    private void LogSendReport(VideoSendStats.Report r)
    {
        _logger.LogInformation(
            "Video {Seconds:0}s: {Frames} frames ({Fps} fps), {Kbps} kbps, {Keyframes} keyframes, {Requests} keyframe requests, encode avg {EncodeAvg} ms max {EncodeMax} ms, longest gap {Gap} ms, capture to send avg {LatencyAvg} ms max {LatencyMax} ms, input to send avg {InputAvg} ms max {InputMax} ms ({InputSamples} moves)",
            r.Seconds, r.Frames, r.Fps, r.Kbps, r.Keyframes, Interlocked.Exchange(ref _keyframeRequests, 0),
            r.EncodeMsAverage, r.EncodeMsMax, r.MaxGapMs, r.LatencyMsAverage, r.LatencyMsMax,
            r.InputMsAverage, r.InputMsMax, r.InputSamples);
    }
}
