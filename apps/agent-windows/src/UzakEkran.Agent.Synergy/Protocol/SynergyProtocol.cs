using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Synergy.Models;

namespace UzakEkran.Agent.Synergy.Protocol;

/// <summary>
/// Handles Synergy protocol message serialization and deserialization
/// </summary>
public sealed class SynergyProtocol
{
    private readonly ILogger<SynergyProtocol> _logger;
    private const int PROTOCOL_VERSION = 2;
    private const int MESSAGE_ID_LENGTH = 36;

    /// <summary>
    /// JSON settings of the wire format: camelCase property names (what the panel
    /// sends), read case-insensitively, compact.
    /// </summary>
    public static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// Parses a message payload with <see cref="WireOptions"/>. Returns null when
    /// the JSON is invalid. Use this instead of JsonSerializer's defaults, which
    /// are case-sensitive and would leave every camelCase field empty.
    /// </summary>
    public static T? ParsePayload<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, WireOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="ParsePayload{T}(string)"/>
    public static T? ParsePayload<T>(ReadOnlySpan<byte> utf8Json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(utf8Json, WireOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public SynergyProtocol(ILogger<SynergyProtocol> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Serializes a Synergy message to bytes
    /// </summary>
    public byte[] Serialize<T>(SynergyMessageType type, T payload, string? messageId = null)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload, WireOptions);
            var payloadBytes = Encoding.UTF8.GetBytes(json);

            var msgId = messageId ?? Guid.NewGuid().ToString();
            // NUL padding, like the panel; ids longer than 36 bytes are cut.
            var msgIdBytes = new byte[MESSAGE_ID_LENGTH];
            var idBytes = Encoding.UTF8.GetBytes(msgId);
            Array.Copy(idBytes, msgIdBytes, Math.Min(idBytes.Length, MESSAGE_ID_LENGTH));

            // Format: version(1) + type(1) + payloadLength(4) + messageId(36) + payload
            var buffer = new byte[1 + 1 + 4 + 36 + payloadBytes.Length];
            var offset = 0;

            buffer[offset++] = (byte)PROTOCOL_VERSION;
            buffer[offset++] = (byte)type;

            // Payload length (big-endian)
            buffer[offset++] = (byte)(payloadBytes.Length >> 24);
            buffer[offset++] = (byte)(payloadBytes.Length >> 16);
            buffer[offset++] = (byte)(payloadBytes.Length >> 8);
            buffer[offset++] = (byte)payloadBytes.Length;

            // Message ID (36 bytes)
            Array.Copy(msgIdBytes, 0, buffer, offset, 36);
            offset += 36;

            // Payload
            Array.Copy(payloadBytes, 0, buffer, offset, payloadBytes.Length);

            return buffer;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to serialize message type {Type}", type);
            throw;
        }
    }

