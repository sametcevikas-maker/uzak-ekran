using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.MeshVpn;

namespace UzakEkran.Agent.WakeOnLan;

/// <summary>
/// Hosted service for Wake-on-LAN functionality.
/// </summary>
public sealed class WakeOnLanHostedService : IHostedService, IDisposable
{
    private readonly ILogger<WakeOnLanHostedService> _logger;
    private readonly WakeOnLanConfig _config;
    private readonly IWakeOnLanService _wakeOnLanService;
    private readonly IMeshVpnManager? _meshVpnManager;
    private readonly IHostApplicationLifetime _lifetime;

    private Timer? _periodicWakeCheckTimer;

    public WakeOnLanHostedService(
        ILogger<WakeOnLanHostedService> logger,
        IOptions<WakeOnLanConfig> config,
        IWakeOnLanService wakeOnLanService,
        IMeshVpnManager? meshVpnManager,
        IHostApplicationLifetime lifetime)
    {
        _logger = logger;
        _config = config.Value;
        _wakeOnLanService = wakeOnLanService;
        _meshVpnManager = meshVpnManager;
        _lifetime = lifetime;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Wake-on-LAN service started");

        if (_config.Enabled)
        {
            // Subscribe to events
            _wakeOnLanService.WakeSent += OnWakeSent;
            _wakeOnLanService.NodeAwakeStatusChanged += OnNodeAwakeStatusChanged;

            // Start periodic wake check for configured nodes (optional)
            if (_config.KnownMacAddresses.Count > 0)
            {
                _periodicWakeCheckTimer = new Timer(
                    CheckNodeStatuses,
                    null,
                    TimeSpan.FromMinutes(5),
                    TimeSpan.FromMinutes(5));
            }
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Wake-on-LAN service stopping");

        _periodicWakeCheckTimer?.Dispose();
        _periodicWakeCheckTimer = null;

        _wakeOnLanService.WakeSent -= OnWakeSent;
        _wakeOnLanService.NodeAwakeStatusChanged -= OnNodeAwakeStatusChanged;

        await Task.CompletedTask;
    }

    private void OnWakeSent(WakeOnLanRequest request, WakeOnLanResponse response)
    {
        if (response.Success)
        {
            _logger.LogInformation("Wake request sent successfully to {NodeId} (attempts: {Attempts}, mesh: {Mesh})",
                request.TargetNodeId, response.Attempts, response.MeshRelayUsed);
        }
        else
        {
            _logger.LogWarning("Wake request failed for {NodeId}: {Error}",
                request.TargetNodeId, response.ErrorMessage);
        }
    }

    private void OnNodeAwakeStatusChanged(string nodeId, bool isAwake)
    {
        _logger.LogInformation("Node {NodeId} awake status changed: {Status}", nodeId, isAwake ? "Awake" : "Sleep");
    }

    private async void CheckNodeStatuses(object? state)
    {
        try
        {
            // Could implement periodic health checks for known nodes
            // For now, just log status
            var statuses = _wakeOnLanService.GetAllStatuses();
            foreach (var kvp in statuses)
            {
                _logger.LogDebug("Node {NodeId}: Awake={Awake}, LastSeen={LastSeen}",
                    kvp.Key, kvp.Value.IsAwake, kvp.Value.LastSeenAwake);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking node statuses");
        }
    }

    public void Dispose()
    {
        _periodicWakeCheckTimer?.Dispose();
    }
}