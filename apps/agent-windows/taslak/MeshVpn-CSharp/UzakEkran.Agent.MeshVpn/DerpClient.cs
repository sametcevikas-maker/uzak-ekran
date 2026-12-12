using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// DERP (Designated Encrypted Relay for Packets) client.
/// Connects to DERP relay servers over mTLS WebSocket for packet relay when direct P2P fails.
/// </summary>
public sealed class DerpClient : IDisposable, IAsyncDisposable
{
    private readonly ILogger<DerpClient> _logger;
    private readonly DerpConfig _config;
    private readonly MeshVpnConfig _meshConfig;
    private readonly ConcurrentDictionary<string, DerpConnection> _connections = new();
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _healthCheckTask;
    private volatile bool _disposed;

    public event Action<string, byte[]>? PacketReceived; // peerPublicKey, packet
    public event Action<string>? Connected; // server region
    public event Action<string>? Disconnected; // server region

    public DerpClient(
        ILogger<DerpClient> logger,
        IOptions<DerpConfig> config,
        IOptions<MeshVpnConfig> meshConfig)
    {
        _logger = logger;
        _config = config.Value;
        _meshConfig = meshConfig.Value;

        _healthCheckTask = Task.Run(HealthCheckLoopAsync, _cts.Token);
        _logger.LogInformation("DerpClient initialized with {Count} servers", _config.Servers.Count);
    }

    /// <summary>
    /// Sends a packet to a peer via DERP relay.
    /// </summary>
    public async Task SendAsync(string peerPublicKeyBase64, byte[] packet)
    {
        if (!_config.Enabled)
        {
            _logger.LogDebug("DERP disabled, dropping packet for {Peer}", peerPublicKeyBase64[..Math.Min(8, peerPublicKeyBase64.Length)] + "...");
            return;
        }

        var connection = await GetBestConnectionAsync();
        if (connection == null)
        {
            _logger.LogWarning("No DERP connection available for {Peer}", peerPublicKeyBase64[..Math.Min(8, peerPublicKeyBase64.Length)] + "...");
            return;
        }

        await connection.SendPacketAsync(peerPublicKeyBase64, packet);
    }

    /// <summary>
    /// Gets or creates the best DERP connection (lowest latency, healthy).
    /// </summary>
    private async Task<DerpConnection?> GetBestConnectionAsync()
    {
        await _connectionLock.WaitAsync(_cts.Token);
        try
        {
            // Find healthy connection with lowest latency
            var best = _connections.Values
                .Where(c => c.IsHealthy && c.State == WebSocketState.Open)
                .OrderBy(c => c.AverageLatencyMs)
                .FirstOrDefault();

            if (best != null) return best;

            // No healthy connection, try to connect to servers in priority order
            var servers = _config.Servers
                .OrderByDescending(s => s.Weight)
                .ThenBy(s => s.Region)
                .ToList();

            foreach (var server in servers)
            {
                if (_connections.TryGetValue(server.Region, out var existing))
                {
                    if (existing.State == WebSocketState.Connecting)
                    {
                        // Wait for connection to complete
                        try { await existing.ConnectTask; } catch { }
                        if (existing.State == WebSocketState.Open) return existing;
                    }
                    continue;
                }

                var connection = new DerpConnection(_logger, server, _meshConfig, _config);
                connection.PacketReceived += OnPacketReceived;
                connection.Connected += () => Connected?.Invoke(server.Region);
                connection.Disconnected += () => Disconnected?.Invoke(server.Region);

                _connections[server.Region] = connection;
                _ = connection.ConnectAsync(_cts.Token);

                // Wait briefly for connection
                try { await connection.ConnectTask.WaitAsync(TimeSpan.FromSeconds(5), _cts.Token); } catch { }

                if (connection.State == WebSocketState.Open)
                {
                    return connection;
                }
            }

            return null;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private void OnPacketReceived(string peerPublicKey, byte[] packet)
    {
        PacketReceived?.Invoke(peerPublicKey, packet);
    }

    /// <summary>
    /// Periodic health check for all DERP connections.
    /// </summary>
    private async Task HealthCheckLoopAsync()
    {
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_config.HealthCheckIntervalSec), _cts.Token);

                foreach (var connection in _connections.Values)
                {
                    if (connection.State == WebSocketState.Open)
                    {
                        await connection.SendPingAsync();
                    }
                    else if (connection.State == WebSocketState.Closed || connection.State == WebSocketState.Aborted)
                    {
                        _logger.LogDebug("DERP connection to {Region} is closed, will reconnect on next send", connection.Server.Region);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in DERP health check loop");
            }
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

        try
        {
            await Task.WhenAny(_healthCheckTask, Task.Delay(2000));
        }
        catch { }

        foreach (var connection in _connections.Values)
        {
            await connection.DisposeAsync();
        }
        _connections.Clear();

        _connectionLock.Dispose();
        _cts.Dispose();
    }
}

/// <summary>
/// Individual DERP server connection over WebSocket (mTLS).
/// </summary>
internal sealed class DerpConnection : IAsyncDisposable
{
    private readonly ILogger _logger;
    private readonly DerpServer _server;
    private readonly MeshVpnConfig _meshConfig;
    private readonly DerpConfig _derpConfig;
    private ClientWebSocket? _webSocket;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private readonly TaskCompletionSource<bool> _connectTcs = new();
    private volatile bool _disposed;

