using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn.Crypto;

/// <summary>
/// WireGuard transport encryption with replay protection.
/// Handles packet encryption/decryption using ChaCha20-Poly1305
/// and maintains a sliding window for replay attack prevention.
/// </summary>
public sealed class TransportEncryption : IDisposable
{
    private readonly ILogger<TransportEncryption> _logger;
    private readonly MeshVpnSecurityConfig _config;
    private readonly KeyRotationService _keyRotation;

    // Sending state
    private uint _sendCounter = 0;
    private byte[]? _sendingKey;
    private string _sendingKeyId = string.Empty;

    // Receiving state (per peer)
    private readonly ConcurrentDictionary<string, PeerReceiveState> _peerStates = new();

    // Key rotation tracking
    private readonly object _keyLock = new();

    public TransportEncryption(
        ILogger<TransportEncryption> logger,
        KeyRotationService keyRotation,
        IOptions<MeshVpnSecurityConfig> config)
    {
        _logger = logger;
        _keyRotation = keyRotation;
        _config = config.Value;
    }

    /// <summary>
    /// Initializes the transport encryption with the current sending key.
    /// </summary>
    public void Initialize(byte[] sendingKey, string keyId = "current")
    {
        lock (_keyLock)
        {
            _sendingKey = sendingKey;
            _sendingKeyId = keyId;
            _sendCounter = 0;
            _logger.LogDebug("Transport encryption initialized with key {KeyId}", keyId);
        }
    }

    /// <summary>
    /// Updates the sending key (called after key rotation).
    /// </summary>
    public void UpdateSendingKey(byte[] newSendingKey, string newKeyId)
    {
        lock (_keyLock)
        {
            _sendingKey = newSendingKey;
            _sendingKeyId = newKeyId;
            _sendCounter = 0; // Reset counter with new key
            _logger.LogInformation("Sending key updated to {KeyId}", newKeyId);
        }
    }

    /// <summary>
    /// Registers a peer for receiving packets.
    /// </summary>
    public void RegisterPeer(string peerId, byte[] receivingKey, string keyId = "current")
    {
        var state = new PeerReceiveState
        {
            ReceivingKey = receivingKey,
            KeyId = keyId,
            ReplayWindow = new ReplayWindow(_config.ReplayWindowSize),
            LastReceivedCounter = 0
        };

        _peerStates.AddOrUpdate(peerId, state, (_, _) => state);
        _logger.LogDebug("Registered peer {PeerId} with receiving key {KeyId}", peerId, keyId);
    }

    /// <summary>
    /// Updates a peer's receiving key (after key rotation).
    /// </summary>
    public void UpdatePeerReceivingKey(string peerId, byte[] newReceivingKey, string newKeyId)
    {
        _peerStates.AddOrUpdate(peerId,
            _ => new PeerReceiveState
            {
                ReceivingKey = newReceivingKey,
                KeyId = newKeyId,
                ReplayWindow = new ReplayWindow(_config.ReplayWindowSize),
                LastReceivedCounter = 0
            },
            (_, state) =>
            {
                state.ReceivingKey = newReceivingKey;
                state.KeyId = newKeyId;
                state.ReplayWindow = new ReplayWindow(_config.ReplayWindowSize);
                state.LastReceivedCounter = 0;
                return state;
            });

        _logger.LogDebug("Updated peer {PeerId} receiving key to {KeyId}", peerId, newKeyId);
    }

    /// <summary>
    /// Removes a peer.
    /// </summary>
    public void UnregisterPeer(string peerId)
    {
        if (_peerStates.TryRemove(peerId, out var state))
        {
            _logger.LogDebug("Unregistered peer {PeerId}", peerId);
        }
    }

    /// <summary>
    /// Encrypts a packet for sending.
    /// Returns the encrypted packet with WireGuard transport header.
    /// </summary>
    public byte[] EncryptPacket(ReadOnlySpan<byte> plaintext, string? peerId = null)
    {
        byte[] sendingKey;
        string keyId;
        uint counter;

        lock (_keyLock)
        {
            if (_sendingKey == null)
                throw new InvalidOperationException("Transport encryption not initialized");

            sendingKey = _sendingKey;
            keyId = _sendingKeyId;
            counter = _sendCounter++;
        }

        // WireGuard transport message format:
        // type(1) + reserved(3) + receiver_index(4) + counter(8) + encrypted_data
        var headerSize = 1 + 3 + 4 + 8;
        var nonce = GetNonce(counter);

        // Encrypt with ChaCha20-Poly1305
        // Associated data = receiver_index (4 bytes) || counter (8 bytes) - but WireGuard uses empty AAD for transport
        var encrypted = WireGuardCrypto.Encrypt(sendingKey, nonce, plaintext, Array.Empty<byte>());

        var packet = new byte[headerSize + encrypted.Length];
        var offset = 0;

        packet[offset++] = WireGuardCrypto.MessageTypeTransport;
        offset += 3; // reserved

        // receiver_index - would be peer's sender index, use 0 for now
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(offset, 4), 0);
        offset += 4;

