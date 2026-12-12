using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.MeshVpn.Models;

/// <summary>
/// Mesh VPN configuration settings.
/// </summary>
public class MeshVpnConfig
{
    /// <summary>
    /// Whether Mesh VPN is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Unique node identifier.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Control plane URL for peer discovery and coordination.
    /// </summary>
    public string ControlPlaneUrl { get; set; } = string.Empty;

    /// <summary>
    /// Virtual network interface name (e.g., "uzek0").
    /// </summary>
    public string InterfaceName { get; set; } = "uzek0";

    /// <summary>
    /// UDP listen port for WireGuard (default: 51820).
    /// </summary>
    public int ListenPort { get; set; } = 51820;

    /// <summary>
    /// Private key (Base64, 32 bytes). Auto-generated if empty.
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// Public key (Base64, 32 bytes). Derived from PrivateKey.
    /// </summary>
    [JsonIgnore]
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Mesh network CIDR (e.g., "10.100.0.0/16").
    /// </summary>
    public string NetworkCidr { get; set; } = "10.100.0.0/16";

    /// <summary>
    /// This node's assigned IP in the mesh (e.g., "10.100.1.1").
    /// Assigned by control plane if empty.
    /// </summary>
    public string NodeIp { get; set; } = string.Empty;

    /// <summary>
    /// MTU for the virtual interface (default: 1420 for WireGuard overhead).
    /// </summary>
    public int Mtu { get; set; } = 1420;

    /// <summary>
    /// Persistent keepalive interval in seconds (default: 25).
    /// </summary>
    public int KeepaliveIntervalSec { get; set; } = 25;

    /// <summary>
    /// Handshake timeout in seconds (default: 5).
    /// </summary>
    public int HandshakeTimeoutSec { get; set; } = 5;

    /// <summary>
    /// Session key rekey interval in seconds (default: 120).
    /// </summary>
    public int RekeyIntervalSec { get; set; } = 120;

    /// <summary>
    /// DERP relay configuration.
    /// </summary>
    public DerpConfig Derp { get; set; } = new();

    /// <summary>
    /// NAT traversal configuration.
    /// </summary>
    public NatTraversalConfig NatTraversal { get; set; } = new();

    /// <summary>
    /// Security configuration.
    /// </summary>
    public SecurityConfig Security { get; set; } = new();

    /// <summary>
    /// Control plane sync interval in seconds.
    /// </summary>
    public int ControlPlaneSyncIntervalSec { get; set; } = 30;

    /// <summary>
    /// Subnet router configuration (Phase 5.6).
    /// </summary>
    public SubnetRouterConfig SubnetRouter { get; set; } = new();

    /// <summary>
    /// Exit node configuration (Phase 5.7).
    /// </summary>
    public ExitNodeConfig ExitNode { get; set; } = new();
}

/// <summary>
/// Subnet router configuration - allows this node to advertise and route local LAN subnets.
/// </summary>
public class SubnetRouterConfig
{
    /// <summary>
    /// Enable subnet router functionality.
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// List of local subnets to advertise (e.g., ["192.168.1.0/24", "10.0.0.0/8"]).
    /// </summary>
    public List<string> AdvertisedSubnets { get; set; } = new();

    /// <summary>
    /// Auto-detect local subnets from network interfaces.
    /// </summary>
    public bool AutoDetectSubnets { get; set; } = true;

    /// <summary>
    /// Whether to NAT traffic from mesh to local LAN.
    /// </summary>
    public bool EnableNat { get; set; } = true;

    /// <summary>
    /// Metric for subnet routes (lower = higher priority).
    /// </summary>
    public int RouteMetric { get; set; } = 100;
}

/// <summary>
/// Exit node configuration - routes all mesh traffic through this node's internet connection.
/// </summary>
public class ExitNodeConfig
{
    /// <summary>
    /// Enable exit node functionality.
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// Allow this node to be used as an exit node by other peers.
    /// </summary>
    public bool AllowAsExitNode { get; set; } = false;

