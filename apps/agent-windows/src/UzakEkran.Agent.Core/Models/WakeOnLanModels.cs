using System;
using System.Net;
using System.Text.Json.Serialization;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// A local network this computer is on, with what another computer there needs to wake this one.
/// Sent to the control plane as it is (internal/wake).
/// </summary>
/// <param name="Mac">The network adapter's hardware address.</param>
/// <param name="Subnet">For example 192.168.1.0/24.</param>
/// <param name="Gateway">The router's hardware address, null when unknown. It tells two homes with the same subnet apart.</param>
/// <param name="Wired">False on Wi-Fi, from which few computers can be woken.</param>
/// <param name="Wake">Whether the adapter is set to wake the computer; null when Windows does not say.</param>
public sealed record LocalNetwork(
    [property: JsonPropertyName("mac")] string Mac,
    [property: JsonPropertyName("subnet")] string Subnet,
    [property: JsonPropertyName("gateway")] string? Gateway,
    [property: JsonPropertyName("wired")] bool Wired,
    [property: JsonPropertyName("wake")] bool? Wake)
{
    /// <summary>This computer's address there.</summary>
    [JsonIgnore]
    public IPAddress Address { get; init; } = IPAddress.Any;

    /// <summary>The address that reaches every computer there.</summary>
    [JsonIgnore]
    public IPAddress Broadcast { get; init; } = IPAddress.Broadcast;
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
