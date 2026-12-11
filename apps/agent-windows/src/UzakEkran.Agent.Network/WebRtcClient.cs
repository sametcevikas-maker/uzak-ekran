using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using UzakEkran.Agent.Synergy.Protocol;
using EncodeIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;
using CoreEncodedFrame = UzakEkran.Agent.Core.Abstractions.EncodedFrame;
using CoreMouseButton = UzakEkran.Agent.Core.Abstractions.MouseButton;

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
    private readonly ConcurrentQueue<RTCIceCandidateInit> _pendingIceCandidates = new();
    private volatile bool _remoteDescriptionSet;
    private volatile bool _isConnected = false;
    private string _nodeId = string.Empty;
    private string _peerId = string.Empty;
    private string _accessToken = string.Empty;
    private string _controlPlaneUrl = string.Empty;

    // File transfer state
    private readonly ConcurrentDictionary<string, FileTransferState> _fileTransfers = new();
    private readonly EncodeIVideoEncoder? _videoEncoder;
    private readonly BitrateController? _bitrateController;
    private readonly SynergyManager? _synergyManager;
    private readonly ISessionRecorder? _sessionRecorder;
    private uint _rtpTimestamp = 0;

    public event Action<string>? Connected;
    public event Action<string>? Disconnected;
    public event Action<string, byte[]>? DataReceived;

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
        ISessionRecorder? sessionRecorder = null)
    {
        _logger = logger;
        _config = config.Value;
        _capturer = capturer;
        _inputInjector = inputInjector;
        _httpClient = httpClient;
        _videoEncoder = videoEncoder;
        _bitrateController = bitrateController;
        _synergyManager = synergyManager;
        _sessionRecorder = sessionRecorder;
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

            // First, register with control plane to get a valid token
            Console.WriteLine($"[WebRtcClient] Starting node registration for {nodeId} at {controlPlaneUrl}");
            _logger.LogInformation("Starting node registration for {NodeId} at {Url}", nodeId, controlPlaneUrl);
            var registered = await RegisterNodeAsync(nodeId, _cts.Token);
            Console.WriteLine($"[WebRtcClient] First registration result: {registered}, AccessToken length: {_accessToken?.Length ?? 0}");
            _logger.LogInformation("First registration result: {Registered}, AccessToken length: {Len}", registered, _accessToken?.Length ?? 0);

            if (!registered)
            {
                Console.WriteLine($"[WebRtcClient] Failed to register node with control plane (first attempt)");
                _logger.LogError("Failed to register node with control plane (first attempt)");
                return false;
            }

            _logger.LogDebug("Received access token for node {NodeId}", nodeId);

            // Force a new token by registering again
            Console.WriteLine($"[WebRtcClient] Forcing fresh registration to get new token...");
            _logger.LogInformation("Forcing fresh registration to get new token...");
            var registered2 = await RegisterNodeAsync(nodeId, _cts.Token);
            Console.WriteLine($"[WebRtcClient] Second registration result: {registered2}, AccessToken length: {_accessToken?.Length ?? 0}");
            _logger.LogInformation("Second registration result: {Registered}, AccessToken length: {Len}", registered2, _accessToken?.Length ?? 0);

            if (!registered2)
            {
                Console.WriteLine($"[WebRtcClient] Failed to register node with control plane (second attempt)");
                _logger.LogError("Failed to register node with control plane (second attempt)");
                return false;
            }

            _logger.LogDebug("Received refreshed access token for node {NodeId}", nodeId);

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

            var wsUrl = controlPlaneUrl.Replace("http", "ws") + $"/api/v1/ws?token={Uri.EscapeDataString(_accessToken)}";
            Console.WriteLine("[WebRtcClient] Connecting to control plane WebSocket...");
            _logger.LogInformation("Connecting to control plane WebSocket endpoint");
            await _signalingSocket.ConnectAsync(new Uri(wsUrl), _cts.Token);

            Console.WriteLine("[WebRtcClient] Connected to control plane signaling");
            _logger.LogInformation("Connected to control plane signaling");

            // Send initial join message to announce presence
            await SendSignalingMessage(new SignalingMessage { Type = "join", Target = "panel" });

            // Initialize WebRTC peer connection
            await InitializePeerConnectionAsync();

            // Start signaling message loop
            _signalingTask = Task.Run(SignalingLoopAsync, _cts.Token);

            // Start keep-alive (every 3 seconds)
            _keepAliveTask = Task.Run(KeepAliveLoopAsync, _cts.Token);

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

    private async Task<bool> RegisterNodeAsync(string nodeId, CancellationToken cancellationToken)
    {
        try
        {
            // Get public key from config
            var publicKey = _config.PublicKey;
            if (string.IsNullOrEmpty(publicKey))
            {
                // Generate a placeholder public key for testing
                publicKey = "test-public-key-placeholder";
            }

            var registerRequest = new
            {
                node_id = nodeId,
                public_key = publicKey,
                hostname = Environment.MachineName
            };

            var json = JsonSerializer.Serialize(registerRequest);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            _logger.LogInformation("Registering node {NodeId} with control plane at {Url}", nodeId, $"{_controlPlaneUrl}/api/v1/register");
            _logger.LogInformation("Registration request: {Request}", json);

            var response = await _httpClient.PostAsync(
                $"{_controlPlaneUrl}/api/v1/register",
                content,
                cancellationToken);

            _logger.LogInformation("Registration response status: {StatusCode}", response.StatusCode);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                _logger.LogError("Node registration failed: {StatusCode} - {Error}", response.StatusCode, error);
                return false;
            }

            var responseJson = await response.Content.ReadAsStringAsync();
            _logger.LogInformation("Registration response: {Response}", responseJson);
            var registerResponse = JsonSerializer.Deserialize<RegisterResponse>(responseJson);

            if (registerResponse == null || string.IsNullOrEmpty(registerResponse.AccessToken))
            {
                _logger.LogError("Invalid registration response");
                return false;
            }

            _accessToken = registerResponse.AccessToken;
            _logger.LogInformation("Node registered successfully: {NodeId}", nodeId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to register node");
            return false;
        }
    }

    private async Task<string> GetAuthTokenAsync()
    {
        return _accessToken;
    }

    private class RegisterResponse
    {
        [JsonPropertyName("node_id")]
        public string NodeId { get; set; } = string.Empty;

        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;
    }

    private async Task InitializePeerConnectionAsync()
    {
        var iceServers = new List<RTCIceServer>();

        // Add STUN servers
        if (!string.IsNullOrWhiteSpace(_config.StunServers))
        {
            foreach (var stunUrl in _config.StunServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                iceServers.Add(new RTCIceServer { urls = stunUrl.Trim() });
            }
        }

        // Add TURN servers from JSON
        if (!string.IsNullOrWhiteSpace(_config.TurnServersJson) && _config.TurnServersJson != "[]")
        {
            try
            {
                var turnServers = System.Text.Json.JsonSerializer.Deserialize<List<TurnServerConfig>>(_config.TurnServersJson);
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
                _logger.LogWarning(ex, "Failed to parse TURN servers JSON");
            }
        }

        var config = new RTCConfiguration
        {
            iceServers = iceServers,
            iceTransportPolicy = ParseIceTransportPolicy(_config.IceTransportPolicy),
            iceCandidatePoolSize = 10
        };

        _remoteDescriptionSet = false;
        while (_pendingIceCandidates.TryDequeue(out _)) { }
        _peerConnection = new RTCPeerConnection(config);

        _peerConnection.onconnectionstatechange += state =>
        {
            _logger.LogInformation("WebRTC connection state: {State}", state);
            if (state == RTCPeerConnectionState.connected)
            {
                Connected?.Invoke(_peerId);

                // Start adaptive bitrate controller when connected
                if (_bitrateController != null)
                {
                    _ = Task.Run(AdaptiveBitrateLoopAsync);
                }
            }
            else if (state == RTCPeerConnectionState.disconnected || state == RTCPeerConnectionState.failed)
            {
                Disconnected?.Invoke(_peerId);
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

        // Add video track from capturer with hardware encoder
        var videoSource = new CapturerVideoSource(_capturer, _logger, _videoEncoder);
        var formats = videoSource.GetVideoSourceFormats();
        var videoTrack = new MediaStreamTrack(formats, MediaStreamStatusEnum.SendOnly);

        await videoSource.InitialiseVideoSourceDevice();
        await videoSource.StartVideo();

        // Configure video encoding parameters from config
        videoSource.SetFrameRate(_config.TargetFrameRate, _config.TargetBitrateKbps);

        long sentVideoFrames = 0;
        int loggedVideoSendError = 0;

        _peerConnection.addTrack(videoTrack);

        videoSource.OnVideoSourceEncodedSample += (durationRtpUnits, sample) =>
        {
            var peerConnection = _peerConnection;
            if (peerConnection == null) return;

            try
            {
                peerConnection.SendVideo(durationRtpUnits, sample);
                if (Interlocked.Increment(ref sentVideoFrames) == 1)
                {
                    _logger.LogInformation("First encoded video frame sent to peer ({Bytes} bytes)", sample.Length);
                }

                // Also send to session recorder if available
                if (_sessionRecorder != null)
                {
                    var encodedFrame = new CoreEncodedFrame
                    {
                        Data = sample,
                        IsKeyFrame = false,
                        Timestamp = DateTime.UtcNow,
                        FrameNumber = sentVideoFrames,
                        RtpTimestamp = _rtpTimestamp,
                        RtpDuration = durationRtpUnits
                    };
                    _sessionRecorder.EnqueueFrame(encodedFrame);
                }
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
                _logger.LogDebug("ICE candidate generated: {Candidate}", candidate.candidate);
                var iceMsg = new SignalingMessage
                {
                    Type = "ice-candidate",
                    PeerId = _nodeId,
                    Target = _peerId,
                    Payload = JsonSerializer.SerializeToElement(new
                    {
                        candidate = candidate.candidate,
                        sdpMid = candidate.sdpMid,
                        sdpMLineIndex = candidate.sdpMLineIndex
                    })
                };
                _ = SendSignalingMessage(iceMsg);
            }
        };
    }

    private void SetupDataChannel(RTCDataChannel channel)
    {
        _dataChannels[channel.label] = channel;

        channel.onopen += () =>
        {
            _logger.LogInformation("Data channel opened: {Label}", channel.label);
        };

        // Handle messages (both text and binary via the same delegate)
        channel.onmessage += (RTCDataChannel dc, DataChannelPayloadProtocols protocol, byte[] data) =>
        {
            if (data == null || data.Length == 0) return;

            Console.WriteLine($"[FILE TRANSFER] onmessage: label={channel.label}, protocol={protocol}, data.Length={data.Length}");
            _logger.LogDebug("onmessage: label={Label}, protocol={Protocol}, data.Length={Length}", channel.label, protocol, data.Length);

            // Fire DataReceived event for ISynergyTransport
            DataReceived?.Invoke(_peerId, data);

            // Also write to a test file to verify this is being called - use current directory
            try
            {
                var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test_onmessage.log");
                File.AppendAllText(logPath, $"[{DateTime.Now}] onmessage: label={channel.label}, protocol={protocol}, data.Length={data.Length}\n");
            }
            catch { }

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
                Console.WriteLine($"[FILE TRANSFER] onmessage: label={channel.label}, protocol={protocol}, data.Length={data.Length}, firstByte={data[0]}");
                _ = HandleBinaryMessage(channel.label, data);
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

    private async Task HandleBinaryMessage(string label, byte[] data)
    {
        try
        {
            if (data.Length < 1) return;

            // First byte is message type
            var msgType = (DataChannelMessageType)data[0];
            var payload = data.Length > 1 ? data[1..] : Array.Empty<byte>();

            Console.WriteLine($"[FILE TRANSFER] HandleBinaryMessage: label={label}, msgType={msgType}, payload.Length={payload.Length}");
            _logger.LogDebug("HandleBinaryMessage: label={Label}, msgType={MsgType}, payload.Length={Length}", label, msgType, payload.Length);

            // Also write to a test file to verify this is being called
            try
            {
                File.AppendAllText("C:\\test_binarymessage.log", $"[{DateTime.Now}] HandleBinaryMessage: label={label}, msgType={msgType}, payload.Length={payload.Length}\n");
            }
            catch { }

            switch (label)
            {
                case "input":
                    HandleInputMessage(msgType, payload);
                    break;
                case "file":
                    Console.WriteLine($"[FILE TRANSFER] Routing to HandleFileMessage: msgType={msgType}, payload.Length={payload.Length}");
                    _logger.LogInformation("Routing to HandleFileMessage: msgType={MsgType}, payload.Length={Length}", msgType, payload.Length);
                    HandleFileMessage(msgType, payload);
                    break;
                case "clipboard":
                    await HandleClipboardMessage(msgType, payload);
                    break;
                case "synergy":
                    HandleSynergyMessage(data);
                    break;
                case "meshvpn":
                    HandleMeshVpnMessage(data);
                    break;
                default:
                    Console.WriteLine($"[FILE TRANSFER] Unknown channel label: '{label}', msgType={msgType}");
                    _logger.LogWarning("Unknown channel label: {Label}, msgType={MsgType}", label, msgType);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle binary message on channel {Label}", label);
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
                    int x = BitConverter.ToInt32(payload, 0);
                    int y = BitConverter.ToInt32(payload, 4);
                    _inputInjector.InjectMouseMove(x, y);
                }
                break;
            case DataChannelMessageType.MouseDown:
                if (payload.Length >= 1)
                {
                    var button = (CoreMouseButton)payload[0];
                    _inputInjector.InjectMouseDown(button);
                }
                break;
            case DataChannelMessageType.MouseUp:
                if (payload.Length >= 1)
                {
                    var button = (CoreMouseButton)payload[0];
                    _inputInjector.InjectMouseUp(button);
                }
                break;
            case DataChannelMessageType.MouseWheel:
                if (payload.Length >= 4)
                {
                    int delta = BitConverter.ToInt32(payload, 0);
                    _inputInjector.InjectMouseWheel(delta);
                }
                break;
            case DataChannelMessageType.KeyDown:
                if (payload.Length >= 2)
                {
                    ushort vk = BitConverter.ToUInt16(payload, 0);
                    ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                    bool extended = payload.Length >= 5 && payload[4] != 0;
                    _inputInjector.InjectKeyDown(vk, scanCode, extended);
                }
                break;
            case DataChannelMessageType.KeyUp:
                if (payload.Length >= 2)
                {
                    ushort vk = BitConverter.ToUInt16(payload, 0);
                    ushort scanCode = payload.Length >= 4 ? BitConverter.ToUInt16(payload, 2) : (ushort)0;
                    bool extended = payload.Length >= 5 && payload[4] != 0;
                    _inputInjector.InjectKeyUp(vk, scanCode, extended);
                }
                break;
            case DataChannelMessageType.TextInput:
                var text = System.Text.Encoding.UTF8.GetString(payload);
                _inputInjector.InjectText(text);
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
    var debugLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "filetransfer_debug.log");
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] >>> HandleFileStart ENTERED, payload.Length={payload.Length}\n"); } catch { }

    Console.WriteLine($"[FILE TRANSFER] HandleFileStart called, payload length: {payload.Length}");
    _logger.LogInformation("HandleFileStart called, payload length: {Length}", payload.Length);

    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] HandleFileStart called, payload length: {payload.Length}\n"); } catch { }

    _logger.LogInformation("HandleFileStart called, payload length: {Length}", payload.Length);

    if (payload.Length < 10)
    {
        Console.WriteLine($"[FILE TRANSFER] HandleFileStart: payload too short ({payload.Length} bytes)");
        _logger.LogWarning("HandleFileStart: payload too short ({Length} bytes)", payload.Length);
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] RETURN: payload too short\n"); } catch { }
        return; // min: nameLen(2) + name(1+) + size(8)
    }

    var nameLen = BitConverter.ToUInt16(payload, 0);
    Console.WriteLine($"[FILE TRANSFER] HandleFileStart: nameLen={nameLen}, payload.Length={payload.Length}");
    _logger.LogInformation("HandleFileStart: nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] nameLen={nameLen}, payload.Length={payload.Length}\n"); } catch { }

    if (payload.Length < 2 + nameLen + 8)
    {
        Console.WriteLine($"[FILE TRANSFER] HandleFileStart: payload too short for nameLen={nameLen}, payload.Length={payload.Length}");
        _logger.LogWarning("HandleFileStart: payload too short for nameLen={NameLen}, payload.Length={PayloadLen}", nameLen, payload.Length);
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] RETURN: payload too short for nameLen={nameLen}\n"); } catch { }
        return;
    }

    var fileName = System.Text.Encoding.UTF8.GetString(payload, 2, nameLen);
    var fileSize = BitConverter.ToInt64(payload, 2 + nameLen);

    Console.WriteLine($"[FILE TRANSFER] File transfer started: {fileName} ({fileSize} bytes)");
    _logger.LogInformation("File transfer started: {FileName} ({FileSize} bytes)", fileName, fileSize);
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] File transfer started: {fileName} ({fileSize} bytes)\n"); } catch { }

    // Create temp file path - sanitize filename
    var safeFileName = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
    var tempPath = Path.Combine(Path.GetTempPath(), "uzek_transfer_" + Guid.NewGuid().ToString("N") + "_" + safeFileName);

    Console.WriteLine($"[FILE TRANSFER] Creating temp file at: {tempPath}");
    _logger.LogInformation("Creating temp file at: {TempPath}", tempPath);
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] Creating temp file at: {tempPath}\n"); } catch { }

    FileStream fileStream = null;
    try
    {
        fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write);
        Console.WriteLine($"[FILE TRANSFER] FileStream created successfully at {tempPath}");
        _logger.LogInformation("FileStream created successfully");
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] FileStream created successfully at {tempPath}\n"); } catch { }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FILE TRANSFER] Failed to create FileStream at {tempPath}: {ex.Message}");
        _logger.LogError(ex, "Failed to create FileStream at {TempPath}", tempPath);
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] Failed to create FileStream: {ex.Message}\n"); } catch { }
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

    Console.WriteLine($"[FILE TRANSFER] File transfer state created and stored, key={state.TempPath}");
    _logger.LogInformation("File transfer state created and stored, key={Key}", state.TempPath);
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] File transfer state created and stored, key={state.TempPath}\n"); } catch { }

    // Send ACK
    SendFileAck();

    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] <<< HandleFileStart EXIT\n"); } catch { }
}

    private void HandleFileChunk(byte[] payload)
{
    var debugLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "filetransfer_debug.log");
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] >>> HandleFileChunk ENTERED, payload.Length={payload.Length}\n"); } catch { }

    if (payload.Length < 8)
    {
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] HandleFileChunk RETURN: payload too short\n"); } catch { }
        return; // offset(8)
    }

    var offset = BitConverter.ToInt64(payload, 0);
    var data = payload.Skip(8).ToArray();

    // Find the transfer state by finding the one with matching offset
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == offset && s.FileStream != null);
    if (state == null)
    {
        Console.WriteLine($"[FILE TRANSFER] HandleFileChunk: No state found for offset {offset}");
        _logger.LogWarning("HandleFileChunk: No state found for offset {Offset}", offset);
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] HandleFileChunk: No state found for offset {offset}\n"); } catch { }
        return;
    }

    state.FileStream.Write(data, 0, data.Length);
    state.FileStream.Flush(); // Ensure data is written to disk
    state.ReceivedBytes += data.Length;

    Console.WriteLine($"[FILE TRANSFER] File chunk received: {state.ReceivedBytes}/{state.FileSize} bytes");
    _logger.LogDebug("File chunk received: {Received}/{Total} bytes", state.ReceivedBytes, state.FileSize);

    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] File chunk received: {state.ReceivedBytes}/{state.FileSize} bytes\n"); } catch { }

    // Send ACK
    SendFileAck();
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] <<< HandleFileChunk EXIT\n"); } catch { }
}