    /// <summary>
    /// Whether this node should route its traffic through another exit node.
    /// </summary>
    public bool UseExitNode { get; set; } = false;

    /// <summary>
    /// Exit node peer ID to use (if UseExitNode is true).
    /// </summary>
    public string? ExitNodePeerId { get; set; }
}

/// <summary>
/// DERP relay configuration.
/// </summary>
public class DerpConfig
{
    /// <summary>
    /// Enable DERP relay fallback.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Prefer direct P2P over DERP when possible.
    /// </summary>
    public bool PreferDirect { get; set; } = true;

    /// <summary>
    /// DERP server list.
    /// </summary>
    public List<DerpServer> Servers { get; set; } = new();

    /// <summary>
    /// DERP server public keys for pinning (Base64).
    /// </summary>
    public List<string> ServerPublicKeys { get; set; } = new();

    /// <summary>
    /// Prefer DERP over direct connection.
    /// </summary>
    public bool PreferDerp { get; set; } = false;

    /// <summary>
    /// DERP connection timeout in seconds.
    /// </summary>
    public int ConnectionTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Maximum DERP message size in bytes.
    /// </summary>
    public int MaxMessageSize { get; set; } = 1048576;

    /// <summary>
    /// Encrypt DERP traffic with WireGuard keys (end-to-end).
    /// </summary>
    public bool EncryptTraffic { get; set; } = true;

    /// <summary>
    /// DERP homing region (closest region to this node).
    /// </summary>
    public string HomeRegion { get; set; } = string.Empty;

    /// <summary>
    /// STUN servers for endpoint discovery (used by NAT traversal).
    /// </summary>
    public List<string> StunServers { get; set; } = new()
    {
        "stun:stun.l.google.com:19302",
        "stun:stun1.l.google.com:19302"
    };

    /// <summary>
    /// DERP connection timeout in milliseconds.
    /// </summary>
    public int ConnectTimeoutMs { get; set; } = 5000;

    /// <summary>
    /// DERP health check interval in seconds.
    /// </summary>
    public int HealthCheckIntervalSec { get; set; } = 60;

    /// <summary>
    /// Enable strict certificate validation with pinning.
    /// </summary>
    public bool StrictCertificateValidation { get; set; } = false;
}

/// <summary>
/// DERP server definition.
/// </summary>
public class DerpServer
{
    /// <summary>
    /// Geographic region (e.g., "us-east", "eu-west", "ap-southeast").
    /// </summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>
    /// Server hostname.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Server port (default: 443 for WSS).
    /// </summary>
    public int Port { get; set; } = 443;

    /// <summary>
    /// Server public key for mTLS verification (Base64, 32 bytes).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Whether this server supports IPv6.
    /// </summary>
    public bool Ipv6 { get; set; } = false;

    /// <summary>
    /// Preferred protocol: "wss" (WebSocket Secure) or "h2" (HTTP/2).
    /// </summary>
    public string Protocol { get; set; } = "wss";

    /// <summary>
    /// Server weight for load balancing (higher = more preferred).
    /// </summary>
    public int Weight { get; set; } = 100;
}

/// <summary>
/// NAT traversal configuration.
/// </summary>
public class NatTraversalConfig
{
    /// <summary>
    /// Enable NAT traversal (STUN/ICE/UPnP).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// ICE candidate gathering timeout in milliseconds.
    /// </summary>
    public int IceTimeoutMs { get; set; } = 10000;

    /// <summary>
    /// Enable UPnP/NAT-PMP for port mapping.
    /// </summary>
    public bool EnableUpnp { get; set; } = true;

    /// <summary>
    /// UPnP port mapping lease duration in seconds.
    /// </summary>
    public int UpnpLeaseDurationSec { get; set; } = 3600;

