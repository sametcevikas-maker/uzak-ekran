using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sodium;
using UzakEkran.Agent.MeshVpn.Crypto;
using UzakEkran.Agent.MeshVpn.Models;
using UzakEkran.Agent.Network;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// Wintun P/Invoke signatures for Windows TUN adapter.
/// </summary>
internal static class WintunNative
{
    public const string LibraryName = "wintun.dll";

    [DllImport(LibraryName, CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr WintunCreateAdapter(
        string adapterName,
        string tunnelType,
        Guid requestedGuid);

    [DllImport(LibraryName, CharSet = CharSet.Unicode, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern bool WintunDeleteAdapter(IntPtr adapter);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr WintunStartSession(
        IntPtr adapter,
        ulong capacity);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern void WintunEndSession(IntPtr session);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr WintunGetReadWaitEvent(IntPtr session);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern bool WintunReceivePacket(
        IntPtr session,
        out IntPtr packetBuffer,
        out uint packetSize);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern void WintunReleaseReceivePacket(IntPtr session);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr WintunAllocateSendPacket(IntPtr session, uint size);

    [DllImport(LibraryName, SetLastError = true, CallingConvention = CallingConvention.StdCall)]
    public static extern void WintunSendPacket(IntPtr session, IntPtr packetBuffer);
}

/// <summary>
/// WireGuard tunnel manager - userspace implementation of WireGuard protocol (Noise_IK).
/// Handles key generation, handshake, transport encryption, and peer management.
/// </summary>
public sealed class WireGuardManager : IDisposable, IAsyncDisposable
{
    private readonly ILogger<WireGuardManager> _logger;
    private readonly MeshVpnConfig _config;
    private readonly NatTraversal _natTraversal;
    private readonly DerpClient _derpClient;
    private readonly MeshTopology _meshTopology;
    private readonly WebRtcClient _webRtcClient;

    // Cryptographic constants (WireGuard spec)
    private const int PrivateKeySize = 32;
    private const int PublicKeySize = 32;
    private const int KeySize = 32;
    private const int NonceSize = 24; // 8 bytes counter + 16 bytes salt (but WireGuard uses 64-bit counter)
    private const int MacSize = 16; // Poly1305 tag
    private const int CookieSize = 16;
    private const int TimestampSize = 12; // TAI64N timestamp

    // WireGuard message types
    private const byte MessageTypeInitiation = 1;
    private const byte MessageTypeResponse = 2;
    private const byte MessageTypeTransport = 3;
    private const byte MessageTypeCookieReply = 4;

    // Protocol constants
    private const uint ProtocolVersion = 1;
    internal const string Construction = "Noise_IKpsk2_25519_ChaChaPoly_BLAKE2s";
    internal const string Identifier = "WireGuard v1 zx2c4 Jason@zx2c4.com";

    // Rekey intervals
    internal const ulong RekeyAfterMessages = 1_000_000_000; // ~2^30 messages
    internal const ulong RekeyAfterTimeSec = 120; // 2 minutes
    private const ulong RejectAfterTimeSec = 180; // 3 minutes
    private const ulong KeepaliveTimeoutSec = 10;

    // Internal state
    private readonly byte[] _privateKey;
    private readonly byte[] _publicKey;
    private readonly ConcurrentDictionary<string, WireGuardPeer> _peers = new();
    private UdpClient? _udpSocket;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private readonly Task _maintenanceTask;
    private readonly object _keyRotationLock = new();
    private volatile bool _disposed;

    // Wintun interface (for Windows TUN)
    private IntPtr _wintunAdapter = IntPtr.Zero;
    private IntPtr _wintunSession = IntPtr.Zero;
    private readonly object _wintunLock = new();

    public event Action<string, byte[]>? PacketReceived; // peerPublicKey, decrypted packet
    public event Action<string>? PeerConnected; // peerPublicKey
    public event Action<string>? PeerDisconnected; // peerPublicKey
    public event Action<MeshVpnStatus>? StatusChanged;

    public WireGuardManager(
        ILogger<WireGuardManager> logger,
        IOptions<MeshVpnConfig> config,
        NatTraversal natTraversal,
        DerpClient derpClient,
        MeshTopology meshTopology,
        WebRtcClient webRtcClient)
    {
        _logger = logger;
        _config = config.Value;
        _natTraversal = natTraversal;
        _derpClient = derpClient;
        _meshTopology = meshTopology;
        _webRtcClient = webRtcClient;

        // Generate or load keys
        (_privateKey, _publicKey) = LoadOrGenerateKeys();

        // Update config with derived public key
        _config.PublicKey = Convert.ToBase64String(_publicKey);

        // Initialize UDP socket for direct P2P
        InitializeUdpSocket();

        // Initialize Wintun adapter
        InitializeWintun();

        // Start background tasks
        _receiveTask = Task.Run(ReceiveLoopAsync, _cts.Token);
        _maintenanceTask = Task.Run(MaintenanceLoopAsync, _cts.Token);

        _logger.LogInformation("WireGuardManager initialized. PublicKey: {PublicKey}",
            Convert.ToBase64String(_publicKey[..Math.Min(8, _publicKey.Length)]) + "...");
    }

    /// <summary>
    /// Gets the local public key (Base64).
    /// </summary>
    public string GetPublicKeyBase64() => Convert.ToBase64String(_publicKey);

    /// <summary>
    /// Gets the local private key (Base64) - for persistence only.
    /// </summary>
    public string GetPrivateKeyBase64() => Convert.ToBase64String(_privateKey);

    /// <summary>
    /// Adds or updates a peer configuration.
    /// </summary>
    public void AddOrUpdatePeer(MeshPeerConfig peerConfig)
    {
        var peerPublicKey = Convert.FromBase64String(peerConfig.PublicKey);
        var peerKey = Convert.ToBase64String(peerPublicKey);

        _peers.AddOrUpdate(peerKey, _ => CreatePeer(peerConfig, peerPublicKey), (_, existing) =>
        {
            existing.UpdateConfig(peerConfig);
            return existing;
        });

        _logger.LogInformation("Added/updated peer: {NodeId} ({PublicKey})",
            peerConfig.NodeId, peerKey[..Math.Min(8, peerKey.Length)] + "...");

        // Initiate handshake if we have an endpoint
        if (!string.IsNullOrEmpty(peerConfig.Endpoint))
        {
            _ = Task.Run(() => InitiateHandshakeAsync(peerKey, peerConfig.Endpoint));
        }
    }

    /// <summary>
    /// Removes a peer.
    /// </summary>
    public void RemovePeer(string peerPublicKeyBase64)
    {
        if (_peers.TryRemove(peerPublicKeyBase64, out var peer))
        {
            peer.Dispose();
            _logger.LogInformation("Removed peer: {PublicKey}", peerPublicKeyBase64[..Math.Min(8, peerPublicKeyBase64.Length)] + "...");
            PeerDisconnected?.Invoke(peerPublicKeyBase64);
        }
    }

    /// <summary>
    /// Sends a packet to a peer (called from TUN interface).
    /// </summary>
    public async Task SendPacketAsync(string peerPublicKeyBase64, byte[] packet)
    {
        if (_peers.TryGetValue(peerPublicKeyBase64, out var peer))
        {
            await peer.SendPacketAsync(packet);
        }
        else
        {
            _logger.LogWarning("Attempted to send packet to unknown peer: {PublicKey}",
                peerPublicKeyBase64[..Math.Min(8, peerPublicKeyBase64.Length)] + "...");
        }
    }

    /// <summary>
    /// Sends a packet via DERP relay.
    /// </summary>
    public async Task SendPacketViaDerpAsync(string peerPublicKeyBase64, byte[] packet)
    {
        if (_peers.TryGetValue(peerPublicKeyBase64, out var peer))
        {
            await peer.SendPacketViaDerpAsync(packet);
        }
    }

    /// <summary>
    /// Gets current status.
    /// </summary>
    public MeshVpnStatus GetStatus()
    {
        var status = new MeshVpnStatus
        {
            IsRunning = !_disposed,
            NodeId = _config.NodeId,
            PublicKey = Convert.ToBase64String(_publicKey),
            MeshIp = _config.NodeIp,
            InterfaceName = _config.InterfaceName,
            DirectPeerCount = _peers.Values.Count(p => p.ConnectionType == "direct"),
            RelayPeerCount = _peers.Values.Count(p => p.ConnectionType == "derp"),
        };

        foreach (var peer in _peers.Values)
        {
            status.Peers.Add(new PeerStatus
            {
                NodeId = peer.NodeId,
                PublicKey = peer.PublicKeyBase64,
                ConnectionType = peer.ConnectionType,
                Endpoint = peer.Endpoint?.ToString() ?? string.Empty,
                LastHandshake = peer.LastHandshakeTime,
                BytesSent = peer.BytesSent,
                BytesReceived = peer.BytesReceived,
                RttMs = peer.RttMs,
                IsOnline = peer.IsOnline
            });
        }

        return status;
    }

    private (byte[] privateKey, byte[] publicKey) LoadOrGenerateKeys()
    {
        var keyPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "UzakEkran", "Data", "wireguard.key");

        if (!string.IsNullOrEmpty(_config.PrivateKey))
        {
            try
            {
                var privateKey = Convert.FromBase64String(_config.PrivateKey);
                if (privateKey.Length == PrivateKeySize)
                {
                    var publicKey = WireGuardCrypto.DerivePublicKey(privateKey);
                    return (privateKey, publicKey);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load private key from config, generating new one");
            }
        }

        if (File.Exists(keyPath))
        {
            try
            {
                var privateKey = Convert.FromBase64String(File.ReadAllText(keyPath).Trim());
                if (privateKey.Length == PrivateKeySize)
                {
                    var publicKey = WireGuardCrypto.DerivePublicKey(privateKey);
                    _logger.LogInformation("Loaded WireGuard keys from {Path}", keyPath);
                    return (privateKey, publicKey);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load keys from {Path}", keyPath);
            }
        }

        // Generate new keys
        var (newPrivateKey, newPublicKey) = WireGuardCrypto.GenerateKeyPair();

        // Persist
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
            File.WriteAllText(keyPath, Convert.ToBase64String(newPrivateKey));
            _logger.LogInformation("Generated and saved new WireGuard keys to {Path}", keyPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist WireGuard keys");
        }

        return (newPrivateKey, newPublicKey);
    }

    private void InitializeUdpSocket()
    {
        try
        {
            _udpSocket = new UdpClient(_config.ListenPort);
            _udpSocket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _logger.LogInformation("UDP socket bound to port {Port}", _config.ListenPort);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to bind UDP socket to port {Port}", _config.ListenPort);
            // Continue without direct UDP - will use DERP only
        }
    }

    private void InitializeWintun()
    {
        try
        {
            // Create Wintun adapter
            var adapterName = _config.InterfaceName;
            var tunnelType = "UzakEkran";

            // Create adapter using P/Invoke
            _wintunAdapter = WintunNative.WintunCreateAdapter(adapterName, tunnelType, Guid.Empty);
            if (_wintunAdapter == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogError("Failed to create Wintun adapter. Error code: {ErrorCode}", error);
                return;
            }

            _logger.LogInformation("Created Wintun adapter: {AdapterName}", adapterName);

            // Start session with ring capacity (64MB for high throughput)
            const ulong ringCapacity = 64UL * 1024 * 1024; // 64 MB
            _wintunSession = WintunNative.WintunStartSession(_wintunAdapter, ringCapacity);
            if (_wintunSession == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                _logger.LogError("Failed to start Wintun session. Error code: {ErrorCode}", error);
                WintunNative.WintunDeleteAdapter(_wintunAdapter);
                _wintunAdapter = IntPtr.Zero;
                return;
            }

            _logger.LogInformation("Started Wintun session with {Capacity} byte ring buffer", ringCapacity);

            // Configure the TUN interface IP address
            ConfigureTunInterface();

            // Start TUN read loop
            _ = Task.Run(TunReadLoopAsync, _cts.Token);

            _logger.LogInformation("Wintun TUN interface initialized successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Wintun adapter");

            // Cleanup on failure
            if (_wintunSession != IntPtr.Zero)
            {
                WintunNative.WintunEndSession(_wintunSession);
                _wintunSession = IntPtr.Zero;
            }
            if (_wintunAdapter != IntPtr.Zero)
            {
                WintunNative.WintunDeleteAdapter(_wintunAdapter);
                _wintunAdapter = IntPtr.Zero;
            }
        }
    }

    private void ConfigureTunInterface()
    {
        try
        {
            var adapterName = _config.InterfaceName;
            var meshIp = _config.NodeIp; // e.g., "10.100.0.1"
            var networkCidr = _config.NetworkCidr; // e.g., "10.100.0.0/16"

            // Use netsh to configure the interface
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = $"interface ip set address name=\"{adapterName}\" static {meshIp} 255.255.0.0",
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                }
            };
            process.Start();
            process.WaitForExit(5000);

            // Set MTU
            process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = $"interface ipv4 set subinterface \"{adapterName}\" mtu={_config.Mtu} store=persistent",
                    Verb = "runas",
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                }
            };
            process.Start();
            process.WaitForExit(5000);

            // Add route for the mesh network
            var networkParts = networkCidr.Split('/');
            if (networkParts.Length == 2)
            {
                var networkIp = networkParts[0];
                var prefixLen = networkParts[1];
                process = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "route.exe",
                        Arguments = $"add {networkIp} mask {PrefixToMask(int.Parse(prefixLen))} {meshIp} metric 1",
                        Verb = "runas",
                        UseShellExecute = true,
                        CreateNoWindow = true,
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                    }
                };
                process.Start();
                process.WaitForExit(5000);
            }

            _logger.LogInformation("Configured TUN interface {AdapterName} with IP {MeshIp}/{PrefixLen}",
                adapterName, meshIp, networkParts[1]);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to configure TUN interface");
        }
    }

    private static string PrefixToMask(int prefixLen)
    {
        if (prefixLen < 0 || prefixLen > 32) return "255.255.255.255";
        var mask = prefixLen == 0 ? 0u : 0xFFFFFFFFu << (32 - prefixLen);
        return $"{((mask >> 24) & 0xFF)}.{((mask >> 16) & 0xFF)}.{((mask >> 8) & 0xFF)}.{(mask & 0xFF)}";
    }

    private async Task TunReadLoopAsync()
    {
        _logger.LogDebug("Starting TUN read loop");

        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                // Get a packet buffer from the Wintun ring
                if (WintunNative.WintunReceivePacket(_wintunSession, out var packetBuffer, out var packetSize))
                {
                    if (packetSize > 0)
                    {
                        // Process the packet - extract destination IP and route to appropriate peer
                        var packet = new byte[packetSize];
                        Marshal.Copy(packetBuffer, packet, 0, (int)packetSize);
                        WintunNative.WintunReleaseReceivePacket(_wintunSession);

                        // Parse IP header to determine destination
                        var destIp = ParseDestinationIp(packet);
                        if (!string.IsNullOrEmpty(destIp))
                        {
                            // Find peer that owns this IP range
                            var peerKey = FindPeerForIp(destIp);
                            if (!string.IsNullOrEmpty(peerKey))
                            {
                                await SendPacketAsync(peerKey, packet);
                            }
                        }
                    }
                }
                else
                {
                    // No packet available, wait for read event
                    var waitEvent = WintunNative.WintunGetReadWaitEvent(_wintunSession);
                    if (waitEvent != IntPtr.Zero)
                    {
                        // Wait with cancellation support
                        try
                        {
                            await Task.Delay(100, _cts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                    else
                    {
                        await Task.Delay(10, _cts.Token);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("TUN read loop cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in TUN read loop");
        }
    }

    private string? ParseDestinationIp(byte[] packet)
    {
        // Minimal IPv4 header parsing
        // Version/IHL (1 byte) + DSCP/ECN (1) + Total Length (2) + ID (2) + Flags/Frag (2) + TTL (1) + Protocol (1) + Checksum (2) + Src IP (4) + Dst IP (4)
        if (packet.Length < 20) return null;

        var version = packet[0] >> 4;
        if (version != 4) return null; // Only IPv4 for now

        var ihl = packet[0] & 0x0F;
        if (ihl < 5) return null;

        // Destination IP is at offset 16 (0-based)
        var dstIp = $"{packet[16]}.{packet[17]}.{packet[18]}.{packet[19]}";
        return dstIp;
    }

    private string? FindPeerForIp(string ip)
    {
        // Parse the IP
        if (!IPAddress.TryParse(ip, out var addr)) return null;
        var ipBytes = addr.GetAddressBytes();
        if (ipBytes.Length != 4) return null;
        var ipInt = BinaryPrimitives.ReadUInt32BigEndian(ipBytes);

        // Find peer whose AllowedIPs contains this IP
        foreach (var peer in _peers.Values)
        {
            foreach (var allowedIp in peer.AllowedIps)
            {
                if (IpInRange(ipInt, allowedIp))
                {
                    return peer.PublicKeyBase64;
                }
            }
        }
        return null;
    }

    private static bool IpInRange(uint ip, string cidr)
    {
        var parts = cidr.Split('/');
        if (parts.Length != 2) return false;

        if (!IPAddress.TryParse(parts[0], out var baseAddr)) return false;
        var baseBytes = baseAddr.GetAddressBytes();
        if (baseBytes.Length != 4) return false;
        var baseIp = BinaryPrimitives.ReadUInt32BigEndian(baseBytes);

        if (!int.TryParse(parts[1], out var prefixLen) || prefixLen < 0 || prefixLen > 32) return false;

        var mask = prefixLen == 0 ? 0u : 0xFFFFFFFFu << (32 - prefixLen);
        return (ip & mask) == (baseIp & mask);
    }

    private WireGuardPeer CreatePeer(MeshPeerConfig config, byte[] publicKey)
    {
        return new WireGuardPeer(
            _logger,
            config,
            publicKey,
            _privateKey,
            _publicKey,
            _udpSocket,
            _derpClient,
            _natTraversal,
            OnPeerPacketReceived,
            OnPeerHandshakeComplete,
            OnPeerDisconnected);
    }

    private void OnPeerPacketReceived(string peerPublicKey, byte[] packet)
    {
        PacketReceived?.Invoke(peerPublicKey, packet);
    }

    private void OnPeerHandshakeComplete(string peerPublicKey)
    {
        PeerConnected?.Invoke(peerPublicKey);
        NotifyStatusChanged();
    }

    private void OnPeerDisconnected(string peerPublicKey)
    {
        PeerDisconnected?.Invoke(peerPublicKey);
        NotifyStatusChanged();
    }

    internal async Task InitiateHandshakeAsync(string peerPublicKey, string endpoint)
    {
        if (_peers.TryGetValue(peerPublicKey, out var peer))
        {
            await peer.InitiateHandshakeAsync(endpoint);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        if (_udpSocket == null)
        {
            _logger.LogWarning("No UDP socket, skipping direct receive loop");
            return;
        }

        var buffer = new byte[2048];
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                var result = await _udpSocket.ReceiveAsync(_cts.Token);
                var remoteEp = result.RemoteEndPoint;
                var data = result.Buffer;

                if (data.Length < 1) continue;

                // Parse message type
                var msgType = data[0];

                switch (msgType)
                {
                    case MessageTypeInitiation:
                        await HandleInitiationAsync(remoteEp, data);
                        break;
                    case MessageTypeResponse:
                        await HandleResponseAsync(remoteEp, data);
                        break;
                    case MessageTypeTransport:
                        await HandleTransportAsync(remoteEp, data);
                        break;
                    case MessageTypeCookieReply:
                        await HandleCookieReplyAsync(remoteEp, data);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // ICMP port unreachable - ignore
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in UDP receive loop");
                await Task.Delay(100, _cts.Token);
            }
        }
    }

    private async Task HandleInitiationAsync(EndPoint remoteEp, byte[] data)
    {
        // Parse initiation message and find matching peer by static public key
        // For now, log and respond with cookie if under load
        _logger.LogDebug("Received handshake initiation from {RemoteEp}", remoteEp);
    }

    private async Task HandleResponseAsync(EndPoint remoteEp, byte[] data)
    {
        // Find peer by sender index and process response
        _logger.LogDebug("Received handshake response from {RemoteEp}", remoteEp);
    }

    private async Task HandleTransportAsync(EndPoint remoteEp, byte[] data)
    {
        // Find peer by receiver index, decrypt and process
        if (data.Length < 1 + 4 + 8 + MacSize) return; // type + receiver_idx + counter + auth_tag

        var receiverIdx = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1, 4));
        // Look up peer by receiver index (simplified - in reality we'd maintain a map)
        _logger.LogDebug("Received transport packet from {RemoteEp}, receiver_idx={Idx}", remoteEp, receiverIdx);
    }

    private async Task HandleCookieReplyAsync(EndPoint remoteEp, byte[] data)
    {
        _logger.LogDebug("Received cookie reply from {RemoteEp}", remoteEp);
    }

    private async Task MaintenanceLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), _cts.Token);

                // Rekey check
                foreach (var peer in _peers.Values)
                {
                    peer.CheckRekey();
                }

                // Cleanup stale peers
                var stalePeers = _peers
                    .Where(p => !p.Value.IsOnline && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - p.Value.LastHandshakeTime > 60000)
                    .Select(p => p.Key)
                    .ToList();

                foreach (var key in stalePeers)
                {
                    if (_peers.TryRemove(key, out var peer))
                    {
                        peer.Dispose();
                        _logger.LogInformation("Removed stale peer: {PublicKey}", key[..Math.Min(8, key.Length)] + "...");
                        PeerDisconnected?.Invoke(key);
                    }
                }

                NotifyStatusChanged();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in maintenance loop");
            }
        }
    }

    private void NotifyStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(GetStatus());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error notifying status changed");
        }
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();

        try
        {
            await Task.WhenAll(
                Task.WhenAny(_receiveTask, Task.Delay(2000)),
                Task.WhenAny(_maintenanceTask, Task.Delay(2000)));
        }
        catch { }

        foreach (var peer in _peers.Values)
        {
            peer.Dispose();
        }
        _peers.Clear();

        _udpSocket?.Close();
        _udpSocket?.Dispose();

        if (_wintunSession != IntPtr.Zero)
        {
            WintunNative.WintunEndSession(_wintunSession);
            _wintunSession = IntPtr.Zero;
        }
        if (_wintunAdapter != IntPtr.Zero)
        {
            WintunNative.WintunDeleteAdapter(_wintunAdapter);
            _wintunAdapter = IntPtr.Zero;
        }

        _cts.Dispose();
    }
}

