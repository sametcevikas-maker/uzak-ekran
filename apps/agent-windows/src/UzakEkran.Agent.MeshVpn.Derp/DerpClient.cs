using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.MeshVpn.Derp;

/// <summary>
/// DERP (Designated Encrypted Relay for Packets) client implementation.
/// </summary>
/// <remarks>
/// Implementation options:
/// 1. Native Go/Rust shared library via P/Invoke (recommended for performance)
///    - Compile derper/client as cdylib (.so/.dylib/.dll)
///    - P/Invoke from C# for connect/send/receive/disconnect
/// 2. Pure C# WebSocket implementation (this stub)
///    - Implements DERP protocol directly in C#
///    - Higher latency, no native dependencies
/// 3. gRPC sidecar process
///    - Run derper as separate process, communicate via gRPC
///    - Good isolation, but process management overhead
/// </remarks>
public sealed class DerpClient : IDerpClient
{
    private readonly ILogger<DerpClient> _logger;
    private readonly DerpClientOptions _options;
    private readonly Dictionary<DerpConnection, ClientWebSocket> _connections = new();
    private readonly Dictionary<DerpConnection, CancellationTokenSource> _receiveCts = new();
    private readonly object _lock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="DerpClient"/> class.
    /// </summary>
    public DerpClient(ILogger<DerpClient> logger, IOptions<DerpClientOptions>? options = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options?.Value ?? new DerpClientOptions();
    }

    /// <inheritdoc />
    public async Task<DerpConnection> ConnectAsync(string[] servers, string clientPrivateKey, CancellationToken cancellationToken = default)
    {
        if (servers == null || servers.Length == 0)
            throw new ArgumentException("At least one DERP server is required", nameof(servers));

        if (string.IsNullOrWhiteSpace(clientPrivateKey))
            throw new ArgumentException("Client private key is required", nameof(clientPrivateKey));

        _logger.LogInformation("Connecting to DERP servers: {Servers}", string.Join(", ", servers));

        // Try each server until one succeeds
        Exception? lastException = null;
        foreach (var serverUrl in servers)
        {
            try
            {
                var connection = await ConnectToServerAsync(serverUrl, clientPrivateKey, cancellationToken);
                _logger.LogInformation("Connected to DERP server: {Server}", serverUrl);
                return connection;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to connect to DERP server {Server}", serverUrl);
                lastException = ex;
            }
        }

        throw new InvalidOperationException($"Failed to connect to any DERP server: {lastException?.Message}", lastException);
    }

    /// <inheritdoc />
    public async Task SendPacketAsync(DerpConnection connection, string peerPublicKey, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var ws = GetWebSocket(connection);

        // DERP protocol: send encrypted packet to peer
        // In real implementation, this would use the native library
        // For now, serialize as JSON over WebSocket
        var packet = new DerpWirePacket
        {
            Type = DerpWirePacketType.SendPacket,
            PeerPublicKey = peerPublicKey,
            Data = Convert.ToBase64String(data.Span)
        };

        var json = JsonSerializer.Serialize(packet, _options.JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);

        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);