    public event Action<string, byte[]>? PacketReceived;
    public event Action? Connected;
    public event Action? Disconnected;

    public DerpServer Server => _server;
    public WebSocketState State => _webSocket?.State ?? WebSocketState.None;
    public int AverageLatencyMs { get; private set; } = 0;
    public bool IsHealthy => State == WebSocketState.Open && AverageLatencyMs < 5000;
    public Task ConnectTask => _connectTcs.Task;

    public DerpConnection(ILogger logger, DerpServer server, MeshVpnConfig meshConfig, DerpConfig derpConfig)
    {
        _logger = logger;
        _server = server;
        _meshConfig = meshConfig;
        _derpConfig = derpConfig;
        _receiveTask = Task.Run(ReceiveLoopAsync, _cts.Token);
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_webSocket?.State == WebSocketState.Open)
        {
            _connectTcs.TrySetResult(true);
            return;
        }

        try
        {
            _webSocket = new ClientWebSocket();

            // Configure mTLS - in production, validate server certificate
            _webSocket.Options.RemoteCertificateValidationCallback = ValidateServerCertificate;

            var uri = new Uri($"{_server.Protocol}://{_server.Host}:{_server.Port}/derp");
            _logger.LogInformation("Connecting to DERP server {Region} at {Uri}", _server.Region, uri);

            await _webSocket.ConnectAsync(uri, cancellationToken);

            // Send authentication/init message
            var initMsg = CreateInitMessage();
            await _webSocket.SendAsync(
                new ArraySegment<byte>(Encoding.UTF8.GetBytes(initMsg)),
                WebSocketMessageType.Text,
                true,
                cancellationToken);

            _logger.LogInformation("Connected to DERP server {Region}", _server.Region);
            _connectTcs.TrySetResult(true);
            Connected?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to DERP server {Region}", _server.Region);
            _connectTcs.TrySetException(ex);
        }
    }

