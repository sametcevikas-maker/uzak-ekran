using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform Mesh VPN abstraction.
/// Implementations: Windows (WireGuardNT/WinTun, wireguard-go), macOS (NetworkExtension, wireguard-go), Linux (wireguard-tools, wireguard-go).
/// </summary>
public interface IMeshVpnPlatform : IDisposable
{
    /// <summary>
    /// Creates a new WireGuard tunnel with the specified configuration.
    /// </summary>
    /// <param name="config">Mesh VPN configuration including keys, port, MTU, and DERP settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle to the created tunnel.</returns>
    Task<TunnelHandle> CreateTunnelAsync(MeshVpnConfig config, CancellationToken cancellationToken = default);

    /// <summary>
    /// Configures a peer on the specified tunnel.
    /// </summary>
    /// <param name="handle">Tunnel handle returned by CreateTunnelAsync.</param>
    /// <param name="peer">Peer configuration including public key, allowed IPs, and endpoint.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ConfigurePeerAsync(TunnelHandle handle, PeerConfig peer, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a peer from the specified tunnel.
    /// </summary>
    /// <param name="handle">Tunnel handle.</param>
    /// <param name="peerPublicKey">Base64-encoded X25519 public key of the peer to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RemovePeerAsync(TunnelHandle handle, string peerPublicKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets statistics for the specified tunnel.
    /// </summary>
    /// <param name="handle">Tunnel handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Current tunnel statistics.</returns>
    Task<TunnelStats> GetStatsAsync(TunnelHandle handle, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the allowed IP routes for the tunnel interface.
    /// </summary>
    /// <param name="handle">Tunnel handle.</param>
    /// <param name="routes">Array of IP address prefixes (CIDR) to route through the tunnel.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SetRoutesAsync(TunnelHandle handle, IPAddress[] routes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Destroys the tunnel and releases all associated resources.
    /// </summary>
    /// <param name="handle">Tunnel handle.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task DestroyTunnelAsync(TunnelHandle handle, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets whether the platform supports kernel-mode WireGuard implementation.
    /// </summary>
    bool SupportsKernelImplementation { get; }

    /// <summary>
    /// Gets whether the platform supports userspace WireGuard implementation (wireguard-go).
    /// </summary>
    bool SupportsUserspaceImplementation { get; }

    /// <summary>
    /// Gets whether the platform supports DERP relay.
    /// </summary>
    bool SupportsDerp { get; }

    /// <summary>
    /// Gets the list of available implementation names for this platform.
    /// </summary>
    IReadOnlyList<string> GetAvailableImplementations();
}

/// <summary>
/// Opaque handle to a WireGuard tunnel.
/// </summary>
public readonly struct TunnelHandle : IEquatable<TunnelHandle>
{
    /// <summary>
    /// The underlying platform-specific handle value.
    /// </summary>
    public readonly nint Value;

    /// <summary>
    /// Creates a new tunnel handle.
    /// </summary>
    public TunnelHandle(nint value) => Value = value;

    /// <summary>
    /// Empty/invalid tunnel handle.
    /// </summary>
    public static readonly TunnelHandle Empty = new(0);

    /// <inheritdoc />
    public bool Equals(TunnelHandle other) => Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is TunnelHandle h && Equals(h);

    /// <inheritdoc />
    public override int GetHashCode() => Value.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => Value == 0 ? "TunnelHandle.Empty" : $"TunnelHandle(0x{Value:X})";

    /// <summary>
    /// Equality operator.
    /// </summary>
    public static bool operator ==(TunnelHandle left, TunnelHandle right) => left.Equals(right);

    /// <summary>
    /// Inequality operator.
    /// </summary>
    public static bool operator !=(TunnelHandle left, TunnelHandle right) => !left.Equals(right);

    /// <summary>
    /// Implicit conversion from nint.
    /// </summary>
    public static implicit operator TunnelHandle(nint value) => new(value);

    /// <summary>
    /// Implicit conversion to nint.
    /// </summary>
    public static implicit operator nint(TunnelHandle handle) => handle.Value;
}