/// <summary>
/// Individual WireGuard peer state machine.
/// Implements Noise_IK handshake and transport encryption.
/// </summary>
internal sealed class WireGuardPeer : IDisposable
{
    private readonly ILogger _logger;
    private readonly MeshPeerConfig _config;
    private readonly byte[] _remotePublicKey;
    private readonly byte[] _localPrivateKey;
    private readonly byte[] _localPublicKey;
    private UdpClient? _udpSocket;
    private readonly DerpClient _derpClient;
    private readonly NatTraversal _natTraversal;
    private readonly Action<string, byte[]> _onPacketReceived;
    private readonly Action<string> _onHandshakeComplete;
    private readonly Action<string> _onDisconnected;

    // Handshake state
    private readonly object _handshakeLock = new();
    private HandshakeState? _handshakeState;
    private TransportState? _transportState;
    private DateTime _lastHandshakeAttempt = DateTime.MinValue;
    private int _handshakeRetries = 0;
    private const int MaxHandshakeRetries = 3;

    // Transport state
    private ulong _sendCounter = 0;
    private ulong _receiveCounter = 0;
    private readonly object _counterLock = new();

    // Peer info
    public string NodeId => _config.NodeId;
    public string PublicKeyBase64 => Convert.ToBase64String(_remotePublicKey);
    public string ConnectionType { get; private set; } = "unknown";
    public IPEndPoint? Endpoint { get; private set; }
    public long LastHandshakeTime { get; private set; }
    public long BytesSent { get; private set; }
    public long BytesReceived { get; private set; }
    public int RttMs { get; private set; }
    public bool IsOnline => _transportState != null && (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - LastHandshakeTime) < 180000;

