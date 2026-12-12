using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;
using UzakEkran.Agent.Network;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// Mesh topology manager - maintains peer registry, handles peer discovery via control plane,
/// and coordinates path selection (direct vs DERP).
/// </summary>
public sealed class MeshTopology : IDisposable, IAsyncDisposable
{
    private readonly ILogger<MeshTopology> _logger;
    private readonly MeshVpnConfig _config;
    private readonly HttpClient _httpClient;
    private readonly WireGuardManager _wireGuardManager;
    private readonly DerpClient _derpClient;
    private readonly NatTraversal _natTraversal;
    private readonly WebRtcClient _webRtcClient;

    private readonly ConcurrentDictionary<string, MeshPeerConfig> _peers = new();
    private readonly ConcurrentDictionary<string, PeerConnectionState> _connections = new();
    private DerpMap? _derpMap;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _syncTask;
    private readonly Task _healthCheckTask;
    private volatile bool _disposed;

    public event Action<MeshPeerConfig>? PeerAdded;
    public event Action<string>? PeerRemoved;
    public event Action<string, bool>? PeerConnectivityChanged; // peerId, isOnline
    public event Action<MeshVpnStatus>? TopologyChanged;

    public MeshTopology(
        ILogger<MeshTopology> logger,
        IOptions<MeshVpnConfig> config,
        HttpClient httpClient,
        WireGuardManager wireGuardManager,
        DerpClient derpClient,
        NatTraversal natTraversal,
        WebRtcClient webRtcClient)
    {
        _logger = logger;
        _config = config.Value;
        _httpClient = httpClient;
        _wireGuardManager = wireGuardManager;
        _derpClient = derpClient;
        _natTraversal = natTraversal;
        _webRtcClient = webRtcClient;

        _syncTask = Task.Run(SyncLoopAsync, _cts.Token);
        _healthCheckTask = Task.Run(HealthCheckLoopAsync, _cts.Token);

        _logger.LogInformation("MeshTopology initialized");
    }

    /// <summary>
    /// Gets all known peers.
    /// </summary>
    public IReadOnlyDictionary<string, MeshPeerConfig> Peers => _peers;

    /// <summary>
    /// Gets connection state for a peer.
    /// </summary>
    public PeerConnectionState? GetConnectionState(string peerId)
    {
        _connections.TryGetValue(peerId, out var state);
        return state;
    }

    /// <summary>
    /// Forces a sync with control plane.
    /// </summary>
    public async Task SyncNowAsync(CancellationToken cancellationToken = default)
    {
        await SyncPeersAsync(cancellationToken);
        await SyncDerpMapAsync(cancellationToken);
    }

