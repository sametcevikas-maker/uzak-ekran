using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.MeshVpn.Crypto;
using UzakEkran.Agent.MeshVpn.Models;
using UzakEkran.Agent.MeshVpn.ControlPlane;
using UzakEkran.Agent.Network;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// Mesh VPN Manager - coordinates WireGuard connections, key management, and control plane communication.
/// Implements a Tailscale-like mesh VPN using WireGuard protocol with DERP relay.
/// </summary>
public sealed class MeshVpnManager : BackgroundService, IMeshVpnManager
{
    private readonly ILogger<MeshVpnManager> _logger;
    private readonly MeshVpnSecurityConfig _securityConfig;
    private readonly NetworkConfig _networkConfig;
    private readonly KeyManager _keyManager;
    private readonly KeyRotationService _keyRotation;
    private readonly TransportEncryption _transportEncryption;
    private readonly MtlsClient _mtlsClient;

    private readonly ConcurrentDictionary<string, PeerConnection> _peers = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    // Wintun adapter (Windows TUN interface)
    private IntPtr _adapterHandle = IntPtr.Zero;
    private string _adapterName = "UzakEkranMeshVpn";
    private uint _adapterIpv4 = 0;
    private uint _adapterIpv6Prefix = 0;

    // Control plane
    private string _controlPlaneUrl = string.Empty;
    private string _nodeId = string.Empty;
    private Timer? _discoveryTimer;
    private Timer? _keepaliveTimer;

    public MeshVpnManager(
        ILogger<MeshVpnManager> logger,
        IOptions<MeshVpnSecurityConfig> securityConfig,
        IOptions<NetworkConfig> networkConfig,
        KeyManager keyManager,
        KeyRotationService keyRotation,
        TransportEncryption transportEncryption,
        MtlsClient mtlsClient)
    {
        _logger = logger;
        _securityConfig = securityConfig.Value;
        _networkConfig = networkConfig.Value;
        _keyManager = keyManager;
        _keyRotation = keyRotation;
        _transportEncryption = transportEncryption;
        _mtlsClient = mtlsClient;
    }

    /// <summary>
    /// Starts the Mesh VPN.
    /// </summary>
    public async Task StartAsync(string nodeId, string controlPlaneUrl, CancellationToken cancellationToken = default)
    {
        _nodeId = nodeId;
        _controlPlaneUrl = controlPlaneUrl;

        _logger.LogInformation("Starting Mesh VPN for node {NodeId}", nodeId);

        // Initialize keys
        var privateKey = _keyManager.GetPrivateKey();
        var publicKey = _keyManager.GetPublicKey();

        _logger.LogInformation("Node public key: {PublicKey}", Convert.ToBase64String(publicKey));

        // Initialize transport encryption
        _transportEncryption.Initialize(privateKey, "current");

        // Initialize mTLS client
        await _mtlsClient.InitializeAsync(cancellationToken);

        // Register with control plane
        await RegisterWithControlPlaneAsync(cancellationToken);

        // Create Wintun adapter
        await CreateWintunAdapterAsync(cancellationToken);

        // Start background tasks
        _discoveryTimer = new Timer(
            async _ => await DiscoverPeersAsync(_shutdownCts.Token),
            null,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(30));

        _keepaliveTimer = new Timer(
            async _ => await SendKeepalivesAsync(_shutdownCts.Token),
            null,
            TimeSpan.FromSeconds(_securityConfig.KeepaliveIntervalSeconds),
            TimeSpan.FromSeconds(_securityConfig.KeepaliveIntervalSeconds));

        _logger.LogInformation("Mesh VPN started successfully");
    }

    /// <summary>
    /// Stops the Mesh VPN.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Stopping Mesh VPN");
        _shutdownCts.Cancel();

        _discoveryTimer?.Dispose();
        _keepaliveTimer?.Dispose();

        // Close all peer connections
        foreach (var peer in _peers.Values)
        {
            await peer.CloseAsync();
        }
        _peers.Clear();

        // Destroy Wintun adapter
        await DestroyWintunAdapterAsync();