        _logger.LogTrace("Sent DERP packet to peer {PeerKey}: {Bytes} bytes", peerPublicKey[..Math.Min(8, peerPublicKey.Length)], data.Length);
    }

    /// <inheritdoc />
    public async ValueTask<DerpPacket> ReceiveAsync(DerpConnection connection, CancellationToken cancellationToken = default)
    {
        var ws = GetWebSocket(connection);

        var buffer = new byte[65536];
        var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

        if (result.MessageType == WebSocketMessageType.Close)
        {
            throw new InvalidOperationException("DERP connection closed by server");
        }

        var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
        var packet = JsonSerializer.Deserialize<DerpWirePacket>(json, _options.JsonOptions);

        if (packet?.Type == DerpWirePacketType.ReceivePacket && packet.Data != null)
        {
            var data = Convert.FromBase64String(packet.Data);
            return new DerpPacket
            {
                SenderPublicKey = packet.PeerPublicKey ?? string.Empty,
                Data = data,
                ReceivedAt = DateTime.UtcNow
            };
        }

        // Handle other packet types (keepalive, region info, etc.)
        _logger.LogTrace("Received DERP packet type: {Type}", packet?.Type);
        return new DerpPacket
        {
            SenderPublicKey = string.Empty,
            Data = Array.Empty<byte>(),
            ReceivedAt = DateTime.UtcNow
        };
    }

    /// <inheritdoc />
    public Task DisconnectAsync(DerpConnection connection, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Disconnecting DERP connection: {Connection}", connection);

        lock (_lock)
        {
            if (_connections.TryGetValue(connection, out var ws))
            {
                _connections.Remove(connection);
                _ = ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", cancellationToken);
                ws.Dispose();
            }

            if (_receiveCts.TryGetValue(connection, out var cts))
            {
                _receiveCts.Remove(connection);
                cts.Cancel();
                cts.Dispose();
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public string GetPublicKey(string privateKey)
    {
        // TODO: Implement X25519 public key derivation
        // For now, return a placeholder
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"pubkey-from-{privateKey[..Math.Min(8, privateKey.Length)]}"));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DerpRegion>> GetRegionsAsync(string controlPlaneUrl, CancellationToken cancellationToken = default)
    {
        // TODO: Query control plane for DERP region map
        // GET {controlPlaneUrl}/derp/map
        await Task.Delay(10, cancellationToken);

        return Array.Empty<DerpRegion>();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var connection in _connections.Keys)
        {
            try
            {
                DisconnectAsync(connection, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch { }
        }
        _connections.Clear();
    }

    private async Task<DerpConnection> ConnectToServerAsync(string serverUrl, string clientPrivateKey, CancellationToken cancellationToken)
    {
        // Convert https:// to wss:// for WebSocket
        var wsUrl = serverUrl.Replace("https://", "wss://").Replace("http://", "ws://");
        if (!wsUrl.EndsWith("/"))
            wsUrl += "/";

        // DERP WebSocket endpoint
        wsUrl += "derp";

        var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("User-Agent", $"UzakEkran-Agent/{_options.Version}");

        await ws.ConnectAsync(new Uri(wsUrl), cancellationToken);

        // Authenticate with DERP server
        var authPacket = new DerpWirePacket
        {
            Type = DerpWirePacketType.Auth,
            ClientPrivateKey = clientPrivateKey
        };

        var authJson = JsonSerializer.Serialize(authPacket, _options.JsonOptions);
        var authBytes = Encoding.UTF8.GetBytes(authJson);
        await ws.SendAsync(new ArraySegment<byte>(authBytes), WebSocketMessageType.Text, true, cancellationToken);

        // Wait for auth response
        var buffer = new byte[4096];
        var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
        var responseJson = Encoding.UTF8.GetString(buffer, 0, result.Count);
        var response = JsonSerializer.Deserialize<DerpWirePacket>(responseJson, _options.JsonOptions);

        if (response?.Type != DerpWirePacketType.AuthResponse || response.Error != null)
        {
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Auth failed", cancellationToken);
            throw new InvalidOperationException($"DERP authentication failed: {response?.Error ?? "Unknown error"}");
        }

        var connection = new DerpConnection((nint)ws.GetHashCode());

        lock (_lock)
        {
            _connections[connection] = ws;
            _receiveCts[connection] = new CancellationTokenSource();
        }

        return connection;
    }

    private ClientWebSocket GetWebSocket(DerpConnection connection)
    {
        lock (_lock)
        {
            if (!_connections.TryGetValue(connection, out var ws))
                throw new ArgumentException($"Invalid DERP connection: {connection}", nameof(connection));
            return ws;
        }
    }
}

/// <summary>
/// DERP wire protocol packet types.
/// </summary>
internal enum DerpWirePacketType
{
    Auth = 0,
    AuthResponse = 1,
    SendPacket = 2,
    ReceivePacket = 3,
    Keepalive = 4,
    RegionMap = 5,
    Error = 6
}

/// <summary>
/// DERP wire protocol packet (JSON serialization).
/// </summary>
internal sealed class DerpWirePacket
{
    public DerpWirePacketType Type { get; set; }
    public string? ClientPrivateKey { get; set; }
    public string? PeerPublicKey { get; set; }
    public string? Data { get; set; } // Base64 encoded
    public string? Error { get; set; }
    public DerpRegionInfo? Region { get; set; }
}

/// <summary>
/// DERP region information from wire protocol.
/// </summary>
internal sealed class DerpRegionInfo
{
    public string RegionId { get; set; } = string.Empty;
    public string RegionName { get; set; } = string.Empty;
    public string[] Servers { get; set; } = Array.Empty<string>();
    public bool IsDefault { get; set; }
    public int LatencyMs { get; set; }
}

/// <summary>
/// Native DERP library P/Invoke signatures (for Go/Rust cdylib integration).
/// </summary>
/// <remarks>
/// This would be implemented when the native library is available.
/// Go example (compile as cdylib):
///   //export DerpConnect
///   func DerpConnect(servers *C.char, clientKey *C.char) C.DerpHandle { ... }
///   //export DerpSendPacket
///   func DerpSendPacket(handle C.DerpHandle, peerKey *C.char, data *C.uchar, len C.int) C.int { ... }
///   //export DerpReceive
///   func DerpReceive(handle C.DerpHandle, buf *C.uchar, maxLen C.int) C.int { ... }
///   //export DerpDisconnect
///   func DerpDisconnect(handle C.DerpHandle) { ... }
/// </remarks>
internal static partial class DerpNative
{
    // Opaque handle from native library
    // public struct DerpNativeHandle { public nint Value; }

    // [DllImport("derp_client", CallingConvention = CallingConvention.Cdecl)]
    // public static extern DerpNativeHandle DerpConnect(string serversJson, string clientPrivateKey);

    // [DllImport("derp_client", CallingConvention = CallingConvention.Cdecl)]
    // public static extern int DerpSendPacket(DerpNativeHandle handle, string peerPublicKey, byte[] data, int length);

    // [DllImport("derp_client", CallingConvention = CallingConvention.Cdecl)]
    // public static extern int DerpReceive(DerpNativeHandle handle, byte[] buffer, int maxLength, out string senderPublicKey);

    // [DllImport("derp_client", CallingConvention = CallingConvention.Cdecl)]
    // public static extern void DerpDisconnect(DerpNativeHandle handle);

    // [DllImport("derp_client", CallingConvention = CallingConvention.Cdecl)]
    // public static extern void DerpFreeString(nint ptr);
}