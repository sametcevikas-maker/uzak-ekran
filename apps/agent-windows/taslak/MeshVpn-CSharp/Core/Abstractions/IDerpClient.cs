using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform DERP (Designated Encrypted Relay for Packets) client abstraction.
/// Provides relay connectivity when direct WireGuard UDP hole punching fails.
/// Implementations: Go shared library (cgo/cdylib) via P/Invoke, gRPC sidecar, or embedded wireguard-go DERP client.
/// </summary>
public interface IDerpClient : IDisposable
{
    /// <summary>
    /// Connects to DERP relay servers.
    /// </summary>
    /// <param name="servers">DERP server URLs (e.g., "https://derp1.example.com", "wss://derp2.example.com").</param>
    /// <param name="clientPrivateKey">Base64-encoded client private key (X25519) for authentication.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A DERP connection handle.</returns>
    Task<DerpConnection> ConnectAsync(string[] servers, string clientPrivateKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a packet to a peer via the DERP relay.
    /// </summary>
    /// <param name="connection">DERP connection handle.</param>
    /// <param name="peerPublicKey">Base64-encoded destination peer public key (X25519).</param>
    /// <param name="data">Packet data to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SendPacketAsync(DerpConnection connection, string peerPublicKey, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>
    /// Receives a packet from the DERP relay.
    /// </summary>
    /// <param name="connection">DERP connection handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Received packet with sender information.</returns>
    ValueTask<DerpPacket> ReceiveAsync(DerpConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Disconnects from the DERP relay.
    /// </summary>
    /// <param name="connection">DERP connection handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task DisconnectAsync(DerpConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the client's public key derived from the private key.
    /// </summary>
    string GetPublicKey(string privateKey);

    /// <summary>
    /// Gets the list of available DERP regions/servers from the control plane.
    /// </summary>
    Task<IReadOnlyList<DerpRegion>> GetRegionsAsync(string controlPlaneUrl, CancellationToken cancellationToken = default);
}

/// <summary>
/// Opaque handle to a DERP relay connection.
/// </summary>
public readonly struct DerpConnection : IEquatable<DerpConnection>
{
    /// <summary>
    /// The underlying platform-specific connection handle value.
    /// </summary>
    public readonly nint Value;

    /// <summary>
    /// Creates a new DERP connection handle.
    /// </summary>
    public DerpConnection(nint value) => Value = value;

    /// <summary>
    /// Empty/invalid DERP connection handle.
    /// </summary>
    public static readonly DerpConnection Empty = new(0);

    /// <inheritdoc />
    public bool Equals(DerpConnection other) => Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is DerpConnection c && Equals(c);

    /// <inheritdoc />
    public override int GetHashCode() => Value.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => Value == 0 ? "DerpConnection.Empty" : $"DerpConnection(0x{Value:X})";

    /// <summary>
    /// Equality operator.
    /// </summary>
    public static bool operator ==(DerpConnection left, DerpConnection right) => left.Equals(right);

    /// <summary>
    /// Inequality operator.
    /// </summary>
    public static bool operator !=(DerpConnection left, DerpConnection right) => !left.Equals(right);

    /// <summary>
    /// Implicit conversion from nint.
    /// </summary>
    public static implicit operator DerpConnection(nint value) => new(value);

    /// <summary>
    /// Implicit conversion to nint.
    /// </summary>
    public static implicit operator nint(DerpConnection conn) => conn.Value;
}

/// <summary>
/// Represents a packet received from a DERP relay.
/// </summary>
public readonly record struct DerpPacket
{
    /// <summary>
    /// Base64-encoded sender public key (X25519).
    /// </summary>
    public required string SenderPublicKey { get; init; }

    /// <summary>
    /// Packet payload data.
    /// </summary>
    public required byte[] Data { get; init; }

    /// <summary>
    /// Timestamp when the packet was received.
    /// </summary>
    public required DateTime ReceivedAt { get; init; }
}

/// <summary>
/// DERP region information from the control plane.
/// </summary>
public readonly record struct DerpRegion
{
    /// <summary>
    /// Region ID (e.g., "fra", "nyc", "sfo").
    /// </summary>
    public required string RegionId { get; init; }

    /// <summary>
    /// Human-readable region name.
    /// </summary>
    public required string RegionName { get; init; }

    /// <summary>
    /// DERP server URLs for this region.
    /// </summary>
    public required IReadOnlyList<string> Servers { get; init; }

    /// <summary>
    /// Whether this region is the default/preferred for the client.
    /// </summary>
    public required bool IsDefault { get; init; }

    /// <summary>
    /// Estimated latency to this region in milliseconds.
    /// </summary>
    public int? LatencyMs { get; init; }
}