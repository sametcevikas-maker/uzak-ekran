using System;
using System.Collections.Generic;
using System.Net;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Mesh VPN configuration for the agent.
/// </summary>
public class MeshVpnConfig
{
    /// <summary>
    /// Base64-encoded private key (X25519) for this node.
    /// Generated once and persisted.
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// Base64-encoded public key (X25519) for this node.
    /// Derived from PrivateKey.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// UDP listen port for WireGuard.
    /// Default: 51820 (standard WireGuard port).
    /// </summary>
    public ushort ListenPort { get; set; } = 51820;

    /// <summary>
    /// Network interface name for the tunnel.
    /// Windows: WinTun adapter name; Linux/macOS: interface name (e.g., "uzakekran0").
    /// </summary>
    public string InterfaceName { get; set; } = "uzakekran0";

    /// <summary>
    /// Allowed IP ranges (CIDR) that this node will route through the tunnel.
    /// Both IPv4 and IPv6 supported.
    /// Example: ["10.0.0.0/8", "fd7a:115c:a1e0::/48"]
    /// </summary>
    public string[] AllowedIPs { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Whether to enable DERP relay for NAT traversal fallback.
    /// </summary>
    public bool EnableDerp { get; set; } = true;

    /// <summary>
    /// DERP relay server URLs.
    /// Format: "https://derp.example.com" or "wss://derp.example.com"
    /// </summary>
    public string[] DerpServers { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Unique client identifier for DERP registration.
    /// Should be stable per node (e.g., NodeId).
    /// </summary>
    public string DerpClientId { get; set; } = string.Empty;

    /// <summary>
    /// Prefer kernel-mode WireGuard implementation over userspace (wireguard-go).
    /// Kernel provides better performance but requires driver/entitlement.
    /// </summary>
    public bool PreferKernel { get; set; } = true;

    /// <summary>
    /// MTU for the WireGuard interface.
    /// Default: 1420 (accounts for UDP + IPv4/IPv6 overhead).
    /// </summary>
    public int Mtu { get; set; } = 1420;

    /// <summary>
    /// Whether to send persistent keepalive packets (every 25 seconds).
    /// Helps maintain NAT mappings for peers behind NAT.
    /// </summary>
    public bool PersistentKeepalive { get; set; } = true;

    /// <summary>
    /// Persistent keepalive interval in seconds.
    /// Default: 25 (WireGuard standard).
    /// </summary>
    public int PersistentKeepaliveIntervalSeconds { get; set; } = 25;

    /// <summary>
    /// Preferred implementation: "kernel", "userspace", or "auto".
    /// "auto" tries kernel first, falls back to userspace.
    /// </summary>
    public string PreferredImplementation { get; set; } = "auto";

    /// <summary>
    /// Whether to save the interface configuration for persistence across reboots.
    /// Windows: WinTun adapter persists; Linux: systemd-networkd/NetworkManager; macOS: NetworkExtension on-demand.
    /// </summary>
    public bool PersistConfiguration { get; set; } = true;

    /// <summary>
    /// DNS servers to push to peers (optional).
    /// </summary>
    public string[] DnsServers { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Search domains for DNS (optional).
    /// </summary>
    public string[] DnsSearchDomains { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Validates the configuration.
    /// </summary>
    public ValidationResult Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(PrivateKey))
            errors.Add("PrivateKey is required");

        if (string.IsNullOrWhiteSpace(PublicKey))
            errors.Add("PublicKey is required");

        if (ListenPort == 0)
            errors.Add("ListenPort must be > 0");

        if (string.IsNullOrWhiteSpace(InterfaceName))
            errors.Add("InterfaceName is required");

        if (Mtu < 576 || Mtu > 65535)
            errors.Add("MTU must be between 576 and 65535");

        if (PersistentKeepaliveIntervalSeconds < 1 || PersistentKeepaliveIntervalSeconds > 3600)
            errors.Add("PersistentKeepaliveIntervalSeconds must be between 1 and 3600");

        var validImplementations = new[] { "auto", "kernel", "userspace" };
        if (!validImplementations.Contains(PreferredImplementation))
            errors.Add($"PreferredImplementation must be one of: {string.Join(", ", validImplementations)}");

        return new ValidationResult
        {
            IsValid = errors.Count == 0,
            Errors = errors
        };
    }

    /// <summary>
    /// Parses AllowedIPs strings to IPNetwork objects.
    /// </summary>
    public IPNetwork[] GetAllowedNetworks()
    {
        var networks = new List<IPNetwork>();
        foreach (var cidr in AllowedIPs)
        {
            if (IPNetwork.TryParse(cidr, out var network))
                networks.Add(network);
        }
        return networks.ToArray();
    }
}

/// <summary>
/// WireGuard peer configuration.
/// </summary>
public class PeerConfig
{
    /// <summary>
    /// Base64-encoded peer public key (X25519).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Base64-encoded preshared key (optional, for post-quantum resistance).
    /// </summary>
    public string PresharedKey { get; set; } = string.Empty;

    /// <summary>
    /// Allowed IP ranges (CIDR) for this peer.
    /// Traffic to these IPs will be routed to this peer.
    /// </summary>
    public string[] AllowedIPs { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Peer endpoint: "host:port" (IPv4/IPv6) or hostname:port.
    /// Empty string means the peer will initiate connection (or use DERP).
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Whether to force DERP relay for this peer (bypass direct UDP).
    /// </summary>
    public bool UseDerp { get; set; } = false;

    /// <summary>
    /// Persistent keepalive interval in seconds for this peer.
    /// 0 = use tunnel default; -1 = disable keepalive for this peer.
    /// </summary>
    public int PersistentKeepaliveSeconds { get; set; } = 0;

    /// <summary>
    /// Human-readable peer name for display/logging.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Tags for ACL policy matching.
    /// </summary>
    public string[] Tags { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Validates the peer configuration.
    /// </summary>
    public ValidationResult Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(PublicKey))
            errors.Add("PublicKey is required");

        if (AllowedIPs.Length == 0)
            errors.Add("At least one AllowedIPs entry is required");

        if (!string.IsNullOrEmpty(Endpoint))
        {
            var parts = Endpoint.Split(':');
            if (parts.Length != 2 || !ushort.TryParse(parts[1], out _))
                errors.Add("Endpoint must be in format 'host:port'");
        }

        if (PersistentKeepaliveSeconds < -1 || PersistentKeepaliveSeconds > 3600)
            errors.Add("PersistentKeepaliveSeconds must be -1 (disabled) or 1-3600");

        return new ValidationResult
        {
            IsValid = errors.Count == 0,
            Errors = errors
        };
    }

    /// <summary>
    /// Gets the effective keepalive interval for this peer.
    /// </summary>
    public int GetEffectiveKeepalive(int tunnelDefault)
    {
        if (PersistentKeepaliveSeconds == -1) return 0; // Disabled
        if (PersistentKeepaliveSeconds > 0) return PersistentKeepaliveSeconds;
        return tunnelDefault;
    }
}

/// <summary>
/// Tunnel statistics for monitoring.
/// </summary>
public class TunnelStats
{
    /// <summary>
    /// Total bytes sent through the tunnel.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Total bytes received through the tunnel.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Total packets sent.
    /// </summary>
    public long PacketsSent { get; set; }

    /// <summary>
    /// Total packets received.
    /// </summary>
    public long PacketsReceived { get; set; }

    /// <summary>
    /// Timestamp of the last successful handshake with any peer.
    /// </summary>
    public DateTime LastHandshake { get; set; } = DateTime.MinValue;

    /// <summary>
    /// Estimated round-trip time to the peer (if available).
    /// </summary>
    public TimeSpan? EstimatedRtt { get; set; }

    /// <summary>
    /// Whether the tunnel has at least one active peer connection.
    /// </summary>
    public bool IsConnected { get; set; }

    /// <summary>
    /// Current endpoint being used for the primary peer (if connected directly).
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Current implementation being used.
    /// </summary>
    public TunnelImplementation Implementation { get; set; } = TunnelImplementation.Unknown;

    /// <summary>
    /// Number of configured peers.
    /// </summary>
    public int PeerCount { get; set; }

    /// <summary>
    /// Number of peers with recent handshake (&lt; 3 minutes).
    /// </summary>
    public int ActivePeerCount { get; set; }

    /// <summary>
    /// Per-peer statistics.
    /// </summary>
    public List<PeerStats> PeerStats { get; set; } = new();

    /// <summary>
    /// Gets the current throughput in Mbps.
    /// </summary>
    public double GetThroughputMbps(TimeSpan interval)
    {
        if (interval.TotalSeconds <= 0) return 0;
        var totalBits = (BytesSent + BytesReceived) * 8;
        return totalBits / interval.TotalSeconds / 1_000_000;
    }
}

/// <summary>
/// Per-peer statistics.
/// </summary>
public class PeerStats
{
    /// <summary>
    /// Peer public key (base64).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Peer endpoint.
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// Bytes sent to this peer.
    /// </summary>
    public long BytesSent { get; set; }

    /// <summary>
    /// Bytes received from this peer.
    /// </summary>
    public long BytesReceived { get; set; }

    /// <summary>
    /// Last handshake time.
    /// </summary>
    public DateTime LastHandshake { get; set; } = DateTime.MinValue;

    /// <summary>
    /// Estimated RTT to this peer.
    /// </summary>
    public TimeSpan? EstimatedRtt { get; set; }

    /// <summary>
    /// Whether this peer is currently active (handshake &lt; 3 min ago).
    /// </summary>
    public bool IsActive => LastHandshake > DateTime.UtcNow.AddMinutes(-3);

    /// <summary>
    /// Whether this peer is using DERP relay.
    /// </summary>
    public bool IsUsingDerp { get; set; }
}

/// <summary>
/// WireGuard implementation type.
/// </summary>
public enum TunnelImplementation
{
    /// <summary>
    /// Unknown or not yet initialized.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Kernel-mode WireGuard (WireGuardNT, wireguard-linux, NetworkExtension).
    /// </summary>
    KernelWireGuard = 1,

    /// <summary>
    /// Userspace WireGuard (wireguard-go).
    /// </summary>
    UserspaceWireGuard = 2,

    /// <summary>
    /// DERP relay only (no direct WireGuard tunnel).
    /// </summary>
    DerpRelay = 3
}

/// <summary>
/// Validation result for configuration objects.
/// </summary>
public class ValidationResult
{
    /// <summary>
    /// Whether the configuration is valid.
    /// </summary>
    public bool IsValid { get; set; }

    /// <summary>
    /// List of validation error messages.
    /// </summary>
    public List<string> Errors { get; set; } = new();

    /// <summary>
    /// Throws an exception if validation failed.
    /// </summary>
    public void ThrowIfInvalid()
    {
        if (!IsValid)
            throw new ArgumentException($"Configuration validation failed: {string.Join("; ", Errors)}");
    }
}

/// <summary>
/// Helper for parsing CIDR notation.
/// </summary>
public readonly struct IPNetwork
{
    /// <summary>
    /// The network address.
    /// </summary>
    public readonly IPAddress Address;

    /// <summary>
    /// The prefix length (subnet mask bits).
    /// </summary>
    public readonly int PrefixLength;

    /// <summary>
    /// Creates a new IP network.
    /// </summary>
    public IPNetwork(IPAddress address, int prefixLength)
    {
        Address = address;
        PrefixLength = prefixLength;
    }

    /// <summary>
    /// Parses a CIDR notation string.
    /// </summary>
    public static bool TryParse(string cidr, out IPNetwork network)
    {
        network = default;
        if (string.IsNullOrWhiteSpace(cidr))
            return false;

        var parts = cidr.Split('/');
        if (parts.Length != 2)
            return false;

        if (!IPAddress.TryParse(parts[0], out var address))
            return false;

        if (!int.TryParse(parts[1], out var prefixLength))
            return false;

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            if (prefixLength < 0 || prefixLength > 32)
                return false;
        }
        else if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (prefixLength < 0 || prefixLength > 128)
                return false;
        }
        else
        {
            return false;
        }

        network = new IPNetwork(address, prefixLength);
        return true;
    }

    /// <summary>
    /// Checks if an IP address is within this network.
    /// </summary>
    public bool Contains(IPAddress address)
    {
        if (address.AddressFamily != Address.AddressFamily)
            return false;

        var addrBytes = address.GetAddressBytes();
        var netBytes = Address.GetAddressBytes();
        var bytesToCheck = PrefixLength / 8;
        var bitsToCheck = PrefixLength % 8;

        for (int i = 0; i < bytesToCheck; i++)
        {
            if (addrBytes[i] != netBytes[i])
                return false;
        }

        if (bitsToCheck > 0)
        {
            var mask = (byte)(0xFF << (8 - bitsToCheck));
            if ((addrBytes[bytesToCheck] & mask) != (netBytes[bytesToCheck] & mask))
                return false;
        }

        return true;
    }

    /// <inheritdoc />
    public override string ToString() => $"{Address}/{PrefixLength}";
}