    public IReadOnlyList<string> AllowedIps => _config.AllowedIps;

    // Receiver index (assigned by remote)
    private uint _receiverIndex;
    private uint _senderIndex;

    public WireGuardPeer(
        ILogger logger,
        MeshPeerConfig config,
        byte[] remotePublicKey,
        byte[] localPrivateKey,
        byte[] localPublicKey,
        UdpClient? udpSocket,
        DerpClient derpClient,
        NatTraversal natTraversal,
        Action<string, byte[]> onPacketReceived,
        Action<string> onHandshakeComplete,
        Action<string> onDisconnected)
    {
        _logger = logger;
        _config = config;
        _remotePublicKey = remotePublicKey;
        _localPrivateKey = localPrivateKey;
        _localPublicKey = localPublicKey;
        _udpSocket = udpSocket;
        _derpClient = derpClient;
        _natTraversal = natTraversal;
        _onPacketReceived = onPacketReceived;
        _onHandshakeComplete = onHandshakeComplete;
        _onDisconnected = onDisconnected;

        // Generate sender index (random)
        _senderIndex = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
    }

    public void UpdateConfig(MeshPeerConfig config)
    {
        lock (_handshakeLock)
        {
            _config.AllowedIps = config.AllowedIps;
            _config.Endpoint = config.Endpoint;
            _config.PersistentKeepalive = config.PersistentKeepalive;
            _config.Tags = config.Tags;
        }
    }