    /// <summary>
    /// Hole punching timeout in milliseconds.
    /// </summary>
    public int HolePunchTimeoutMs { get; set; } = 5000;

    /// <summary>
    /// Maximum ICE candidates to gather.
    /// </summary>
    public int MaxIceCandidates { get; set; } = 20;

    /// <summary>
    /// Enable aggressive nomination (faster connection).
    /// </summary>
    public bool AggressiveNomination { get; set; } = true;

    /// <summary>
    /// STUN servers for endpoint discovery.
    /// </summary>
    public List<string> StunServers { get; set; } = new()
    {
        "stun:stun.l.google.com:19302",
        "stun:stun1.l.google.com:19302"
    };
}

/// <summary>
/// Mesh peer configuration (from control plane).
/// </summary>
public class MeshPeerConfig
{
    /// <summary>
    /// Peer node ID.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Peer public key (Base64, 32 bytes).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Peer allowed IPs (CIDR list).
    /// </summary>
    public List<string> AllowedIps { get; set; } = new();

    /// <summary>
    /// Peer endpoint (IP:port) if known.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Persistent keepalive interval for this peer (seconds).
    /// </summary>
    public int? PersistentKeepalive { get; set; }

    /// <summary>
    /// Peer tags for ACL matching.
    /// </summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>
    /// Whether this peer is online (from control plane).
    /// </summary>
    public bool IsOnline { get; set; }

    /// <summary>
    /// Last seen timestamp (Unix ms).
    /// </summary>
    public long LastSeen { get; set; }

    /// <summary>
    /// DERP region this peer prefers.
    /// </summary>
    public string? DerpRegion { get; set; }

    /// <summary>
    /// Peer's DERP node ID for relay routing.
    /// </summary>
    public string? DerpNodeId { get; set; }
}

/// <summary>
/// DERP map from control plane.
/// </summary>
public class DerpMap
{
    /// <summary>
    /// Map version for cache invalidation.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// DERP servers indexed by region.
    /// </summary>
    public Dictionary<string, List<DerpServer>> Regions { get; set; } = new();

    /// <summary>
    /// Default region for this node.
    /// </summary>
    public string DefaultRegion { get; set; } = string.Empty;

    /// <summary>
    /// Node's home DERP server.
    /// </summary>
    public string? HomeDerpNodeId { get; set; }
}

/// <summary>
/// Mesh VPN runtime status.
/// </summary>
public class MeshVpnStatus
{
    /// <summary>
    /// Whether Mesh VPN is running.
    /// </summary>
    public bool IsRunning { get; set; }

    /// <summary>
    /// Local node ID.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Local public key.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Assigned mesh IP.
    /// </summary>
    public string MeshIp { get; set; } = string.Empty;

    /// <summary>
    /// Virtual interface name.
    /// </summary>
    public string InterfaceName { get; set; } = string.Empty;

    /// <summary>
    /// Number of connected peers (direct).
    /// </summary>
    public int DirectPeerCount { get; set; }

    /// <summary>
    /// Number of peers via DERP relay.
    /// </summary>
    public int RelayPeerCount { get; set; }

    /// <summary>
    /// Total bytes sent.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Total bytes received.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Last handshake time (Unix ms).
    /// </summary>
    public long LastHandshake { get; set; }

    /// <summary>
    /// Active DERP server.
    /// </summary>
    public string? ActiveDerpServer { get; set; }

    /// <summary>
    /// Connected peers detail.
    /// </summary>
    public List<PeerStatus> Peers { get; set; } = new();
}

/// <summary>
/// Individual peer connection status.
/// </summary>
public class PeerStatus
{
    /// <summary>
    /// Peer node ID.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Peer public key.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Connection type: "direct" or "derp".
    /// </summary>
    public string ConnectionType { get; set; } = string.Empty;

    /// <summary>
    /// Remote endpoint (IP:port).
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Last handshake time (Unix ms).
    /// </summary>
    public long LastHandshake { get; set; }