    private bool ValidateServerCertificate(object sender, X509Certificate? certificate, X509Chain? chain, System.Net.Security.SslPolicyErrors sslPolicyErrors)
    {
        // Check for certificate chain errors
        if (sslPolicyErrors != System.Net.Security.SslPolicyErrors.None)
        {
            _logger.LogWarning("DERP server certificate validation error: {Errors}", sslPolicyErrors);

            // In strict mode, reject on any SSL policy errors
            if (_derpConfig.StrictCertificateValidation == true)
            {
                _logger.LogError("Strict certificate validation enabled, rejecting connection");
                return false;
            }
        }

        // Certificate pinning: validate server public key matches pinned key
        if (!string.IsNullOrEmpty(_server.PublicKey) && certificate is X509Certificate2 cert2)
        {
            try
            {
                // Get the server's public key from the certificate
                var serverPublicKey = cert2.GetPublicKey();

                // For ECDSA certificates, the public key is in X9.62 format (uncompressed point)
                // We need to extract the raw public key bytes
                var pinnedKeyBytes = Convert.FromBase64String(_server.PublicKey);

                // Compare the public key
                if (!ComparePublicKeys(serverPublicKey, pinnedKeyBytes))
                {
                    _logger.LogError("DERP server public key mismatch! Expected: {Expected}, Got: {Actual}",
                        _server.PublicKey,
                        Convert.ToBase64String(serverPublicKey));
                    return false;
                }

                _logger.LogDebug("DERP server public key validated successfully for {Region}", _server.Region);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate DERP server public key for {Region}", _server.Region);
                if (_derpConfig.StrictCertificateValidation == true)
                {
                    return false;
                }
            }
        }
        else if (!string.IsNullOrEmpty(_server.PublicKey))
        {
            _logger.LogWarning("DERP server {Region} has pinned key but certificate is not X509Certificate2", _server.Region);
            if (_derpConfig.StrictCertificateValidation == true)
            {
                return false;
            }
        }

        // Validate certificate chain if chain is provided and we have X509Certificate2
        if (chain != null && certificate is X509Certificate2 cert2ForChain)
        {
            if (!chain.Build(cert2ForChain))
            {
                _logger.LogWarning("DERP server certificate chain validation failed");
                if (_derpConfig.StrictCertificateValidation == true)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool ComparePublicKeys(byte[] certPublicKey, byte[] pinnedPublicKey)
    {
        // Handle different key formats
        // X.509 ECDSA public key is typically in X9.62 format (0x04 + X + Y)
        // Pinned key is raw 32 bytes (X25519) or 64 bytes (uncompressed P-256)

        if (certPublicKey.Length == pinnedPublicKey.Length)
        {
            return CryptographicOperations.FixedTimeEquals(certPublicKey, pinnedPublicKey);
        }

        // If cert key is X9.62 format (1 + 64 bytes for P-256) and pinned is raw (64 bytes)
        if (certPublicKey.Length == 65 && certPublicKey[0] == 0x04 && pinnedPublicKey.Length == 64)
        {
            var rawKey = certPublicKey.AsSpan(1, 64);
            return CryptographicOperations.FixedTimeEquals(rawKey, pinnedPublicKey);
        }

        // If cert key is raw and pinned is X9.62
        if (pinnedPublicKey.Length == 65 && pinnedPublicKey[0] == 0x04 && certPublicKey.Length == 64)
        {
            var rawKey = pinnedPublicKey.AsSpan(1, 64);
            return CryptographicOperations.FixedTimeEquals(certPublicKey, rawKey);
        }

        return false;
    }

    private string CreateInitMessage()
    {
        var msg = new
        {
            type = "init",
            public_key = _meshConfig.PublicKey,
            node_id = _meshConfig.NodeId,
            version = 1
        };
        return JsonSerializer.Serialize(msg);
    }

    public async Task SendPacketAsync(string peerPublicKey, byte[] packet)
    {
        if (_webSocket?.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("DERP connection not open");
        }

        // DERP frame format:
        // [type:1][peer_key_len:2][peer_key:32][data_len:4][data:n]
        var frame = new byte[1 + 2 + 32 + 4 + packet.Length];
        var offset = 0;

        frame[offset++] = 0x02; // Packet type
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(offset, 2), 32);
        offset += 2;
        var peerKey = Convert.FromBase64String(peerPublicKey);
        peerKey.CopyTo(frame, offset);
        offset += 32;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(offset, 4), (uint)packet.Length);
        offset += 4;
        packet.CopyTo(frame, offset);

        await _webSocket.SendAsync(
            new ArraySegment<byte>(frame),
            WebSocketMessageType.Binary,
            true,
            _cts.Token);
    }

    public async Task SendPingAsync()
    {
        if (_webSocket?.State != WebSocketState.Open) return;

        var start = DateTimeOffset.UtcNow;
        var pingMsg = JsonSerializer.Serialize(new { type = "ping", timestamp = start.ToUnixTimeMilliseconds() });

        try
        {
            await _webSocket.SendAsync(
                new ArraySegment<byte>(Encoding.UTF8.GetBytes(pingMsg)),
                WebSocketMessageType.Text,
                true,
                _cts.Token);

            // Latency will be calculated on pong response
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send ping to DERP {Region}", _server.Region);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[8192];
        while (!_cts.Token.IsCancellationRequested && _webSocket?.State == WebSocketState.Open)
        {
            try
            {
                var result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _logger.LogInformation("DERP server {Region} closed connection", _server.Region);
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    HandleTextMessage(buffer, result.Count);
                }
                else if (result.MessageType == WebSocketMessageType.Binary)
                {
                    HandleBinaryMessage(buffer, result.Count);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error receiving from DERP {Region}", _server.Region);
                break;
            }
        }

        _logger.LogInformation("DERP receive loop ended for {Region}", _server.Region);
        Disconnected?.Invoke();
    }

    private void HandleTextMessage(byte[] buffer, int count)
    {
        var text = Encoding.UTF8.GetString(buffer, 0, count);
        try
        {
            var doc = JsonDocument.Parse(text);
            var type = doc.RootElement.GetProperty("type").GetString();

            switch (type)
            {
                case "pong":
                    var serverTime = doc.RootElement.GetProperty("timestamp").GetInt64();
                    var rtt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - serverTime;
                    AverageLatencyMs = (AverageLatencyMs * 3 + (int)rtt) / 4; // EMA
                    break;
                case "peer_connected":
                    _logger.LogDebug("DERP: Peer connected notification");
                    break;
                case "peer_disconnected":
                    _logger.LogDebug("DERP: Peer disconnected notification");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse DERP text message");
        }
    }

    private void HandleBinaryMessage(byte[] buffer, int count)
    {
        if (count < 1 + 2 + 32 + 4) return; // Minimum frame size

        var offset = 0;
        var frameType = buffer[offset++];

        if (frameType != 0x02) return; // Only handle packet frames

        var peerKeyLen = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset, 2));
        offset += 2;

        if (peerKeyLen != 32 || count < offset + 32 + 4) return;

        var peerKey = buffer.AsSpan(offset, 32);
        offset += 32;

        var dataLen = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(offset, 4));
        offset += 4;

        if (count < offset + dataLen) return;

        var packet = buffer.AsSpan(offset, (int)dataLen).ToArray();
        var peerPublicKey = Convert.ToBase64String(peerKey);

        PacketReceived?.Invoke(peerPublicKey, packet);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();

        try
        {
            if (_webSocket?.State == WebSocketState.Open)
            {
                await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client disconnect", CancellationToken.None);
            }
        }
        catch { }

        _webSocket?.Dispose();
        _webSocket = null;

        try { await Task.WhenAny(_receiveTask, Task.Delay(1000)); } catch { }
        _cts.Dispose();
    }
}