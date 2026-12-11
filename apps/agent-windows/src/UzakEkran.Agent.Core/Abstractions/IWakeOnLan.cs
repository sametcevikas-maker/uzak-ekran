using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Wake-on-LAN service abstraction.
/// </summary>
public interface IWakeOnLanService : IDisposable
{
    /// <summary>
    /// Sends a Wake-on-LAN magic packet to the specified target.
    /// </summary>
    /// <param name="request">Wake request parameters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Wake response with result details.</returns>
    Task<WakeOnLanResponse> WakeAsync(WakeOnLanRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Wakes a node by its node ID using known MAC address.
    /// </summary>
    /// <param name="nodeId">Target node ID.</param>
    /// <param name="useMeshRelay">Whether to use mesh VPN relay.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Wake response.</returns>
    Task<WakeOnLanResponse> WakeNodeAsync(string nodeId, bool useMeshRelay = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registers a MAC address for a node.
    /// </summary>
    /// <param name="nodeId">Node ID.</param>
    /// <param name="macAddress">MAC address (format: XX:XX:XX:XX:XX:XX).</param>
    void RegisterMacAddress(string nodeId, string macAddress);

    /// <summary>
    /// Gets the registered MAC address for a node.
    /// </summary>
    /// <param name="nodeId">Node ID.</param>
    /// <returns>MAC address or null if not registered.</returns>
    string? GetMacAddress(string nodeId);

    /// <summary>
    /// Gets Wake-on-LAN status for a node.
    /// </summary>
    /// <param name="nodeId">Node ID.</param>
    /// <returns>Wake status or null if unknown.</returns>
    WakeOnLanStatus? GetStatus(string nodeId);

    /// <summary>
    /// Gets all known Wake-on-LAN statuses.
    /// </summary>
    IReadOnlyDictionary<string, WakeOnLanStatus> GetAllStatuses();

    /// <summary>
    /// Event raised when a wake request is sent.
    /// </summary>
    event Action<WakeOnLanRequest, WakeOnLanResponse>? WakeSent;

    /// <summary>
    /// Event raised when a node's awake status changes.
    /// </summary>
    event Action<string, bool>? NodeAwakeStatusChanged;
}