private void HandleFileEnd(byte[] payload)
{
    var debugLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "filetransfer_debug.log");
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] >>> HandleFileEnd ENTERED\n"); } catch { }

    // Find the transfer that's complete (ReceivedBytes == FileSize)
    var state = _fileTransfers.Values.FirstOrDefault(s => s.ReceivedBytes == s.FileSize && s.FileStream != null);
    if (state == null)
    {
        Console.WriteLine($"[FILE TRANSFER] HandleFileEnd: No completed transfer found");
        _logger.LogWarning("HandleFileEnd: No completed transfer found");
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] HandleFileEnd: No completed transfer found\n"); } catch { }
        return;
    }

    state.FileStream?.Flush();
    state.FileStream?.Dispose();
    state.FileStream = null;

    Console.WriteLine($"[FILE TRANSFER] File transfer completed: {state.FileName} saved to {state.TempPath}");
    _logger.LogInformation("File transfer completed: {FileName} saved to {Path}", state.FileName, state.TempPath);
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] File transfer completed: {state.FileName} saved to {state.TempPath}\n"); } catch { }

    // Verify file exists and has correct size
    try
    {
        var fileInfo = new FileInfo(state.TempPath);
        if (fileInfo.Exists)
        {
            Console.WriteLine($"[FILE TRANSFER] Verified file exists: {fileInfo.Length} bytes");
            try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] Verified file exists: {fileInfo.Length} bytes\n"); } catch { }
        }
        else
        {
            Console.WriteLine($"[FILE TRANSFER] ERROR: File not found at {state.TempPath}");
            try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] ERROR: File not found at {state.TempPath}\n"); } catch { }
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FILE TRANSFER] Error verifying file: {ex.Message}");
        try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] Error verifying file: {ex.Message}\n"); } catch { }
    }

    // TODO: Move file to final destination if needed
    // For now, file is in temp path

    _fileTransfers.TryRemove(state.TempPath, out _);

    // Send ACK
    SendFileAck();
    try { File.AppendAllText(debugLogPath, $"[{DateTime.Now}] <<< HandleFileEnd EXIT\n"); } catch { }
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

    private async Task HandleClipboardMessage(DataChannelMessageType msgType, byte[] payload)
    {
        // Clipboard sync protocol:
        // Type 0: ClipboardText (UTF-8 text)
        // Type 1: ClipboardImage (PNG data)
        // Type 2: ClipboardFiles (file list)
        // Type 3: ClipboardRequest (request clipboard)
        _logger.LogDebug("Clipboard message received: {Type}, {Length} bytes", msgType, payload.Length);

        try
        {
            switch (msgType)
            {
                case DataChannelMessageType.ClipboardText:
                    var text = System.Text.Encoding.UTF8.GetString(payload);
                    await _inputInjector.SetClipboardTextAsync(text);
                    _logger.LogInformation("Clipboard text set: {Length} chars", text.Length);
                    break;

                case DataChannelMessageType.ClipboardRequest:
                    var clipboardText = await _inputInjector.GetClipboardTextAsync();
                    if (!string.IsNullOrEmpty(clipboardText))
                    {
                        var response = System.Text.Encoding.UTF8.GetBytes(clipboardText);
                        SendClipboardData("clipboard", DataChannelMessageType.ClipboardText, response);
                        _logger.LogInformation("Clipboard text sent: {Length} chars", clipboardText.Length);
                    }
                    else
                    {
                        _logger.LogDebug("Clipboard is empty");
                    }
                    break;

                case DataChannelMessageType.ClipboardImage:
                    // TODO: Implement image clipboard
                    _logger.LogWarning("ClipboardImage not yet implemented");
                    break;

                case DataChannelMessageType.ClipboardFiles:
                    // TODO: Implement file list clipboard
                    _logger.LogWarning("ClipboardFiles not yet implemented");
                    break;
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

    private void HandleSignalingMessage(SignalingMessage msg)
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

            _logger.LogInformation("Applying WebRTC offer from {PeerId}", _peerId);
            _peerConnection.setRemoteDescription(offer);
            _remoteDescriptionSet = true;
            ApplyPendingIceCandidates();

            var answer = _peerConnection.createAnswer(new RTCAnswerOptions());
            _peerConnection.setLocalDescription(answer);
            await SendSignalingMessage(new SignalingMessage
            {
                Type = "answer",
                PeerId = _nodeId,
                Payload = JsonSerializer.SerializeToElement(answer, SessionDescriptionJsonOptions),
                Target = _peerId
            });

            _logger.LogInformation("WebRTC answer sent to {PeerId}", _peerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle WebRTC offer from {PeerId}", msg.PeerId);
        }
    }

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

        // Send offer to target peer via signaling
        await SendSignalingMessage(new SignalingMessage
        {
            Type = "offer",
            PeerId = _nodeId,
            Payload = JsonSerializer.SerializeToElement(_peerConnection.localDescription, SessionDescriptionJsonOptions),
            Target = targetPeerId
        });

        _logger.LogInformation("Offer sent to {TargetPeer}", targetPeerId);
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

    private async Task HandleIceCandidate(SignalingMessage msg)
    {
        if (_peerConnection == null || msg.Payload == null) return;
        var candidate = JsonSerializer.Deserialize<RTCIceCandidateInit>(msg.Payload.Value.GetRawText());
        if (!_remoteDescriptionSet)
        {
            _pendingIceCandidates.Enqueue(candidate);
            _logger.LogDebug("Queued ICE candidate until remote description is set");
            return;
        }

        _peerConnection.addIceCandidate(candidate);
    }

    private void ApplyPendingIceCandidates()
    {
        if (_peerConnection == null) return;
        while (_pendingIceCandidates.TryDequeue(out var candidate))
        {
            _peerConnection.addIceCandidate(candidate);
        }
    }

    private async Task SignalingLoopAsync()
    {
        var buffer = new byte[8192];
        var consecutiveErrors = 0;
        const int maxConsecutiveErrors = 20;

        while (!_cts!.Token.IsCancellationRequested && _signalingSocket?.State == WebSocketState.Open)
        {
            try
            {
                var result = await _signalingSocket!.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _logger.LogInformation("Signaling socket closed by server");
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        _logger.LogDebug("Received empty message, skipping");
                        continue;
                    }
                    _logger.LogDebug("Received signaling message: {Text}", text);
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
                _logger.LogError(ex, "Error in signaling loop (error {Count}/{Max}), continuing...", consecutiveErrors, maxConsecutiveErrors);

                // Don't break immediately on error, allow some retries
                if (consecutiveErrors >= maxConsecutiveErrors)
                {
                    _logger.LogError("Too many consecutive errors, breaking signaling loop");
                    break;
                }

                await Task.Delay(100, _cts.Token);
            }
        }
        _logger.LogInformation("Signaling loop ended");
    }

    private async Task KeepAliveLoopAsync()
    {
        // Send keep-alive every 10 seconds to minimize idle window
        // Control plane has a bug where idle timeout (60s) isn't reset by keep-alive messages
        // We still send ping to keep connection as alive as possible
        while (!_cts!.Token.IsCancellationRequested)
        {
            await Task.Delay(10000, _cts.Token);

            if (_signalingSocket?.State != WebSocketState.Open)
            {
                _logger.LogWarning("KeepAlive: WebSocket connection lost (state: {State})", _signalingSocket?.State);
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
                    var wsUrl = _controlPlaneUrl.Replace("http", "ws") + $"/api/v1/ws?token={Uri.EscapeDataString(_accessToken)}";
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

                    // Re-send join message
                    await SendSignalingMessage(new SignalingMessage { Type = "join", Target = "panel" });

                    // Reset reconnect delay on successful reconnect
                    reconnectDelay = TimeSpan.FromMilliseconds(100);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to reconnect, retrying in {Delay}ms", reconnectDelay.TotalMilliseconds);
                    await Task.Delay(reconnectDelay, _cts.Token);
                    reconnectDelay = TimeSpan.FromMilliseconds(Math.Min(reconnectDelay.TotalMilliseconds * 2, 5000));
                }
            }
        }
    }

    private void OnFrameCaptured(CapturedFrame frame)
    {
        // Frame is automatically sent via VideoTrackSource
    }

    // HandleSignalingText is no longer needed with Socket.IO (events are handled via On callbacks)
    // Kept for compatibility with data channel messages
    private void HandleSignalingText(string text)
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

    private async Task SendSignalingMessage(SignalingMessage msg)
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

        if (_signalingSocket?.State == WebSocketState.Open)
        {
            await _signalingSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", CancellationToken.None);
        }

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
    /// Adaptive bitrate control loop - periodically updates encoder bitrate based on network conditions.
    /// </summary>
    private async Task AdaptiveBitrateLoopAsync()
    {
        _logger.LogInformation("Starting adaptive bitrate control loop");

        while (!_cts!.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2000, _cts.Token); // Update every 2 seconds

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

    // Mesh VPN messages
    MeshVpnControl = 0x30,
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
/// Video source that wraps the screen capturer and encodes frames using hardware or software encoder.
/// Supports H.264 (hardware via MediaFoundation) and VP8/VP9 (software fallback).
/// </summary>
public class CapturerVideoSource : IVideoSource
{
    private readonly ICapturer _capturer;
    private readonly ILogger _logger;
    private readonly EncodeIVideoEncoder? _videoEncoder;
    private readonly object _lock = new();

    private bool _isVideoSourcePaused = true;
    private VideoFormat _currentFormat = new(VideoCodecsEnum.H264, 97); // Default to H.264 for hardware encoding
    private int _targetFrameRate = 60;
    private int _targetBitrateKbps = 8000;
    private DateTime _lastFrameTime = DateTime.UtcNow;
    private uint _rtpTimestamp = 0;

    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;
    public event RawVideoSampleDelegate? OnVideoSourceRawSample;
    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;
    public event SourceErrorDelegate? OnVideoSourceError;
    public event Action<VideoFormat>? OnVideoSourceFormatChanged;

    public CapturerVideoSource(ICapturer capturer, ILogger logger, EncodeIVideoEncoder? videoEncoder = null)
    {
        _capturer = capturer;
        _logger = logger;
        _videoEncoder = videoEncoder;
        _capturer.FrameCaptured += OnCapturerFrameCaptured;
    }

    public Task<VideoFormat?> InitialiseVideoSourceDevice()
    {
        _isVideoSourcePaused = false;

        // Initialize hardware encoder if available
        if (_videoEncoder != null)
        {
            var initialized = _videoEncoder.Initialize(1920, 1080, _targetFrameRate, _targetBitrateKbps, 60);
            if (initialized)
            {
                _logger.LogInformation("Hardware encoder initialized: {Codec} (Hardware: {Hardware})",
                    _videoEncoder.CodecName, _videoEncoder.IsHardwareAccelerated);
            }
            else
            {
                _logger.LogWarning("Hardware encoder initialization failed, will use software fallback");
            }
        }

        _logger.LogInformation("Initializing video source device with format: {Codec}", _currentFormat.Codec);
        return Task.FromResult<VideoFormat?>(_currentFormat);
    }

    public void SetVideoSourceFormat(VideoFormat format)
    {
        lock (_lock)
        {
            _currentFormat = format;
            _logger.LogInformation("Video format changed to: {Codec}", format.Codec);

            // Reinitialize encoder with new format
            if (_videoEncoder != null)
            {
                _videoEncoder.Reset();
            }

            OnVideoSourceFormatChanged?.Invoke(format);
        }
    }

    public List<VideoFormat> GetVideoSourceFormats()
    {
        return new List<VideoFormat>
        {
            new VideoFormat(VideoCodecsEnum.H264, 97),
            new VideoFormat(VideoCodecsEnum.VP8, 96),
            new VideoFormat(VideoCodecsEnum.VP9, 98)
        };
    }

    public void SetFrameRate(double frameRate, int? bitrateKbps = null)
    {
        _targetFrameRate = Math.Clamp((int)Math.Round(frameRate), 1, 60);
        if (bitrateKbps.HasValue)
            _targetBitrateKbps = bitrateKbps.Value;

        _logger.LogInformation("Frame rate set to {FrameRate} fps, bitrate {Bitrate} kbps", _targetFrameRate, _targetBitrateKbps);

        // Update encoder if available
        _videoEncoder?.UpdateFrameRate(_targetFrameRate);
        _videoEncoder?.UpdateBitrate(_targetBitrateKbps);
    }

    public void SetMaxFrameRate(bool maxFrameRate)
    {
        // Max frame rate mode - could be used to disable frame rate limiting
    }

    public Task StartVideo()
    {
        _isVideoSourcePaused = false;
        _logger.LogInformation("Video started");
        return Task.CompletedTask;
    }

    public Task CloseVideo()
    {
        _isVideoSourcePaused = true;
        _videoEncoder?.Reset();
        _logger.LogInformation("Video closed");
        return Task.CompletedTask;
    }

    public Task PauseVideo()
    {
        _isVideoSourcePaused = true;
        _logger.LogInformation("Video paused");
        return Task.CompletedTask;
    }

    public Task ResumeVideo()
    {
        _isVideoSourcePaused = false;
        _logger.LogInformation("Video resumed");
        return Task.CompletedTask;
    }

    public void RestrictFormats(Func<VideoFormat, bool> filter)
    {
        // Filter formats
    }

    public void ExternalVideoSourceRawSample(uint timestamp, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat)
    {
        // External raw sample input - not used for screen capture
    }

    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage)
    {
        // External raw sample input (faster) - not used for screen capture
    }

    public void ForceKeyFrame()
    {
        // Force keyframe on next frame
    }

    public bool HasEncodedVideoSubscribers()
    {
        return OnVideoSourceEncodedSample != null;
    }

    public bool IsVideoSourcePaused()
    {
        return _isVideoSourcePaused;
    }

    public void Dispose()
    {
        _capturer.FrameCaptured -= OnCapturerFrameCaptured;
        _videoEncoder?.Dispose();
        CloseVideo();
    }

    private void OnCapturerFrameCaptured(CapturedFrame frame)
    {
        var encoder = _videoEncoder;
        var pixelData = frame.PixelData;
        if (_isVideoSourcePaused || encoder == null || pixelData == null ||
            frame.Width < 2 || frame.Height < 2 ||
            (frame.Width & 1) != 0 || (frame.Height & 1) != 0)
        {
            return;
        }

        var requiredBytes = (long)frame.Width * frame.Height * 4;
        if (pixelData.LongLength < requiredBytes)
        {
            _logger.LogWarning("Captured frame buffer is too small: {ActualBytes} < {RequiredBytes}", pixelData.LongLength, requiredBytes);
            return;
        }

        // Rate limiting
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastFrameTime).TotalMilliseconds;
        var targetInterval = 1000.0 / _targetFrameRate;

        if (elapsed < targetInterval * 0.9)
            return;

        _lastFrameTime = now;

        try
        {
            // Force keyframe at intervals
            bool forceKeyframe = frame.IsKeyFrame;

            var encodedFrame = encoder.EncodeFrame(frame, forceKeyframe);

            if (encodedFrame?.Data != null && encodedFrame.Data.Length > 0)
            {
                // SIPSorcery expects the frame duration in 90 kHz RTP units
                var frameDurationRtpUnits = (uint)Math.Max(1, Math.Round(90000.0 / _targetFrameRate));
                _rtpTimestamp += frameDurationRtpUnits;
                OnVideoSourceEncodedSample?.Invoke(frameDurationRtpUnits, encodedFrame.Data);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error encoding frame {FrameNumber}", frame.FrameNumber);
        }
    }
}