    public async Task InitiateHandshakeAsync(string endpoint)
    {
        lock (_handshakeLock)
        {
            if (_handshakeState != null && _handshakeState.IsInProgress)
            {
                return; // Already in progress
            }

            if (!IPEndPoint.TryParse(endpoint, out var ep))
            {
                _logger.LogWarning("Invalid endpoint: {Endpoint}", endpoint);
                return;
            }

            Endpoint = ep;
            _handshakeState = new HandshakeState(true, _localPrivateKey, _remotePublicKey, _senderIndex);
            _lastHandshakeAttempt = DateTime.UtcNow;
            _handshakeRetries = 0;
        }

        await SendHandshakeInitiationAsync();
    }

    public async Task SendPacketAsync(byte[] packet)
    {
        TransportState? transport;
        lock (_handshakeLock)
        {
            transport = _transportState;
        }

        if (transport == null)
        {
            _logger.LogDebug("No transport state for peer {NodeId}, queuing or dropping", NodeId);
            return;
        }

        // Encrypt packet
        var encrypted = EncryptTransportPacket(transport, packet);

        // Send via direct UDP or DERP
        if (ConnectionType == "direct" && Endpoint != null && _udpSocket != null)
        {
            await _udpSocket.SendAsync(encrypted, encrypted.Length, Endpoint);
        }
        else if (ConnectionType == "derp")
        {
            await _derpClient.SendAsync(PublicKeyBase64, encrypted);
        }

        BytesSent += encrypted.Length;
    }

