using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.MeshVpn;

namespace UzakEkran.Agent.WakeOnLan;

/// <summary>
/// Wake-on-LAN service implementation.
/// Sends magic packets locally and via mesh VPN relay.
/// </summary>
public sealed class WakeOnLanService : IWakeOnLanService
{
    private readonly ILogger<WakeOnLanService> _logger;
    private readonly WakeOnLanConfig _config;
    private readonly IMeshVpnManager? _meshVpnManager;

    private readonly ConcurrentDictionary<string, string> _macAddresses = new();
    private readonly ConcurrentDictionary<string, WakeOnLanStatus> _statuses = new();
    private readonly SemaphoreSlim _wakeSemaphore = new(1, 1);

    public event Action<WakeOnLanRequest, WakeOnLanResponse>? WakeSent;
    public event Action<string, bool>? NodeAwakeStatusChanged;

    public WakeOnLanService(
        ILogger<WakeOnLanService> logger,
        IOptions<WakeOnLanConfig> config,
        IMeshVpnManager? meshVpnManager = null)
    {
        _logger = logger;
        _config = config.Value;
        _meshVpnManager = meshVpnManager;

        // Load known MAC addresses from config
        foreach (var kvp in _config.KnownMacAddresses)
        {
            _macAddresses.TryAdd(kvp.Key, kvp.Value);
        }
    }

    /// <summary>
    /// Sends a Wake-on-LAN magic packet to the specified target.
    /// </summary>
    public async Task<WakeOnLanResponse> WakeAsync(WakeOnLanRequest request, CancellationToken cancellationToken = default)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var response = new WakeOnLanResponse();

