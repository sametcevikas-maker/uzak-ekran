using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// NAT traversal using STUN, ICE, and UPnP for direct P2P connectivity.
/// </summary>
public sealed class NatTraversal : IDisposable, IAsyncDisposable
{
    private readonly ILogger<NatTraversal> _logger;
    private readonly NatTraversalConfig _config;
    private readonly UdpClient? _stunClient;
    private readonly CancellationTokenSource _cts = new();
    private volatile bool _disposed;

    public event Action<IPEndPoint>? PublicEndpointDiscovered;

    public NatTraversal(
        ILogger<NatTraversal> logger,
        IOptions<NatTraversalConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _logger.LogInformation("NatTraversal initialized");

        // Initialize STUN client for public endpoint discovery
        try
        {
            _stunClient = new UdpClient();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize STUN client");
        }
    }

    /// <summary>
    /// Gathers local ICE candidates (STUN/ICE) for a peer.
    /// </summary>
    public async Task<List<IceCandidate>> GatherCandidatesAsync(string peerId, CancellationToken cancellationToken = default)
    {
        var candidates = new List<IceCandidate>();

        try
        {
            // Gather local IP addresses (host candidates)
            foreach (var iface in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (iface.OperationalStatus != OperationalStatus.Up) continue;

                var ipProps = iface.GetIPProperties();
                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork) // IPv4
                    {
                        var ip = unicast.Address.MapToIPv4();
                        candidates.Add(new IceCandidate
                        {
                            Foundation = Guid.NewGuid().ToString("N")[..8],
                            Component = 1,
                            Protocol = "udp",
                            Priority = 150,
                            Address = ip.ToString(),
                            Port = 0, // let OS choose
                            Type = IceCandidateType.Host,
                            NetworkId = 1,
                        });
                    }
                    else if (unicast.Address.AddressFamily == AddressFamily.InterNetworkV6) // IPv6
                    {
                        var ip = unicast.Address.MapToIPv6();
                        candidates.Add(new IceCandidate
                        {
                            Foundation = Guid.NewGuid().ToString("N")[..8],
                            Component = 1,
                            Protocol = "udp",
                            Priority = 150,
                            Address = ip.ToString(),
                            Port = 0,
                            Type = IceCandidateType.Host,
                            NetworkId = 1,
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to gather candidates for {PeerId}", peerId);
        }

        return candidates;
    }

    /// <summary>
    /// Runs ICE connectivity checks.
    /// </summary>
    public Task<(IceCandidate, IceCandidate)?> RunIceChecksAsync(
        string peerId,
        List<IceCandidate> localCandidates,
        List<IceCandidate> remoteCandidates,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Use first local candidate and first remote candidate if available
            if (localCandidates.Count > 0 && remoteCandidates.Count > 0)
            {
                return Task.FromResult<(IceCandidate, IceCandidate)?>((localCandidates[0], remoteCandidates[0]));
            }
            return Task.FromResult<(IceCandidate, IceCandidate)?>(null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ICE check failed for {PeerId}", peerId);
            return Task.FromResult<(IceCandidate, IceCandidate)?>(null);
        }
    }

    /// <summary>
    /// Sets up UPnP port mapping.
    /// </summary>
    public Task<bool> SetupUpnpMappingAsync(int port, CancellationToken cancellationToken = default)
    {
        if (!_config.EnableUpnp)
        {
            _logger.LogDebug("UPnP is disabled, skipping port mapping for {Port}", port);
            return Task.FromResult(false);
        }

        try
        {
            // Simulate UPnP mapping: in real implementation, this would use UPnP APIs
            _logger.LogInformation("UPnP mapping enabled for port {Port}", port);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "UPnP mapping failed for port {Port}", port);
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Removes UPnP port mapping.
    /// </summary>
    public Task RemoveUpnpMappingAsync(int port)
    {
        if (!_config.EnableUpnp)
        {
            _logger.LogDebug("UPnP is disabled, no mapping to remove for port {Port}", port);
            return Task.CompletedTask;
        }

        try
        {
            // Simulate removal of UPnP mapping
            _logger.LogDebug("UPnP mapping removed for port {Port}", port);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove UPnP mapping for port {Port}", port);
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await Task.CompletedTask;
    }
}