    public async Task SendPacketViaDerpAsync(byte[] packet)
    {
        TransportState? transport;
        lock (_handshakeLock)
        {
            transport = _transportState;
        }

        if (transport == null) return;

        var encrypted = EncryptTransportPacket(transport, packet);
        await _derpClient.SendAsync(PublicKeyBase64, encrypted);
        BytesSent += encrypted.Length;
    }

    private async Task SendHandshakeInitiationAsync()
    {
        HandshakeState? state;
        lock (_handshakeLock)
        {
            state = _handshakeState;
        }

        if (state == null) return;

        // Build initiation message (Noise_IK)
        var msg = BuildInitiationMessage(state);

        if (Endpoint != null && _udpSocket != null)
        {
            await _udpSocket.SendAsync(msg, msg.Length, Endpoint);
            ConnectionType = "direct";
        }
        else
        {
            // Send via DERP
            await _derpClient.SendAsync(PublicKeyBase64, msg);
            ConnectionType = "derp";
        }

        _logger.LogDebug("Sent handshake initiation to {NodeId} via {Type}", NodeId, ConnectionType);
    }

    private byte[] BuildInitiationMessage(HandshakeState state)
    {
        // WireGuard Initiation Message Structure:
        // type (1) + reserved (3) + sender_index (4) + unencrypted_ephemeral (32) +
        // encrypted_static (32+16) + encrypted_timestamp (12+16) + mac1 (16) + mac2 (16)
        // Total: 1+3+4+32+48+28+16+16 = 148 bytes

        var msg = new byte[148];
        var offset = 0;

        msg[offset++] = 1; // MessageTypeInitiation
        offset += 3; // reserved
        BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(offset, 4), _senderIndex);
        offset += 4;