    /// <summary>
    /// Bytes sent to this peer.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Bytes received from this peer.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Current RTT in milliseconds.
    /// </summary>
    public int RttMs { get; set; }

    /// <summary>
    /// Whether peer is currently reachable.
    /// </summary>
    public bool IsOnline { get; set; }
}

/// <summary>
/// Security configuration for Mesh VPN.
/// </summary>
public class SecurityConfig
{
    /// <summary>
    /// WireGuard private key (Base64, 32 bytes).
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// WireGuard public key (Base64, 32 bytes).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Pre-shared key for additional security (Base64, 32 bytes).
    /// </summary>
    public string PreSharedKey { get; set; } = string.Empty;

    /// <summary>
    /// Key rotation interval in hours.
    /// </summary>
    public int KeyRotationIntervalHours { get; set; } = 24;

    /// <summary>
    /// Enable automatic key rotation.
    /// </summary>
    public bool EnableKeyRotation { get; set; } = true;

    /// <summary>
    /// Maximum number of old keys to retain for replay protection.
    /// </summary>
    public int MaxOldKeysRetained { get; set; } = 3;

    /// <summary>
    /// Replay protection window size (number of packets).
    /// </summary>
    public int ReplayWindowSize { get; set; } = 64;

    /// <summary>
    /// Enable strict replay protection.
    /// </summary>
    public bool StrictReplayProtection { get; set; } = true;

    /// <summary>
    /// Keepalive interval in seconds.
    /// </summary>
    public int KeepaliveIntervalSeconds { get; set; } = 25;

    /// <summary>
    /// Handshake timeout in seconds.
    /// </summary>
    public int HandshakeTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Cookie rate limit (per second).
    /// </summary>
    public int CookieRateLimit { get; set; } = 10;

    /// <summary>
    /// Maximum concurrent handshakes.
    /// </summary>
    public int MaxConcurrentHandshakes { get; set; } = 100;

    /// <summary>
    /// Enable handshake logging.
    /// </summary>
    public bool LogHandshakes { get; set; } = false;

    /// <summary>
    /// Path for private key storage.
    /// </summary>
    public string KeyStoragePath { get; set; } = "UzakEkran/MeshVpn/PrivateKey";

    /// <summary>
    /// mTLS configuration.
    /// </summary>
    public MtlsConfig Mtls { get; set; } = new();

    /// <summary>
    /// DERP security configuration.
    /// </summary>
    public DerpSecurityConfig Derp { get; set; } = new();
}

/// <summary>
/// ICE candidate types.
/// </summary>
public enum IceCandidateType
{
    /// <summary>
    /// Host candidate (local interface).
    /// </summary>
    Host = 0,

    /// <summary>
    /// Server reflexive candidate (STUN).
    /// </summary>
    Srflx = 1,

    /// <summary>
    /// Peer reflexive candidate.
    /// </summary>
    Prflx = 2,

    /// <summary>
    /// Relay candidate (TURN).
    /// </summary>
    Relay = 3,
}

/// <summary>
/// ICE candidate for NAT traversal.
/// </summary>
public class IceCandidate
{
    /// <summary>
    /// Foundation identifier for candidate pairing.
    /// </summary>
    public string Foundation { get; set; } = string.Empty;

    /// <summary>
    /// Component ID (1 for RTP, 2 for RTCP).
    /// </summary>
    public int Component { get; set; } = 1;

    /// <summary>
    /// Transport protocol ("udp" or "tcp").
    /// </summary>
    public string Protocol { get; set; } = "udp";

    /// <summary>
    /// Candidate priority.
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// IP address.
    /// </summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// Port number.
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// Candidate type.
    /// </summary>
    public IceCandidateType Type { get; set; }

    /// <summary>
    /// Network ID for multi-homed hosts.
    /// </summary>
    public int NetworkId { get; set; }
}