        // counter (64-bit)
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(offset, 8), (ulong)counter);
        offset += 8;

        // encrypted data
        encrypted.CopyTo(packet.AsSpan(offset));

        return packet;
    }

    /// <summary>
    /// Decrypts a received packet.
    /// Returns null if decryption fails or replay is detected.
    /// </summary>
    public byte[]? DecryptPacket(string peerId, ReadOnlySpan<byte> packet)
    {
        if (!_peerStates.TryGetValue(peerId, out var peerState))
        {
            _logger.LogWarning("Received packet from unknown peer: {PeerId}", peerId);
            return null;
        }

        // Minimum packet size: header(16) + auth_tag(16) = 32 bytes
        if (packet.Length < 32)
        {
            _logger.LogDebug("Packet too small from {PeerId}: {Length} bytes", peerId, packet.Length);
            return null;
        }

        var offset = 0;
        var messageType = packet[offset++];

        if (messageType != WireGuardCrypto.MessageTypeTransport)
        {
            _logger.LogDebug("Non-transport message type {Type} from {PeerId}", messageType, peerId);
            return null;
        }

        offset += 3; // reserved

        var receiverIndex = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(offset, 4));
        offset += 4;

        var counter = BinaryPrimitives.ReadUInt64LittleEndian(packet.Slice(offset, 8));
        offset += 8;

        var ciphertext = packet.Slice(offset);

        // Replay protection
        if (!peerState.ReplayWindow.CheckAndMark(counter))
        {
            _logger.LogWarning("Replay attack detected from {PeerId}: counter {Counter}", peerId, counter);
            return null;
        }

        // Strict replay protection: reject out-of-order packets
        if (_config.StrictReplayProtection && counter <= peerState.LastReceivedCounter)
        {
            _logger.LogWarning("Out-of-order packet from {PeerId}: counter {Counter} <= {LastCounter}",
                peerId, counter, peerState.LastReceivedCounter);
            return null;
        }

        try
        {
            var nonce = GetNonce((uint)counter); // Lower 32 bits for nonce
            var plaintext = WireGuardCrypto.Decrypt(
                peerState.ReceivingKey,
                nonce,
                ciphertext,
                Array.Empty<byte>());

            peerState.LastReceivedCounter = counter;
            return plaintext;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Decryption failed for packet from {PeerId} (counter: {Counter})", peerId, counter);
            return null;
        }
    }

    /// <summary>
    /// Decrypts a packet trying multiple keys (for key rotation transition).
    /// </summary>
    public byte[]? DecryptPacketWithKeyRotation(string peerId, ReadOnlySpan<byte> packet)
    {
        // Try current key first
        var result = DecryptPacket(peerId, packet);
        if (result != null)
            return result;

        // Try old keys from key rotation
        var validKeys = _keyRotation.GetValidKeyPairs();
        foreach (var keyPair in validKeys.Skip(1)) // Skip current key
        {
            // We would need to track which key was used for each peer
            // For now, this is a placeholder for the full implementation
            _logger.LogDebug("Would try old key {KeyId} for peer {PeerId}", keyPair.KeyId, peerId);
        }

        return null;
    }

    /// <summary>
    /// Gets the current send counter.
    /// </summary>
    public uint GetSendCounter()
    {
        lock (_keyLock)
        {
            return _sendCounter;
        }
    }

    /// <summary>
    /// Gets the current sending key ID.
    /// </summary>
    public string GetSendingKeyId()
    {
        lock (_keyLock)
        {
            return _sendingKeyId;
        }
    }

    /// <summary>
    /// Gets statistics for a peer.
    /// </summary>
    public PeerStats? GetPeerStats(string peerId)
    {
        if (_peerStates.TryGetValue(peerId, out var state))
        {
            return new PeerStats
            {
                PeerId = peerId,
                KeyId = state.KeyId,
                LastReceivedCounter = state.LastReceivedCounter,
                ReplayWindowSize = state.ReplayWindow.WindowSize,
                ReplayWindowBits = state.ReplayWindow.GetWindowBits()
            };
        }
        return null;
    }

    /// <summary>
    /// Generates a 96-bit nonce from a 32-bit counter.
    /// WireGuard uses: counter (32 bits) || 0 (64 bits).
    /// </summary>
    private static byte[] GetNonce(uint counter)
    {
        var nonce = new byte[WireGuardCrypto.NonceSize];
        BinaryPrimitives.WriteUInt32LittleEndian(nonce, counter);
        return nonce;
    }

    public void Dispose()
    {
        foreach (var state in _peerStates.Values)
        {
            WireGuardCrypto.SecureClear(state.ReceivingKey);
        }
        _peerStates.Clear();

        if (_sendingKey != null)
        {
            WireGuardCrypto.SecureClear(_sendingKey);
            _sendingKey = null;
        }
    }

    private class PeerReceiveState
    {
        public byte[] ReceivingKey { get; set; } = Array.Empty<byte>();
        public string KeyId { get; set; } = string.Empty;
        public ReplayWindow ReplayWindow { get; set; } = new(64);
        public ulong LastReceivedCounter { get; set; } = 0;
    }
}