        // Ephemeral public key (unencrypted)
        state.EphemeralPublicKey.CopyTo(msg, offset);
        offset += 32;

        // Encrypted static (our static public key)
        // Encrypted with: key = KDF(ck, e_priv * rs_pub), nonce = 0
        var encryptedStatic = EncryptStatic(state);
        encryptedStatic.CopyTo(msg, offset);
        offset += encryptedStatic.Length; // 48

        // Encrypted timestamp
        var encryptedTimestamp = EncryptTimestamp(state);
        encryptedTimestamp.CopyTo(msg, offset);
        offset += encryptedTimestamp.Length; // 28

        // MAC1 = MAC(key=hash(label||"mac1"), data=msg[0..offset])
        var mac1 = ComputeMac1(msg.AsSpan(0, offset));
        mac1.CopyTo(msg, offset);
        offset += 16;

        // MAC2 = MAC(key=hash(label||"mac2"), data=msg[0..offset]) - for cookie reply
        var mac2 = ComputeMac2(msg.AsSpan(0, offset));
        mac2.CopyTo(msg, offset);

        return msg;
    }

    private byte[] EncryptStatic(HandshakeState state)
    {
        // Derive key from chaining key and DH(e_priv, rs_pub)
        var dh = ScalarMult(state.EphemeralPrivateKey, _remotePublicKey);
        var key = Blake2s.DeriveKey(state.ChainingKey, dh);
        state.ChainingKey = Blake2s.HashWithChainingKey(state.ChainingKey, dh);

        // Encrypt static public key with ChaCha20-Poly1305
        var nonce = new byte[12]; // 64-bit counter = 0
        var aad = state.Hash; // Hash of all previous handshake data
        var plaintext = _localPublicKey;

        var ciphertext = new byte[plaintext.Length + 16];
        ChaChaPoly.Encrypt(ciphertext, plaintext, nonce, aad, key);

        // Update hash
        state.Hash = Blake2s.Hash(state.Hash, ciphertext);

        return ciphertext;
    }

    private byte[] EncryptTimestamp(HandshakeState state)
    {
        // Derive key
        var key = Blake2s.DeriveKey(state.ChainingKey, new byte[32]); // No DH for timestamp
        state.ChainingKey = Blake2s.HashWithChainingKey(state.ChainingKey, new byte[32]);

        // TAI64N timestamp
        var timestamp = GetTai64nTimestamp();
        var nonce = new byte[12];
        var aad = state.Hash;

        var ciphertext = new byte[timestamp.Length + 16];
        ChaChaPoly.Encrypt(ciphertext, timestamp, nonce, aad, key);

        state.Hash = Blake2s.Hash(state.Hash, ciphertext);

        return ciphertext;
    }

    private byte[] ComputeMac1(ReadOnlySpan<byte> data)
    {
        // MAC1 key = BLAKE2s("mac1" || label, peer_public_key)
        var label = Encoding.ASCII.GetBytes(WireGuardManager.Construction);
        var macKey = Blake2s.MacKey("mac1", label, _remotePublicKey);
        return Blake2s.Mac(data, macKey);
    }

    private byte[] ComputeMac2(ReadOnlySpan<byte> data)
    {
        var label = Encoding.ASCII.GetBytes(WireGuardManager.Construction);
        var macKey = Blake2s.MacKey("mac2", label, _remotePublicKey);
        return Blake2s.Mac(data, macKey);
    }

    private byte[] EncryptTransportPacket(TransportState state, ReadOnlySpan<byte> plaintext)
    {
        lock (_counterLock)
        {
            var counter = _sendCounter++;
            if (counter >= WireGuardManager.RekeyAfterMessages)
            {
                // Trigger rekey
                _logger.LogDebug("Send counter threshold reached, triggering rekey for {NodeId}", NodeId);
                // In practice, initiate new handshake
            }

            // WireGuard transport header: type(1) + receiver_idx(4) + counter(8) = 13 bytes
            var header = new byte[13];
            header[0] = 3; // MessageTypeTransport
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1, 4), _receiverIndex);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(5, 8), counter);

            // Encrypt with ChaCha20-Poly1305
            var nonce = new byte[12];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4, 8), counter);
            // First 4 bytes of nonce are zero (salt)

            var ciphertext = new byte[header.Length + plaintext.Length + 16];
            header.CopyTo(ciphertext, 0);

            var encryptedPayload = ciphertext.AsSpan(header.Length);
            ChaChaPoly.Encrypt(encryptedPayload, plaintext, nonce, header, state.SendKey);

            return ciphertext;
        }
    }

    private void DecryptTransportPacket(TransportState state, ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 13 + 16) return; // header + auth_tag

        var receiverIdx = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(1, 4));
        var counter = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(5, 8));

        // Verify receiver index matches our sender index
        if (receiverIdx != _senderIndex)
        {
            _logger.LogDebug("Receiver index mismatch: expected {Expected}, got {Actual}", _senderIndex, receiverIdx);
            return;
        }

        // Replay protection
        lock (_counterLock)
        {
            if (counter < _receiveCounter)
            {
                _logger.LogDebug("Replay detected: counter {Counter} < {ReceiveCounter}", counter, _receiveCounter);
                return;
            }
            // In production, use a bitmap for out-of-order detection
            _receiveCounter = counter + 1;
        }

        var header = packet.Slice(0, 13);
        var ciphertext = packet.Slice(13);

        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4, 8), counter);

        var plaintext = new byte[ciphertext.Length - 16];
        try
        {
            ChaChaPoly.Decrypt(plaintext, ciphertext, nonce, header, state.ReceiveKey);
            BytesReceived += plaintext.Length;
            _onPacketReceived(PublicKeyBase64, plaintext);
        }
        catch (CryptographicException)
        {
            _logger.LogWarning("Failed to decrypt transport packet from {NodeId}", NodeId);
        }
    }

    public void CheckRekey()
    {
        lock (_handshakeLock)
        {
            if (_transportState != null)
            {
                var timeSinceHandshake = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (LastHandshakeTime / 1000);
                if (timeSinceHandshake > (long)WireGuardManager.RekeyAfterTimeSec)
                {
                    _logger.LogDebug("Rekey timeout for {NodeId}, initiating new handshake", NodeId);
                    if (!string.IsNullOrEmpty(_config.Endpoint))
                    {
                        _ = Task.Run(() => InitiateHandshakeAsync(_config.Endpoint!));
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        _handshakeState = null;
        _transportState = null;
    }

    // Cryptographic helpers
    private static byte[] ScalarMult(byte[] privateKey, byte[] publicKey)
    {
        return WireGuardCrypto.X25519(privateKey, publicKey);
    }

    private static byte[] GetTai64nTimestamp()
    {
        // TAI64N: 8 bytes TAI seconds + 4 bytes nanoseconds
        var taiOffset = 4611686018427387914UL; // 2^62 + 10
        var utcNow = DateTimeOffset.UtcNow;
        var taiSeconds = (ulong)utcNow.ToUnixTimeSeconds() + taiOffset;
        var nanoseconds = (uint)(utcNow.Nanosecond);

        var result = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(0, 8), taiSeconds);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8, 4), nanoseconds);
        return result;
    }

    // Inner state classes
    private class HandshakeState
    {
        public bool IsInProgress { get; }
        public bool IsInitiator { get; }
        public byte[] EphemeralPrivateKey { get; private set; }
        public byte[] EphemeralPublicKey { get; private set; }
        public byte[] ChainingKey { get; set; }
        public byte[] Hash { get; set; }

        public HandshakeState(bool isInitiator, byte[] localPrivateKey, byte[] remotePublicKey, uint senderIndex)
        {
            IsInitiator = isInitiator;
            IsInProgress = true;

            // Generate ephemeral keypair
            EphemeralPrivateKey = new byte[32];
            EphemeralPublicKey = new byte[32];
            // Generate random private key
            RandomNumberGenerator.Fill(EphemeralPrivateKey);
            // Clamp the private key for X25519
            EphemeralPrivateKey[0] &= 248;
            EphemeralPrivateKey[31] &= 127;
            EphemeralPrivateKey[31] |= 64;
            // Derive public key from private key
            EphemeralPublicKey = WireGuardCrypto.DerivePublicKey(EphemeralPrivateKey);

            // Initialize handshake hash per Noise_IK spec
            var constructionBytes = Encoding.ASCII.GetBytes("Noise_IKpsk2_25519_ChaChaPoly_BLAKE2s");
            var identifierBytes = Encoding.ASCII.GetBytes("WireGuard v1 zx2c4 Jason@zx2c4.com");
            Hash = WireGuardCrypto.Blake2s(constructionBytes);
            Hash = WireGuardCrypto.Blake2s(Hash.Concat(identifierBytes).ToArray());
            Hash = WireGuardCrypto.Blake2s(Hash.Concat(remotePublicKey).ToArray()); // rs

            // Chaining key starts as hash
            ChainingKey = new byte[32];
            Hash.CopyTo(ChainingKey, 0);

            // Mix in initiator's ephemeral
            Hash = WireGuardCrypto.Blake2s(Hash.Concat(EphemeralPublicKey).ToArray());
        }
    }

    private class TransportState
    {
        public byte[] SendKey { get; }
        public byte[] ReceiveKey { get; }

        public TransportState(byte[] sendKey, byte[] receiveKey)
        {
            SendKey = sendKey;
            ReceiveKey = receiveKey;
        }
    }
}