    /// <summary>
    /// Attempts to establish direct connection to a peer.
    /// </summary>
    public async Task<bool> ConnectPeerAsync(string peerId, CancellationToken cancellationToken = default)
    {
        if (!_peers.TryGetValue(peerId, out var peerConfig))
        {
            _logger.LogWarning("Cannot connect to unknown peer: {PeerId}", peerId);
            return false;
        }

        var connectionState = _connections.GetOrAdd(peerId, _ => new PeerConnectionState { PeerId = peerId });

        try
        {
            // 1. Try direct connection if we have an endpoint
            if (!string.IsNullOrEmpty(peerConfig.Endpoint))
            {
                _logger.LogInformation("Attempting direct connection to {PeerId} at {Endpoint}", peerId, peerConfig.Endpoint);

                var success = await TryDirectConnectionAsync(peerConfig, cancellationToken);
                if (success)
                {
                    connectionState.ConnectionType = "direct";
                    connectionState.IsConnected = true;
                    connectionState.LastConnected = DateTimeOffset.UtcNow;
                    PeerConnectivityChanged?.Invoke(peerId, true);
                    NotifyTopologyChanged();
                    return true;
                }
            }

            // 2. Try ICE/NAT traversal
            if (_config.NatTraversal.Enabled)
            {
                _logger.LogInformation("Attempting NAT traversal to {PeerId}", peerId);
                var success = await TryIceConnectionAsync(peerConfig, cancellationToken);
                if (success)
                {
                    connectionState.ConnectionType = "direct";
                    connectionState.IsConnected = true;
                    connectionState.LastConnected = DateTimeOffset.UtcNow;
                    PeerConnectivityChanged?.Invoke(peerId, true);
                    NotifyTopologyChanged();
                    return true;
                }
            }

            // 3. Fallback to DERP relay
            if (_config.Derp.Enabled)
            {
                _logger.LogInformation("Falling back to DERP relay for {PeerId}", peerId);
                var success = await TryDerpConnectionAsync(peerConfig, cancellationToken);
                if (success)
                {
                    connectionState.ConnectionType = "derp";
                    connectionState.IsConnected = true;
                    connectionState.LastConnected = DateTimeOffset.UtcNow;
                    connectionState.DerpRegion = peerConfig.DerpRegion;
                    PeerConnectivityChanged?.Invoke(peerId, true);
                    NotifyTopologyChanged();
                    return true;
                }
            }

            _logger.LogWarning("All connection attempts failed for {PeerId}", peerId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error connecting to peer {PeerId}", peerId);
            return false;
        }
    }

    /// <summary>
    /// Disconnects from a peer.
    /// </summary>
    public void DisconnectPeer(string peerId)
    {
        if (_connections.TryRemove(peerId, out var state))
        {
            state.IsConnected = false;
            _wireGuardManager.RemovePeer(state.WireGuardPublicKey ?? string.Empty);
            PeerConnectivityChanged?.Invoke(peerId, false);
            NotifyTopologyChanged();
        }
    }

    private async Task<bool> TryDirectConnectionAsync(MeshPeerConfig peer, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(peer.Endpoint)) return false;

        try
        {
            // Add peer to WireGuard
            _wireGuardManager.AddOrUpdatePeer(peer);

            // Initiate handshake
            await _wireGuardManager.InitiateHandshakeAsync(peer.PublicKey, peer.Endpoint);

            // Wait for handshake completion (with timeout)
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(_config.HandshakeTimeoutSec));

            // In a real implementation, we'd wait for the handshake complete event
            // For now, assume success if no exception
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Direct connection failed for {PeerId}", peer.NodeId);
            return false;
        }
    }

    private async Task<bool> TryIceConnectionAsync(MeshPeerConfig peer, CancellationToken cancellationToken)
    {
        try
        {
            // Gather local candidates
            var localCandidates = await _natTraversal.GatherCandidatesAsync(peer.NodeId, cancellationToken);

            // Get remote candidates (would come from signaling)
            // For now, create a candidate from the peer's endpoint
            var remoteCandidates = new List<IceCandidate>();
            if (!string.IsNullOrEmpty(peer.Endpoint))
            {
                if (IPEndPoint.TryParse(peer.Endpoint, out var ipep))
                {
                    remoteCandidates.Add(new IceCandidate
                    {
                        Foundation = "remote",
                        Component = 1,
                        Protocol = "udp",
                        Priority = 100,
                        Address = ipep.Address.ToString(),
                        Port = ipep.Port,
                        Type = IceCandidateType.Srflx
                    });
                }
            }

            // Run ICE checks
            var nominated = await _natTraversal.RunIceChecksAsync(peer.NodeId, localCandidates, remoteCandidates, cancellationToken);

            if (nominated.HasValue)
            {
                var (local, remote) = nominated.Value;
                var newEndpoint = new IPEndPoint(IPAddress.Parse(remote.Address), remote.Port);

                // Update peer endpoint and retry WireGuard
                peer.Endpoint = newEndpoint.ToString();
                _wireGuardManager.AddOrUpdatePeer(peer);
                await _wireGuardManager.InitiateHandshakeAsync(peer.PublicKey, peer.Endpoint);

                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ICE connection failed for {PeerId}", peer.NodeId);
            return false;
        }
    }

    private async Task<bool> TryDerpConnectionAsync(MeshPeerConfig peer, CancellationToken cancellationToken)
    {
        try
        {
            // Ensure DERP connection is established
            var peerKey = peer.PublicKey;
            _wireGuardManager.AddOrUpdatePeer(peer);

            // For DERP, we don't need a direct endpoint - packets go through relay
            // The WireGuardManager will handle sending via DERP when direct fails
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DERP connection failed for {PeerId}", peer.NodeId);
            return false;
        }
    }

    private async Task SyncLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_config.ControlPlaneSyncIntervalSec), _cts.Token);
                await SyncPeersAsync(_cts.Token);
                await SyncDerpMapAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in topology sync loop");
            }
        }
    }

    private async Task SyncPeersAsync(CancellationToken cancellationToken)
    {
        try
        {
            var url = $"{_config.ControlPlaneUrl}/api/v1/meshvpn/peers";
            _logger.LogDebug("Syncing peers from {Url}", url);

            var response = await _httpClient.GetFromJsonAsync<PeerListResponse>(url, cancellationToken);
            if (response?.Peers == null) return;

            var currentPeerIds = _peers.Keys.ToHashSet();
            var newPeerIds = response.Peers.Select(p => p.NodeId).ToHashSet();

            // Add/update peers
            foreach (var peer in response.Peers)
            {
                // Skip self
                if (peer.NodeId == _config.NodeId) continue;

                var isNew = _peers.TryAdd(peer.NodeId, peer);
                if (isNew)
                {
                    _logger.LogInformation("Discovered new peer: {PeerId} ({PublicKey})", peer.NodeId, peer.PublicKey[..Math.Min(8, peer.PublicKey.Length)] + "...");
                    PeerAdded?.Invoke(peer);

                    // Auto-connect if peer is online
                    if (peer.IsOnline)
                    {
                        _ = Task.Run(() => ConnectPeerAsync(peer.NodeId, CancellationToken.None));
                    }
                }
                else
                {
                    // Update existing
                    _peers[peer.NodeId] = peer;
                }
            }

            // Remove peers no longer in list
            var removedPeerIds = currentPeerIds.Except(newPeerIds).ToList();
            foreach (var removedId in removedPeerIds)
            {
                if (_peers.TryRemove(removedId, out var removedPeer))
                {
                    _logger.LogInformation("Peer removed: {PeerId}", removedId);
                    DisconnectPeer(removedId);
                    PeerRemoved?.Invoke(removedId);
                }
            }

            NotifyTopologyChanged();
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Failed to sync peers from control plane");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error syncing peers");
        }
    }

    private async Task SyncDerpMapAsync(CancellationToken cancellationToken)
    {
        try
        {
            var url = $"{_config.ControlPlaneUrl}/api/v1/meshvpn/derp-map";
            var response = await _httpClient.GetFromJsonAsync<DerpMap>(url, cancellationToken);
            if (response != null)
            {
                _derpMap = response;
                _logger.LogDebug("Updated DERP map: {Version}, {RegionCount} regions", response.Version, response.Regions.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to sync DERP map (may not be available)");
        }
    }

    private async Task HealthCheckLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token);

                foreach (var (peerId, state) in _connections)
                {
                    if (!state.IsConnected) continue;

                    // Check if peer is still responsive
                    var timeSinceActivity = DateTimeOffset.UtcNow - state.LastActivity;
                    if (timeSinceActivity > TimeSpan.FromMinutes(2))
                    {
                        _logger.LogWarning("Peer {PeerId} appears stale (last activity: {TimeAgo})", peerId, timeSinceActivity);

                        // Try to reconnect
                        state.IsConnected = false;
                        PeerConnectivityChanged?.Invoke(peerId, false);

                        if (_peers.TryGetValue(peerId, out var peerConfig) && peerConfig.IsOnline)
                        {
                            _ = Task.Run(() => ConnectPeerAsync(peerId, CancellationToken.None));
                        }
                    }
                }

                NotifyTopologyChanged();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in health check loop");
            }
        }
    }

    private void NotifyTopologyChanged()
    {
        try
        {
            var status = new MeshVpnStatus
            {
                IsRunning = !_disposed,
                NodeId = _config.NodeId,
                PublicKey = _config.PublicKey,
                MeshIp = _config.NodeIp,
                InterfaceName = _config.InterfaceName,
                DirectPeerCount = _connections.Values.Count(c => c.IsConnected && c.ConnectionType == "direct"),
                RelayPeerCount = _connections.Values.Count(c => c.IsConnected && c.ConnectionType == "derp"),
            };

            foreach (var (peerId, state) in _connections)
            {
                if (_peers.TryGetValue(peerId, out var peer))
                {
                    status.Peers.Add(new PeerStatus
                    {
                        NodeId = peerId,
                        PublicKey = peer.PublicKey,
                        ConnectionType = state.ConnectionType,
                        Endpoint = state.Endpoint?.ToString() ?? string.Empty,
                        LastHandshake = state.LastHandshake,
                        BytesSent = state.BytesSent,
                        BytesReceived = state.BytesReceived,
                        RttMs = state.RttMs,
                        IsOnline = state.IsConnected
                    });
                }
            }

            TopologyChanged?.Invoke(status);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error notifying topology changed");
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

        try { await Task.WhenAll(_syncTask, _healthCheckTask).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }

        foreach (var peerId in _connections.Keys.ToList())
        {
            DisconnectPeer(peerId);
        }

        _peers.Clear();
        _connections.Clear();
        _cts.Dispose();
    }
}

/// <summary>
/// Connection state for a mesh peer.
/// </summary>
public class PeerConnectionState
{
    public string PeerId { get; set; } = string.Empty;
    public string ConnectionType { get; set; } = "unknown"; // "direct", "derp", "unknown"
    public bool IsConnected { get; set; }
    public EndPoint? Endpoint { get; set; }
    public string? DerpRegion { get; set; }
    public string? WireGuardPublicKey { get; set; }
    public long LastHandshake { get; set; }
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
    public int RttMs { get; set; }
    public DateTimeOffset LastActivity { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastConnected { get; set; }
}

/// <summary>
/// Control plane response for peer list.
/// </summary>
internal class PeerListResponse
{
    public List<MeshPeerConfig> Peers { get; set; } = new();
    public int Version { get; set; }
}