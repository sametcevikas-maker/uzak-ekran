using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Wake-on-LAN configuration.
/// </summary>
public class WakeOnLanConfig
{
    /// <summary>
    /// Enable Wake-on-LAN functionality.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// UDP port for magic packets (default 9).
    /// </summary>
    public int DefaultPort { get; set; } = 9;

    /// <summary>
    /// Broadcast address for local subnet (e.g., 255.255.255.255 or 192.168.1.255).
    /// </summary>
    public string BroadcastAddress { get; set; } = "255.255.255.255";

    /// <summary>
    /// Enable relay via mesh VPN peers.
    /// </summary>
    public bool EnableMeshRelay { get; set; } = true;

    /// <summary>
    /// Timeout for mesh relay wake request (seconds).
    /// </summary>
    public int MeshRelayTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Retry count for magic packet sending.
    /// </summary>
    public int RetryCount { get; set; } = 3;

    /// <summary>
    /// Delay between retries (milliseconds).
    /// </summary>
    public int RetryDelayMs { get; set; } = 1000;

    /// <summary>
    /// Known MAC addresses for wake targets (nodeId -> MAC).
    /// </summary>
    public Dictionary<string, string> KnownMacAddresses { get; set; } = new();
}

/// <summary>
/// Wake-on-LAN request.
/// </summary>
public class WakeOnLanRequest
{
    /// <summary>
    /// Target node ID to wake.
    /// </summary>
    public string TargetNodeId { get; set; } = string.Empty;

    /// <summary>
    /// Target MAC address (overrides known MAC).
    /// </summary>
    public string? MacAddress { get; set; }

    /// <summary>
    /// Target IP address (for directed wake).
    /// </summary>
    public string? IpAddress { get; set; }

    /// <summary>
    /// UDP port; 0 uses Agent:WakeOnLan:DefaultPort (9 unless configured).
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// Broadcast address.
    /// </summary>
    public string? BroadcastAddress { get; set; }

    /// <summary>
    /// Send via mesh VPN relay.
    /// </summary>
    public bool UseMeshRelay { get; set; } = false;

    /// <summary>
    /// Mesh relay node ID (if specific peer).
    /// </summary>
    public string? RelayNodeId { get; set; }

    /// <summary>
    /// Request timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Request ID for tracking.
    /// </summary>
    public string RequestId { get; set; } = Guid.NewGuid().ToString();
}

/// <summary>
/// Wake-on-LAN response.
/// </summary>
public class WakeOnLanResponse
{
    /// <summary>
    /// Whether the wake request was sent successfully.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Error message if failed.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Number of attempts made.
    /// </summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Time taken in milliseconds.
    /// </summary>
    public long ElapsedMs { get; set; }

    /// <summary>
    /// Whether mesh relay was used.
    /// </summary>
    public bool MeshRelayUsed { get; set; }

    /// <summary>
    /// Response timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Wake-on-LAN status for a node.
/// </summary>
public class WakeOnLanStatus
{
    /// <summary>
    /// Node ID.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// MAC address.
    /// </summary>
    public string MacAddress { get; set; } = string.Empty;

    /// <summary>
    /// Last known IP address.
    /// </summary>
    public string? LastIpAddress { get; set; }

    /// <summary>
    /// Whether node is currently awake (reachable).
    /// </summary>
    public bool IsAwake { get; set; }

    /// <summary>
    /// Last time node was seen awake.
    /// </summary>
    public DateTime? LastSeenAwake { get; set; }

    /// <summary>
    /// Last wake attempt time.
    /// </summary>
    public DateTime? LastWakeAttempt { get; set; }

    /// <summary>
    /// Last wake attempt result.
    /// </summary>
    public bool? LastWakeSuccess { get; set; }
}

/// <summary>
/// Magic packet structure.
/// </summary>
public readonly struct MagicPacket
{
    private readonly byte[] _data;

    public MagicPacket(byte[] macAddress)
    {
        if (macAddress == null || macAddress.Length != 6)
            throw new ArgumentException("MAC address must be 6 bytes", nameof(macAddress));

        _data = new byte[102];
        // First 6 bytes: 0xFF
        for (int i = 0; i < 6; i++)
            _data[i] = 0xFF;

        // Next 96 bytes: MAC address repeated 16 times
        for (int i = 0; i < 16; i++)
        {
            Array.Copy(macAddress, 0, _data, 6 + i * 6, 6);
        }
    }

    public byte[] Data => _data;

    public static MagicPacket FromMacString(string macString)
    {
        if (string.IsNullOrWhiteSpace(macString))
            throw new ArgumentException("MAC address cannot be null or empty", nameof(macString));

        var trimmed = macString.Trim();

        // Try formats with separators first
        // AA:BB:CC:DD:EE:FF or aa-bb-cc-dd-ee-ff
        if (trimmed.Contains(':') || trimmed.Contains('-'))
        {
            var parts = trimmed.Split(':', '-');
            if (parts.Length != 6)
                throw new ArgumentException("Invalid MAC address format: expected 6 groups separated by ':' or '-'", nameof(macString));

            var mac = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                if (parts[i].Length != 2 || !byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out mac[i]))
                    throw new ArgumentException("Invalid MAC address format: each group must be 2 hex digits", nameof(macString));
            }
            return new MagicPacket(mac);
        }

        // Try Cisco format: aabb.ccdd.eeff (3 groups of 4 hex digits)
        if (trimmed.Contains('.'))
        {
            var parts = trimmed.Split('.');
            if (parts.Length != 3)
                throw new ArgumentException("Invalid MAC address format: Cisco format expects 3 groups separated by '.'", nameof(macString));

            var mac = new byte[6];
            for (int i = 0; i < 3; i++)
            {
                if (parts[i].Length != 4)
                    throw new ArgumentException("Invalid MAC address format: Cisco format groups must be 4 hex digits", nameof(macString));
                if (!byte.TryParse(parts[i].Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out mac[i * 2]))
                    throw new ArgumentException("Invalid MAC address format", nameof(macString));
                if (!byte.TryParse(parts[i].Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out mac[i * 2 + 1]))
                    throw new ArgumentException("Invalid MAC address format", nameof(macString));
            }
            return new MagicPacket(mac);
        }

        // Try raw 12 hex digits: AABBCCDDEEFF
        if (trimmed.Length == 12)
        {
            var mac = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                if (!byte.TryParse(trimmed.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out mac[i]))
                    throw new ArgumentException("Invalid MAC address format: must be 12 hex digits", nameof(macString));
            }
            return new MagicPacket(mac);
        }

        throw new ArgumentException("Invalid MAC address format: supported formats are AA:BB:CC:DD:EE:FF, aa-bb-cc-dd-ee-ff, AABBCCDDEEFF, aabb.ccdd.eeff", nameof(macString));
    }
}