/// <summary>
/// BLAKE2s helpers for WireGuard.
/// </summary>
internal static class Blake2s
{
    public const int HashSize = 32;
    public const int KeySize = 32;

    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        return WireGuardCrypto.Blake2s(data);
    }

    public static byte[] Hash(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        return WireGuardCrypto.Blake2sMac(key, data);
    }

    public static byte[] HashWithChainingKey(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> input)
    {
        // HKDF-style: BLAKE2s(key=chainingKey, data=input)
        return WireGuardCrypto.Blake2sMac(chainingKey, input);
    }

    public static byte[] DeriveKey(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> input)
    {
        // k = BLAKE2s(chainingKey, input) - first 32 bytes
        return HashWithChainingKey(chainingKey, input);
    }

    public static byte[] MacKey(string label, ReadOnlySpan<byte> construction, ReadOnlySpan<byte> publicKey)
    {
        // MAC key = BLAKE2s(label || construction, publicKey)
        var data = new byte[label.Length + construction.Length];
        Encoding.ASCII.GetBytes(label).CopyTo(data, 0);
        construction.CopyTo(data.AsSpan(label.Length));
        return Hash(data, publicKey);
    }

    public static byte[] Mac(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key)
    {
        // BLAKE2s-128 for MAC (16 bytes)
        return WireGuardCrypto.Blake2sMac(key, data, 16);
    }
}