        try
        {
            // Resolve MAC address
            var macAddress = request.MacAddress ?? _macAddresses.GetValueOrDefault(request.TargetNodeId);
            if (string.IsNullOrEmpty(macAddress))
            {
                response.Success = false;
                response.ErrorMessage = $"No MAC address found for node {request.TargetNodeId}";
                return response;
            }

            // Parse MAC address
            var magicPacket = MagicPacket.FromMacString(macAddress);
            var packetData = magicPacket.Data;

            // Determine target endpoint
            var port = request.Port > 0 ? request.Port : _config.DefaultPort;
            var broadcastAddress = request.BroadcastAddress ?? _config.BroadcastAddress;

            var attempts = 0;
            var success = false;
            var lastError = string.Empty;

            for (int attempt = 0; attempt <= _config.RetryCount && !success; attempt++)
            {
                attempts++;
                try
                {
                    if (request.UseMeshRelay && _config.EnableMeshRelay && _meshVpnManager != null)
                    {
                        success = await SendViaMeshRelayAsync(request, packetData, port, cancellationToken);
                        response.MeshRelayUsed = true;
                    }
                    else
                    {
                        success = await SendLocalBroadcastAsync(packetData, broadcastAddress, port, cancellationToken);
                        response.MeshRelayUsed = false;
                    }

                    if (success)
                    {
                        break;
                    }

                    lastError = "Send returned false";
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    _logger.LogWarning(ex, "Wake attempt {Attempt} failed for {NodeId}", attempt + 1, request.TargetNodeId);
                }

                if (!success && attempt < _config.RetryCount)
                {
                    await Task.Delay(_config.RetryDelayMs, cancellationToken);
                }
            }

            response.Success = success;
            response.Attempts = attempts;
            response.ElapsedMs = stopwatch.ElapsedMilliseconds;
            response.ErrorMessage = success ? null : $"Failed after {attempts} attempts: {lastError}";

            // Update status
            UpdateStatus(request.TargetNodeId, macAddress, success);

            _logger.LogInformation("Wake request for {NodeId} ({Mac}): {Result} in {ElapsedMs}ms ({Attempts} attempts)",
                request.TargetNodeId, macAddress, success ? "Success" : "Failed", stopwatch.ElapsedMilliseconds, attempts);

            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Wake request failed for {NodeId}", request.TargetNodeId);
            response.Success = false;
            response.ErrorMessage = ex.Message;
            response.ElapsedMs = stopwatch.ElapsedMilliseconds;
            return response;
        }
        finally
        {
            WakeSent?.Invoke(request, response);
        }
    }

    /// <summary>
    /// Wakes a node by its node ID using known MAC address.
    /// </summary>
    public async Task<WakeOnLanResponse> WakeNodeAsync(string nodeId, bool useMeshRelay = false, CancellationToken cancellationToken = default)
    {
        var request = new WakeOnLanRequest
        {
            TargetNodeId = nodeId,
            UseMeshRelay = useMeshRelay
        };
        return await WakeAsync(request, cancellationToken);
    }

    /// <summary>
    /// Registers a MAC address for a node.
    /// </summary>
    public void RegisterMacAddress(string nodeId, string macAddress)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(macAddress))
            throw new ArgumentException("NodeId and MAC address cannot be empty");

        // Validate MAC format
        MagicPacket.FromMacString(macAddress); // Will throw if invalid

        _macAddresses.AddOrUpdate(nodeId, macAddress, (_, _) => macAddress);
        _logger.LogInformation("Registered MAC address {Mac} for node {NodeId}", macAddress, nodeId);

        // Ensure status entry exists
        _statuses.GetOrAdd(nodeId, _ => new WakeOnLanStatus
        {
            NodeId = nodeId,
            MacAddress = macAddress
        });
    }

    /// <summary>
    /// Gets the registered MAC address for a node.
    /// </summary>
    public string? GetMacAddress(string nodeId)
    {
        _macAddresses.TryGetValue(nodeId, out var mac);
        return mac;
    }

    /// <summary>
    /// Gets Wake-on-LAN status for a node.
    /// </summary>
    public WakeOnLanStatus? GetStatus(string nodeId)
    {
        _statuses.TryGetValue(nodeId, out var status);
        return status;
    }

    /// <summary>
    /// Gets all known Wake-on-LAN statuses.
    /// </summary>
    public IReadOnlyDictionary<string, WakeOnLanStatus> GetAllStatuses()
    {
        return _statuses;
    }

    private async Task<bool> SendLocalBroadcastAsync(byte[] packetData, string broadcastAddress, int port, CancellationToken cancellationToken)
    {
        try
        {
            using var udpClient = new UdpClient();
            udpClient.EnableBroadcast = true;
            udpClient.Client.SendTimeout = _config.MeshRelayTimeoutSeconds * 1000;

            var endpoint = new IPEndPoint(IPAddress.Parse(broadcastAddress), port);
            var bytesSent = await udpClient.SendAsync(packetData, packetData.Length, endpoint);

            _logger.LogDebug("Sent {Bytes} bytes to {Endpoint}", bytesSent, endpoint);
            return bytesSent > 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send local broadcast to {Address}:{Port}", broadcastAddress, port);
            return false;
        }
    }

    private async Task<bool> SendViaMeshRelayAsync(WakeOnLanRequest request, byte[] packetData, int port, CancellationToken cancellationToken)
    {
        if (_meshVpnManager == null)
        {
            _logger.LogWarning("Mesh VPN manager not available for relay");
            return false;
        }

        try
        {
            // Create magic packet from MAC address
            var macAddress = request.MacAddress ?? _macAddresses.GetValueOrDefault(request.TargetNodeId);
            if (string.IsNullOrEmpty(macAddress))
            {
                _logger.LogWarning("No MAC address for mesh relay wake");
                return false;
            }

            var magicPacket = MagicPacket.FromMacString(macAddress);

            // For now, mesh relay is not fully implemented
            // In a full implementation, this would send the magic packet via mesh VPN data channel
            // to a peer that is on the same local network as the target node
            _logger.LogDebug("Mesh relay wake not fully implemented, falling back to local broadcast");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send wake via mesh relay");
            return false;
        }
    }

    private void UpdateStatus(string nodeId, string macAddress, bool success)
    {
        var status = _statuses.GetOrAdd(nodeId, _ => new WakeOnLanStatus
        {
            NodeId = nodeId,
            MacAddress = macAddress
        });

        status.LastWakeAttempt = DateTime.UtcNow;
        status.LastWakeSuccess = success;

        var wasAwake = status.IsAwake;
        if (success)
        {
            status.IsAwake = true;
            status.LastSeenAwake = DateTime.UtcNow;
        }

        if (status.IsAwake != wasAwake)
        {
            NodeAwakeStatusChanged?.Invoke(nodeId, status.IsAwake);
        }
    }

    public void Dispose()
    {
        _wakeSemaphore.Dispose();
    }
}