    /// <summary>
    /// Deserializes bytes to a Synergy message
    /// </summary>
    public (SynergyMessageType Type, object Payload, string MessageId)? Deserialize(byte[] data)
    {
        try
        {
            if (data.Length < 42) // version(1) + type(1) + length(4) + msgId(36)
            {
                _logger.LogWarning("Received message too short: {Length} bytes", data.Length);
                return null;
            }

            var version = data[0];
            if (version != PROTOCOL_VERSION)
            {
                _logger.LogWarning("Unsupported protocol version: {Version}", version);
                return null;
            }

            var type = (SynergyMessageType)data[1];

            // Read payload length (big-endian)
            var payloadLength = (data[2] << 24) | (data[3] << 16) | (data[4] << 8) | data[5];

            if (payloadLength < 0 || data.Length < 42 + payloadLength)
            {
                _logger.LogWarning("Message payload truncated: expected {Expected}, got {Actual}",
                    42 + payloadLength, data.Length);
                return null;
            }

            // Read message ID (36 bytes)
            var msgIdBytes = new byte[36];
            Array.Copy(data, 6, msgIdBytes, 0, 36);
            var messageId = Encoding.UTF8.GetString(msgIdBytes, 0, 36).TrimEnd('\0', ' ');

            // Read payload
            var payloadBytes = new byte[payloadLength];
            Array.Copy(data, 42, payloadBytes, 0, payloadLength);
            var payloadJson = Encoding.UTF8.GetString(payloadBytes);

            // Reject payloads that are not JSON at all.
            try
            {
                using var _ = JsonDocument.Parse(payloadBytes);
            }
            catch (JsonException)
            {
                _logger.LogWarning("Synergy message {Type} has an invalid JSON payload", type);
                return null;
            }

            return (type, payloadJson, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deserialize message");
            return null;
        }
    }

    /// <summary>
    /// Creates a cursor position message
    /// </summary>
    public byte[] CreateCursorPosition(string screenId, int x, int y)
    {
        var payload = new
        {
            screenId,
            x,
            y,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        return Serialize(SynergyMessageType.CursorPosition, payload);
    }

    /// <summary>
    /// Creates a cursor warp message
    /// </summary>
    public byte[] CreateCursorWarp(string targetScreenId, int x, int y, bool relative, string sourceScreenId)
    {
        var payload = new
        {
            targetScreenId,
            x,
            y,
            relative,
            sourceScreenId
        };
        return Serialize(SynergyMessageType.CursorWarp, payload);
    }

    /// <summary>
    /// Creates a screen switch message
    /// </summary>
    public byte[] CreateScreenSwitch(string fromScreenId, string toScreenId, string edge, int warpX, int warpY)
    {
        var payload = new
        {
            fromScreenId,
            toScreenId,
            edge,
            warpPosition = new { x = warpX, y = warpY }
        };
        return Serialize(SynergyMessageType.ScreenSwitch, payload);
    }

    /// <summary>
    /// Creates a key event message
    /// </summary>
    public byte[] CreateKeyEvent(int keyCode, List<string> modifiers, bool down)
    {
        var payload = new
        {
            keyCode,
            modifiers,
            down,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        return Serialize(SynergyMessageType.KeyEvent, payload);
    }

    /// <summary>
    /// Creates a layout sync message
    /// </summary>
    public byte[] CreateLayoutSync(UzakEkran.Agent.Synergy.Models.ScreenLayout layout)
    {
        var payload = new { layout };
        return Serialize(SynergyMessageType.LayoutSync, payload);
    }

    /// <summary>
    /// Creates a config update message
    /// </summary>
    public byte[] CreateConfigUpdate(UzakEkran.Agent.Synergy.Models.SynergyConfig config)
    {
        var payload = new { config };
        return Serialize(SynergyMessageType.ConfigUpdate, payload);
    }

    /// <summary>
    /// Creates a heartbeat message
    /// </summary>
    public byte[] CreateHeartbeat(string clientId)
    {
        var payload = new
        {
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            clientId
        };
        return Serialize(SynergyMessageType.Heartbeat, payload);
    }

    /// <summary>
    /// Creates an acknowledgment message
    /// </summary>
    public byte[] CreateAck(string originalMessageId, bool success, string? error = null)
    {
        var payload = new
        {
            originalMessageId,
            success,
            error
        };
        return Serialize(SynergyMessageType.Ack, payload);
    }

    /// <summary>
    /// Creates an error message
    /// </summary>
    public byte[] CreateError(string code, string message, object? details = null)
    {
        var payload = new
        {
            code,
            message,
            details
        };
        return Serialize(SynergyMessageType.Error, payload);
    }
}

/// <summary>
/// Message handler delegate
/// </summary>
public delegate Task MessageHandler(byte[] payload, string messageId);

/// <summary>
/// Routes incoming messages to registered handlers
/// </summary>
public sealed class SynergyMessageRouter
{
    private readonly Dictionary<SynergyMessageType, List<Func<byte[], string, Task>>> _handlers = new();
    private Func<byte[], string, Task>? _defaultHandler;

    public SynergyMessageRouter()
    {
        foreach (SynergyMessageType type in Enum.GetValues(typeof(SynergyMessageType)))
        {
            _handlers[type] = new List<Func<byte[], string, Task>>();
        }
    }

    /// <summary>
    /// Registers a handler for a message type
    /// </summary>
    public void On(SynergyMessageType type, Func<byte[], string, Task> handler)
    {
        if (_handlers.ContainsKey(type))
        {
            _handlers[type].Add(handler);
        }
    }

    /// <summary>
    /// Removes a handler
    /// </summary>
    public void Off(SynergyMessageType type, Func<byte[], string, Task> handler)
    {
        if (_handlers.ContainsKey(type))
        {
            _handlers[type].Remove(handler);
        }
    }

    /// <summary>
    /// Sets default handler for unhandled types
    /// </summary>
    public void SetDefaultHandler(Func<byte[], string, Task> handler)
    {
        _defaultHandler = handler;
    }

    /// <summary>
    /// Routes a message to its handlers
    /// </summary>
    public async Task RouteAsync(SynergyMessageType type, byte[] payload, string messageId)
    {
        if (_handlers.TryGetValue(type, out var handlers))
        {
            var tasks = handlers.Select(h => h(payload, messageId));
            await Task.WhenAll(tasks);
        }
        else if (_defaultHandler != null)
        {
            await _defaultHandler(payload, messageId);
        }
    }

    /// <summary>
    /// Clears all handlers
    /// </summary>
    public void Clear()
    {
        foreach (var list in _handlers.Values)
        {
            list.Clear();
        }
        _defaultHandler = null;
    }
}