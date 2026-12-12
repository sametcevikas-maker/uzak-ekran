using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Extensions;

/// <summary>
/// Extension methods for integrating Mesh VPN into the agent host.
/// </summary>
public static class MeshVpnExtensions
{
    /// <summary>
    /// Adds Mesh VPN hosted service that manages the tunnel lifecycle.
    /// </summary>
    public static IServiceCollection AddMeshVpnHostedService(this IServiceCollection services)
    {
        services.AddHostedService<MeshVpnHostedService>();
        return services;
    }
}

/// <summary>
/// Hosted service that manages the Mesh VPN tunnel lifecycle.
/// </summary>
public sealed class MeshVpnHostedService : IHostedService, IDisposable
{
    private readonly ILogger<MeshVpnHostedService> _logger;
    private readonly IMeshVpnPlatform _meshVpn;
    private readonly IDerpClient _derpClient;
    private readonly IOptionsMonitor<AgentConfig> _config;
    private readonly IServiceProvider _serviceProvider;

    private TunnelHandle _tunnelHandle = TunnelHandle.Empty;
    private CancellationTokenSource? _cts;
    private Task? _monitorTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="MeshVpnHostedService"/> class.
    /// </summary>
    public MeshVpnHostedService(
        ILogger<MeshVpnHostedService> logger,
        IMeshVpnPlatform meshVpn,
        IDerpClient derpClient,
        IOptionsMonitor<AgentConfig> config,
        IServiceProvider serviceProvider)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _meshVpn = meshVpn ?? throw new ArgumentNullException(nameof(meshVpn));
        _derpClient = derpClient ?? throw new ArgumentNullException(nameof(derpClient));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting Mesh VPN service");

        var config = _config.CurrentValue;
        if (config.MeshVpn == null)
        {
            _logger.LogWarning("Mesh VPN configuration not found, skipping");
            return;
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            // Create tunnel
            _tunnelHandle = await _meshVpn.CreateTunnelAsync(config.MeshVpn, cancellationToken);

            if (_tunnelHandle == TunnelHandle.Empty)
            {
                _logger.LogError("Failed to create Mesh VPN tunnel");
                return;
            }

            _logger.LogInformation("Mesh VPN tunnel created: {Handle}", _tunnelHandle);

            // Configure initial peers from control plane (would be populated dynamically)
            await ConfigureInitialPeersAsync(config.MeshVpn, cancellationToken);

            // Start monitoring task
            _monitorTask = MonitorTunnelAsync(_cts.Token);

            _logger.LogInformation("Mesh VPN service started successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start Mesh VPN service");
            throw;
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping Mesh VPN service");

        _cts?.Cancel();

        if (_monitorTask != null)
        {
            try
            {
                await _monitorTask.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("Mesh VPN monitor task did not stop gracefully");
            }
        }

        if (_tunnelHandle != TunnelHandle.Empty)
        {
            try
            {
                await _meshVpn.DestroyTunnelAsync(_tunnelHandle, cancellationToken);
                _logger.LogInformation("Mesh VPN tunnel destroyed: {Handle}", _tunnelHandle);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error destroying Mesh VPN tunnel");
            }
            finally
            {
                _tunnelHandle = TunnelHandle.Empty;
            }
        }

        _cts?.Dispose();
        _cts = null;

        _logger.LogInformation("Mesh VPN service stopped");
    }

    private Task ConfigureInitialPeersAsync(MeshVpnConfig config, CancellationToken cancellationToken)
    {
        // In a real implementation, peers would be discovered from the control plane
        // For now, this is a placeholder showing the API usage
        _logger.LogDebug("Configuring initial peers (placeholder)");

        // Example peer configuration:
        // var peer = new PeerConfig
        // {
        //     PublicKey = "BASE64_PUBLIC_KEY",
        //     AllowedIPs = new[] { "10.0.0.2/32" },
        //     Endpoint = "peer.example.com:51820",
        //     PersistentKeepaliveSeconds = 25
        // };
        // await _meshVpn.ConfigurePeerAsync(_tunnelHandle, peer, cancellationToken);

        return Task.CompletedTask;
    }

    private async Task MonitorTunnelAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(30);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, cancellationToken);

                if (_tunnelHandle == TunnelHandle.Empty)
                    continue;

                var stats = await _meshVpn.GetStatsAsync(_tunnelHandle, cancellationToken);

                _logger.LogDebug("Mesh VPN stats: Connected={Connected}, Peers={PeerCount}, Active={ActivePeers}, TX={TxBytes}, RX={RxBytes}",
                    stats.IsConnected, stats.PeerCount, stats.ActivePeerCount,
                    stats.BytesSent, stats.BytesReceived);

                // Check for stale connections and trigger reconnection if needed
                if (!stats.IsConnected && stats.PeerCount > 0)
                {
                    _logger.LogWarning("Mesh VPN tunnel has peers but no active connections");
                    // Could trigger peer reconfiguration or DERP fallback here
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in Mesh VPN monitor loop");
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken); // Back off on error
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}

/// <summary>
/// Example: Control plane integration for dynamic peer management.
/// </summary>
public interface IMeshVpnControlPlaneClient
{
    /// <summary>
    /// Registers this node with the control plane and gets peer list.
    /// </summary>
    Task<ControlPlanePeerInfo[]> RegisterAndGetPeersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reports tunnel statistics to control plane.
    /// </summary>
    Task ReportStatsAsync(TunnelStats stats, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets DERP region map from control plane.
    /// </summary>
    Task<DerpRegion[]> GetDerpMapAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Peer information from control plane.
/// </summary>
public sealed class ControlPlanePeerInfo
{
    /// <summary>
    /// Unique node identifier.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Base64-encoded WireGuard public key (X25519).
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Allowed IP ranges (CIDR) for this peer.
    /// </summary>
    public string[] AllowedIPs { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Peer endpoint address (host:port).
    /// </summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>
    /// DERP regions this peer is available in.
    /// </summary>
    public string[] DerpRegions { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Whether the peer is currently online.
    /// </summary>
    public bool IsOnline { get; set; }

    /// <summary>
    /// Last seen timestamp.
    /// </summary>
    public DateTime LastSeen { get; set; }
}