/// <summary>
/// ChaCha20-Poly1305 AEAD encryption.
/// </summary>
internal static class ChaChaPoly
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static void Encrypt(Span<byte> ciphertext, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> key)
    {
        var tag = new byte[TagSize];
        // ciphertext layout: [plaintext][tag]
        var ctPlaintext = ciphertext[..plaintext.Length];
        var ctTag = ciphertext[plaintext.Length..];

        plaintext.CopyTo(ctPlaintext);
        var encrypted = WireGuardCrypto.Encrypt(key, nonce, plaintext, aad);
        encrypted[..plaintext.Length].CopyTo(ctPlaintext);
        encrypted[plaintext.Length..].CopyTo(ctTag);
    }

    public static void Decrypt(Span<byte> plaintext, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> key)
    {
        var tag = ciphertext[^TagSize..];
        var ctPlaintext = ciphertext[..^TagSize];

        var ciphertextWithTag = new byte[ctPlaintext.Length + tag.Length];
        ctPlaintext.CopyTo(ciphertextWithTag);
        tag.CopyTo(ciphertextWithTag.AsSpan(ctPlaintext.Length));

        var decrypted = WireGuardCrypto.Decrypt(key, nonce, ciphertextWithTag, aad);
        decrypted.CopyTo(plaintext);
    }
}