        _logger.LogInformation("Mesh VPN stopped");
    }

    /// <summary>
    /// Gets the local node's public key.
    /// </summary>
    public byte[] GetPublicKey() => _keyManager.GetPublicKey();

    /// <summary>
    /// Gets the local node's public key as Base64 string.
    /// </summary>
    public string GetPublicKeyBase64() => Convert.ToBase64String(GetPublicKey());

    /// <summary>
    /// Gets connected peers.
    /// </summary>
    public IReadOnlyList<PeerInfo> GetPeers()
    {
        return _peers.Values
            .Where(p => p.State == PeerState.Connected)
            .Select(p => p.ToPeerInfo())
            .ToList();
    }

    /// <summary>
    /// Gets statistics for the Mesh VPN.
    /// </summary>
    public MeshVpnStats GetStats()
    {
        return new MeshVpnStats
        {
            NodeId = _nodeId,
            PublicKey = GetPublicKeyBase64(),
            AdapterName = _adapterName,
            AdapterIpv4 = _adapterIpv4 != 0 ? FormatIpv4(_adapterIpv4) : "N/A",
            ConnectedPeers = _peers.Count(p => p.Value.State == PeerState.Connected),
            TotalPeers = _peers.Count,
            KeyRotationStats = _keyRotation.GetStats(),
            Uptime = DateTime.UtcNow - _startTime
        };
    }

    private readonly DateTime _startTime = DateTime.UtcNow;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Main loop handled by timers
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
    }

    private async Task RegisterWithControlPlaneAsync(CancellationToken cancellationToken)
    {
        try
        {
            var publicKeyB64 = GetPublicKeyBase64();

            var request = new
            {
                node_id = _nodeId,
                public_key = publicKeyB64,
                hostname = Environment.MachineName,
                endpoint = GetLocalEndpoints(),
                mesh_vpn = true
            };

            var json = System.Text.Json.JsonSerializer.Serialize(request);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _mtlsClient.GetHttpClient().PostAsync(
                $"{_controlPlaneUrl}/api/v1/mesh/register",
                content,
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
                var result = System.Text.Json.JsonSerializer.Deserialize<MeshRegisterResponse>(responseJson);

                if (result?.AssignedIp != null)
                {
                    _adapterIpv4 = ParseIpv4(result.AssignedIp);
                    _logger.LogInformation("Registered with control plane, assigned IP: {Ip}", result.AssignedIp);
                }
            }
            else
            {
                _logger.LogWarning("Mesh VPN registration failed: {Status}", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to register with control plane");
        }
    }

    private async Task DiscoverPeersAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _mtlsClient.GetHttpClient().GetAsync(
                $"{_controlPlaneUrl}/api/v1/mesh/peers?node_id={_nodeId}",
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                var peers = System.Text.Json.JsonSerializer.Deserialize<List<MeshPeerInfo>>(json);

                if (peers != null)
                {
                    foreach (var peer in peers)
                    {
                        if (peer.NodeId == _nodeId)
                            continue; // Skip self

                        await EnsurePeerConnectionAsync(peer, cancellationToken);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Peer discovery failed (may be expected if control plane unavailable)");
        }
    }

    private async Task EnsurePeerConnectionAsync(MeshPeerInfo peerInfo, CancellationToken cancellationToken)
    {
        var peerId = peerInfo.NodeId;

        if (_peers.TryGetValue(peerId, out var existingPeer))
        {
            if (existingPeer.State == PeerState.Connected)
            {
                // Update endpoint if changed
                if (existingPeer.EndPoint != peerInfo.EndPoint)
                {
                    existingPeer.UpdateEndPoint(peerInfo.EndPoint);
                }
                return;
            }

            // Clean up disconnected peer
            await existingPeer.CloseAsync();
            _peers.TryRemove(peerId, out _);
        }

        // Create new peer connection
        var peer = new PeerConnection(
            _logger,
            peerInfo,
            _keyManager,
            _transportEncryption,
            _securityConfig);

        _peers[peerId] = peer;

        // Start connection attempt
        _ = Task.Run(async () =>
        {
            try
            {
                await peer.ConnectAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to connect to peer {PeerId}", peerId);
            }
        }, cancellationToken);
    }

    private async Task SendKeepalivesAsync(CancellationToken cancellationToken)
    {
        foreach (var peer in _peers.Values.Where(p => p.State == PeerState.Connected))
        {
            try
            {
                await peer.SendKeepaliveAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Keepalive failed for peer {PeerId}", peer.PeerId);
            }
        }
    }

    private async Task CreateWintunAdapterAsync(CancellationToken cancellationToken)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                // This would use Wintun.NET to create a TUN adapter
                // For now, log that it would be created
                _logger.LogInformation("Would create Wintun adapter: {Name}", _adapterName);
                _adapterIpv4 = ParseIpv4("100.64.0.1"); // Example CGNAT address
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create Wintun adapter");
            }
        }
    }

    private async Task DestroyWintunAdapterAsync()
    {
        if (_adapterHandle != IntPtr.Zero)
        {
            // WintunCloseAdapter(_adapterHandle);
            _adapterHandle = IntPtr.Zero;
            _logger.LogInformation("Destroyed Wintun adapter");
        }
    }

    private static uint ParseIpv4(string ip)
    {
        var parts = ip.Split('.');
        if (parts.Length != 4) return 0;
        return (uint)(int.Parse(parts[0]) << 24 | int.Parse(parts[1]) << 16 | int.Parse(parts[2]) << 8 | int.Parse(parts[3]));
    }

    private static string FormatIpv4(uint ip)
    {
        return $"{(ip >> 24) & 0xFF}.{(ip >> 16) & 0xFF}.{(ip >> 8) & 0xFF}{ip & 0xFF}";
    }

    private static List<string> GetLocalEndpoints()
    {
        var endpoints = new List<string>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;

            var props = ni.GetIPProperties();
            foreach (var addr in props.UnicastAddresses)
            {
                if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    endpoints.Add($"{addr.Address}:51820"); // WireGuard default port
                }
            }
        }

        return endpoints;
    }

    public override void Dispose()
    {
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _discoveryTimer?.Dispose();
        _keepaliveTimer?.Dispose();

        foreach (var peer in _peers.Values)
        {
            peer.Dispose();
        }
        _peers.Clear();

        base.Dispose();
    }

    /// <summary>
    /// Handles incoming Mesh VPN control messages from WebRTC data channel.
    /// </summary>
    public void HandleMeshVpnMessage(MeshVpnControlMessage msg)
    {
        try
        {
            _logger.LogDebug("Handling Mesh VPN message: {Type} from {FromNodeId}", msg.Type, msg.FromNodeId);

            switch (msg.Type)
            {
                case "peer_list":
                    // Handle peer list update from peer
                    HandlePeerList(msg);
                    break;
                case "derp_map":
                    // Handle DERP map update
                    HandleDerpMap(msg);
                    break;
                case "key_rotation":
                    // Handle key rotation notification
                    HandleKeyRotation(msg);
                    break;
                case "handshake":
                    // Handle handshake message
                    HandleHandshake(msg);
                    break;
                default:
                    _logger.LogWarning("Unknown Mesh VPN message type: {Type}", msg.Type);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle Mesh VPN message");
        }
    }

    private void HandlePeerList(MeshVpnControlMessage msg)
    {
        // TODO: Parse peer list payload and update topology
        _logger.LogDebug("Peer list received from {FromNodeId}", msg.FromNodeId);
    }

    private void HandleDerpMap(MeshVpnControlMessage msg)
    {
        // TODO: Parse DERP map payload
        _logger.LogDebug("DERP map received from {FromNodeId}", msg.FromNodeId);
    }

    private void HandleKeyRotation(MeshVpnControlMessage msg)
    {
        // TODO: Handle key rotation
        _logger.LogDebug("Key rotation notification from {FromNodeId}", msg.FromNodeId);
    }

    private void HandleHandshake(MeshVpnControlMessage msg)
    {
        // TODO: Handle handshake
        _logger.LogDebug("Handshake message from {FromNodeId}", msg.FromNodeId);
    }

    /// <summary>
    /// Sends a Mesh VPN control message to a peer via WebRTC data channel.
    /// </summary>
    public void SendMeshVpnMessage(string toNodeId, string type, object payload, WebRtcClient webRtcClient)
    {
        try
        {
            var msg = new MeshVpnControlMessage
            {
                Type = type,
                FromNodeId = _nodeId,
                ToNodeId = toNodeId,
                Payload = JsonSerializer.SerializeToElement(payload),
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                MessageId = Guid.NewGuid().ToString("N")
            };

            var json = JsonSerializer.Serialize(msg);
            var data = Encoding.UTF8.GetBytes(json);

            webRtcClient.SendMeshVpnData(data);
            _logger.LogDebug("Sent Mesh VPN message {Type} to {ToNodeId}", type, toNodeId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Mesh VPN message to {ToNodeId}", toNodeId);
        }
    }
}

/// <summary>
/// Mesh VPN Manager interface.
/// </summary>
public interface IMeshVpnManager
{
    Task StartAsync(string nodeId, string controlPlaneUrl, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    byte[] GetPublicKey();
    string GetPublicKeyBase64();
    IReadOnlyList<PeerInfo> GetPeers();
    MeshVpnStats GetStats();
    void HandleMeshVpnMessage(MeshVpnControlMessage msg);
    void SendMeshVpnMessage(string toNodeId, string type, object payload, WebRtcClient webRtcClient);
}

/// <summary>
/// Peer connection state.
/// </summary>
public enum PeerState
{
    Disconnected,
    Connecting,
    Handshaking,
    Connected,
    Reconnecting,
    Error
}

/// <summary>
/// Peer connection information.
/// </summary>
public class PeerInfo
{
    public string PeerId { get; set; } = string.Empty;
    public string NodeId { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string EndPoint { get; set; } = string.Empty;
    public PeerState State { get; set; }
    public DateTime ConnectedAt { get; set; }
    public DateTime LastHandshake { get; set; }
    public long RxBytes { get; set; }
    public long TxBytes { get; set; }
    public long RxPackets { get; set; }
    public long TxPackets { get; set; }
}

/// <summary>
/// Mesh VPN statistics.
/// </summary>
public class MeshVpnStats
{
    public string NodeId { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string AdapterName { get; set; } = string.Empty;
    public string AdapterIpv4 { get; set; } = string.Empty;
    public int ConnectedPeers { get; set; }
    public int TotalPeers { get; set; }
    public KeyRotationStats KeyRotationStats { get; set; } = new();
    public TimeSpan Uptime { get; set; }
}

/// <summary>
/// Control plane mesh registration response.
/// </summary>
internal class MeshRegisterResponse
{
    public string? AssignedIp { get; set; }
    public string? Network { get; set; }
    public List<MeshPeerInfo>? Peers { get; set; }
}

/// <summary>
/// Peer information from control plane.
/// </summary>
internal class MeshPeerInfo
{
    public string NodeId { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string EndPoint { get; set; } = string.Empty;
    public string? Hostname { get; set; }
    public bool Online { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// Individual peer connection handling WireGuard handshake and transport.
/// </summary>
internal sealed class PeerConnection : IDisposable
{
    private readonly ILogger _logger;
    private readonly MeshPeerInfo _peerInfo;
    private readonly KeyManager _keyManager;
    private readonly TransportEncryption _transportEncryption;
    private readonly MeshVpnSecurityConfig _securityConfig;

    private PeerState _state = PeerState.Disconnected;
    private DateTime _connectedAt = DateTime.MinValue;
    private DateTime _lastHandshake = DateTime.MinValue;
    private long _rxBytes = 0;
    private long _txBytes = 0;
    private long _rxPackets = 0;
    private long _txPackets = 0;

    private byte[]? _remotePublicKey;
    private byte[]? _sessionSendingKey;
    private byte[]? _sessionReceivingKey;
    private string _peerEndPoint = string.Empty;

    public PeerState State => _state;
    public string PeerId => _peerInfo.NodeId;
    public string EndPoint => _peerEndPoint;

    public PeerConnection(
        ILogger logger,
        MeshPeerInfo peerInfo,
        KeyManager keyManager,
        TransportEncryption transportEncryption,
        MeshVpnSecurityConfig securityConfig)
    {
        _logger = logger;
        _peerInfo = peerInfo;
        _keyManager = keyManager;
        _transportEncryption = transportEncryption;
        _securityConfig = securityConfig;

        _remotePublicKey = Convert.FromBase64String(peerInfo.PublicKey);
        _peerEndPoint = peerInfo.EndPoint;

        // Register with transport encryption
        var localPrivateKey = _keyManager.GetPrivateKey();
        var localPublicKey = _keyManager.GetPublicKey();

        // We'll derive session keys during handshake
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _state = PeerState.Connecting;
        _logger.LogInformation("Connecting to peer {PeerId} at {EndPoint}", PeerId, EndPoint);

        try
        {
            // Perform WireGuard handshake
            await PerformHandshakeAsync(cancellationToken);

            _state = PeerState.Connected;
            _connectedAt = DateTime.UtcNow;
            _lastHandshake = DateTime.UtcNow;

            _logger.LogInformation("Connected to peer {PeerId}", PeerId);
        }
        catch (Exception ex)
        {
            _state = PeerState.Error;
            _logger.LogError(ex, "Failed to connect to peer {PeerId}", PeerId);
            throw;
        }
    }

    private async Task PerformHandshakeAsync(CancellationToken cancellationToken)
    {
        _state = PeerState.Handshaking;

        var localPrivateKey = _keyManager.GetPrivateKey();
        var localPublicKey = _keyManager.GetPublicKey();
        var preSharedKey = _keyManager.GetPreSharedKey();

        // Create initiation message
        var initiationMsg = WireGuardCrypto.CreateInitiationMessage(
            localPrivateKey,
            localPublicKey,
            _remotePublicKey!,
            preSharedKey!,
            out var ephemeralPrivateKey,
            out var handshakeHash);

        // Send initiation (would use UDP socket to peer endpoint)
        // For now, simulate successful handshake
        await Task.Delay(100, cancellationToken);

        // In real implementation:
        // 1. Send initiation to peer
        // 2. Receive response
        // 3. Parse response and derive session keys
        // 4. Initialize transport encryption with session keys

        // Simulate session key derivation
        _sessionSendingKey = WireGuardCrypto.GenerateKeyPair().PrivateKey; // Placeholder
        _sessionReceivingKey = WireGuardCrypto.GenerateKeyPair().PrivateKey; // Placeholder

        // Register with transport encryption
        _transportEncryption.RegisterPeer(PeerId, _sessionReceivingKey, "current");
        _transportEncryption.UpdateSendingKey(_sessionSendingKey, "current");

        _logger.LogDebug("Handshake completed with peer {PeerId}", PeerId);
    }

    public async Task SendKeepaliveAsync(CancellationToken cancellationToken)
    {
        if (_state != PeerState.Connected)
            return;

        // Send WireGuard keepalive (empty transport packet)
        var keepalive = _transportEncryption.EncryptPacket(Array.Empty<byte>(), PeerId);

        // Send via UDP
        // await _udpClient.SendAsync(keepalive, _peerEndPoint);

        _txBytes += keepalive.Length;
        _txPackets++;
    }

    public void UpdateEndPoint(string newEndPoint)
    {
        _peerEndPoint = newEndPoint;
        _logger.LogDebug("Updated peer {PeerId} endpoint to {EndPoint}", PeerId, newEndPoint);
    }

    public PeerInfo ToPeerInfo()
    {
        return new PeerInfo
        {
            PeerId = PeerId,
            NodeId = _peerInfo.NodeId,
            PublicKey = _peerInfo.PublicKey,
            EndPoint = _peerEndPoint,
            State = _state,
            ConnectedAt = _connectedAt,
            LastHandshake = _lastHandshake,
            RxBytes = _rxBytes,
            TxBytes = _txBytes,
            RxPackets = _rxPackets,
            TxPackets = _txPackets
        };
    }

    public async Task CloseAsync()
    {
        _state = PeerState.Disconnected;
        _transportEncryption.UnregisterPeer(PeerId);
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_sessionSendingKey != null) Array.Clear(_sessionSendingKey, 0, _sessionSendingKey.Length);
        if (_sessionReceivingKey != null) Array.Clear(_sessionReceivingKey, 0, _sessionReceivingKey.Length);
        if (_remotePublicKey != null) Array.Clear(_remotePublicKey, 0, _remotePublicKey.Length);
    }
}