/// <summary>
/// Sliding window replay protection (RFC 6479 / WireGuard style).
/// Uses a bitmap to track received packet counters.
/// </summary>
public sealed class ReplayWindow
{
    private readonly int _windowSize;
    private readonly ulong[] _bitmaps; // Multiple 64-bit words for large windows
    private ulong _topCounter = 0;
    private readonly object _lock = new();

    public int WindowSize { get; }

    public ReplayWindow(int windowSize = 64)
    {
        if (windowSize <= 0 || (windowSize & (windowSize - 1)) != 0)
            throw new ArgumentException("Window size must be a power of 2", nameof(windowSize));

        _windowSize = windowSize;
        WindowSize = windowSize;

        // Number of 64-bit words needed
        var wordCount = (windowSize + 63) / 64;
        _bitmaps = new ulong[wordCount];
    }

    /// <summary>
    /// Checks if a counter is valid (not replayed) and marks it as received.
    /// Returns true if the packet is accepted, false if it's a replay.
    /// </summary>
    public bool CheckAndMark(ulong counter)
    {
        lock (_lock)
        {
            // Counter must be > 0
            if (counter == 0)
                return false;

            // If counter is too old (below window), reject
            if (_topCounter >= (ulong)_windowSize && counter <= _topCounter - (ulong)_windowSize)
                return false;

            // If counter is in the future (beyond top), accept and advance window
            if (counter > _topCounter)
            {
                var advance = counter - _topCounter;
                AdvanceWindow(advance);
                _topCounter = counter;
                MarkBit(0); // Mark the new top bit
                return true;
            }

            // Counter is within window, check if already received
            var index = _topCounter - counter;
            if (index >= (ulong)_windowSize)
                return false; // Should not happen due to check above

            var wordIndex = (int)(index / 64);
            var bitIndex = (int)(index % 64);

            if (wordIndex >= _bitmaps.Length)
                return false;

            var mask = 1UL << bitIndex;
            if ((_bitmaps[wordIndex] & mask) != 0)
                return false; // Already received (replay)

            // Mark as received
            _bitmaps[wordIndex] |= mask;
            return true;
        }
    }

    private void AdvanceWindow(ulong advance)
    {
        if (advance >= (ulong)_windowSize)
        {
            // Advance more than window size - clear all
            Array.Clear(_bitmaps, 0, _bitmaps.Length);
            return;
        }

        var wordAdvance = (int)(advance / 64);
        var bitAdvance = (int)(advance % 64);

        if (wordAdvance > 0)
        {
            // Shift words
            for (int i = _bitmaps.Length - 1; i >= 0; i--)
            {
                var srcIndex = i - wordAdvance;
                if (srcIndex >= 0)
                {
                    _bitmaps[i] = _bitmaps[srcIndex];
                }
                else
                {
                    _bitmaps[i] = 0;
                }
            }
        }

        if (bitAdvance > 0)
        {
            // Shift bits within words
            for (int i = _bitmaps.Length - 1; i >= 0; i--)
            {
                var highBits = 0UL;
                if (i > 0)
                {
                    highBits = _bitmaps[i - 1] >> (64 - bitAdvance);
                }
                _bitmaps[i] = (_bitmaps[i] << bitAdvance) | highBits;
            }
        }
    }

    private void MarkBit(int bitIndex)
    {
        if (bitIndex >= 0 && bitIndex < 64 && _bitmaps.Length > 0)
        {
            _bitmaps[0] |= 1UL << bitIndex;
        }
    }

    /// <summary>
    /// Gets the current window bitmap as a 64-bit value (for windows up to 64).
    /// </summary>
    public ulong GetWindowBits()
    {
        lock (_lock)
        {
            return _bitmaps.Length > 0 ? _bitmaps[0] : 0;
        }
    }

    /// <summary>
    /// Resets the replay window.
    /// </summary>
    public void Reset()
    {
        lock (_lock)
        {
            Array.Clear(_bitmaps, 0, _bitmaps.Length);
            _topCounter = 0;
        }
    }
}

/// <summary>
/// Peer statistics for monitoring.
/// </summary>
public class PeerStats
{
    public string PeerId { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public ulong LastReceivedCounter { get; set; }
    public int ReplayWindowSize { get; set; }
    public ulong ReplayWindowBits { get; set; }
}