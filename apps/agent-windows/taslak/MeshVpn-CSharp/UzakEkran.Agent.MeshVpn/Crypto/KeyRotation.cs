using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn.Crypto;

/// <summary>
/// Manages automatic WireGuard key rotation with forward secrecy.
/// Implements a background service that rotates keys at configurable intervals.
/// </summary>
public sealed class KeyRotationService : BackgroundService
{
    private readonly ILogger<KeyRotationService> _logger;
    private readonly KeyManager _keyManager;
    private readonly MeshVpnSecurityConfig _config;
    private readonly IKeyRotationCallback? _callback;

    private Timer? _rotationTimer;
    private readonly ConcurrentDictionary<string, KeyPairInfo> _oldKeys = new();
    private readonly object _rotationLock = new();
    private DateTime _lastRotation = DateTime.MinValue;
    private long _rotationCount = 0;

    public KeyRotationService(
        ILogger<KeyRotationService> logger,
        KeyManager keyManager,
        IOptions<MeshVpnSecurityConfig> config,
        IKeyRotationCallback? callback = null)
    {
        _logger = logger;
        _keyManager = keyManager;
        _config = config.Value;
        _callback = callback;
    }

    /// <summary>
    /// Gets the current key pair info.
    /// </summary>
    public KeyPairInfo CurrentKeyPair => new()
    {
        PrivateKey = _keyManager.GetPrivateKey(),
        PublicKey = _keyManager.GetPublicKey(),
        CreatedAt = _lastRotation == DateTime.MinValue ? DateTime.UtcNow : _lastRotation,
        IsCurrent = true
    };

    /// <summary>
    /// Gets all valid key pairs (current + old keys within retention window).
    /// </summary>
    public IReadOnlyList<KeyPairInfo> GetValidKeyPairs()
    {
        var keys = new List<KeyPairInfo> { CurrentKeyPair };
        keys.AddRange(_oldKeys.Values.Where(k => k.ExpiresAt > DateTime.UtcNow).OrderByDescending(k => k.CreatedAt));
        return keys;
    }

    /// <summary>
    /// Gets the public key for a specific key ID (for peer verification).
    /// </summary>
    public byte[]? GetPublicKeyById(string keyId)
    {
        if (keyId == "current")
            return CurrentKeyPair.PublicKey;

        if (_oldKeys.TryGetValue(keyId, out var keyPair))
            return keyPair.PublicKey;

        return null;
    }

    /// <summary>
    /// Forces an immediate key rotation.
    /// </summary>
    public async Task<KeyRotationResult> ForceRotationAsync(CancellationToken cancellationToken = default)
    {
        lock (_rotationLock)
        {
            return RotateKeysInternal();
        }
    }

    /// <summary>
    /// Gets key rotation statistics.
    /// </summary>
    public KeyRotationStats GetStats()
    {
        return new KeyRotationStats
        {
            TotalRotations = Interlocked.Read(ref _rotationCount),
            LastRotationTime = _lastRotation,
            NextRotationTime = _lastRotation == DateTime.MinValue
                ? DateTime.UtcNow.AddHours(_config.KeyRotationIntervalHours)
                : _lastRotation.AddHours(_config.KeyRotationIntervalHours),
            ActiveKeyCount = 1 + _oldKeys.Count(k => k.Value.ExpiresAt > DateTime.UtcNow),
            ExpiredKeyCount = _oldKeys.Count(k => k.Value.ExpiresAt <= DateTime.UtcNow)
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_config.EnableKeyRotation || _config.KeyRotationIntervalHours <= 0)
        {
            _logger.LogInformation("Key rotation disabled");
            return;
        }

        _logger.LogInformation("Key rotation service started, interval: {Hours} hours", _config.KeyRotationIntervalHours);

        // Calculate initial delay
        var initialDelay = CalculateInitialDelay();
        _logger.LogDebug("First rotation scheduled in: {Delay}", initialDelay);

        _rotationTimer = new Timer(
            async _ => await RotateKeysAsync(stoppingToken),
            null,
            initialDelay,
            TimeSpan.FromHours(_config.KeyRotationIntervalHours));

        // Keep running until cancellation
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        finally
        {
            _rotationTimer?.Dispose();
            _rotationTimer = null;
        }
    }

    private TimeSpan CalculateInitialDelay()
    {
        var now = DateTime.UtcNow;

        // If we have a last rotation time, calculate next rotation
        if (_lastRotation != DateTime.MinValue)
        {
            var nextRotation = _lastRotation.AddHours(_config.KeyRotationIntervalHours);
            var delay = nextRotation - now;
            if (delay > TimeSpan.Zero)
                return delay;
        }

        // Otherwise, start from now
        return TimeSpan.FromHours(_config.KeyRotationIntervalHours);
    }

    private async Task RotateKeysAsync(CancellationToken cancellationToken)
    {
        try
        {
            KeyRotationResult result;
            lock (_rotationLock)
            {
                result = RotateKeysInternal();
            }

            if (result.Success)
            {
                _logger.LogInformation("Key rotation completed: {OldKeyId} -> {NewKeyId}",
                    result.OldKeyId, result.NewKeyId);

                // Notify callback
                if (_callback != null)
                {
                    try
                    {
                        await _callback.OnKeysRotatedAsync(result, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Key rotation callback failed");
                    }
                }
            }
            else
            {
                _logger.LogWarning("Key rotation failed: {Error}", result.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Key rotation error");
        }
    }

    private KeyRotationResult RotateKeysInternal()
    {
        try
        {
            var (oldPrivateKey, oldPublicKey, newPrivateKey, newPublicKey) = _keyManager.RotateKeys();

            var oldKeyId = Convert.ToHexString(oldPublicKey.AsSpan(0, 8)).ToLowerInvariant();
            var newKeyId = Convert.ToHexString(newPublicKey.AsSpan(0, 8)).ToLowerInvariant();

            // Store old key for replay protection during transition
            var oldKeyInfo = new KeyPairInfo
            {
                PrivateKey = oldPrivateKey,
                PublicKey = oldPublicKey,
                CreatedAt = _lastRotation == DateTime.MinValue ? DateTime.UtcNow.AddHours(-_config.KeyRotationIntervalHours) : _lastRotation,
                ExpiresAt = DateTime.UtcNow.AddHours(_config.KeyRotationIntervalHours * _config.MaxOldKeysRetained),
                IsCurrent = false,
                KeyId = oldKeyId
            };

            _oldKeys[oldKeyId] = oldKeyInfo;

            // Clean up expired keys
            CleanupExpiredKeys();

            _lastRotation = DateTime.UtcNow;
            Interlocked.Increment(ref _rotationCount);

            return new KeyRotationResult
            {
                Success = true,
                OldKeyId = oldKeyId,
                NewKeyId = newKeyId,
                RotatedAt = _lastRotation,
                OldPublicKey = oldPublicKey,
                NewPublicKey = newPublicKey
            };
        }
        catch (Exception ex)
        {
            return new KeyRotationResult
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    private void CleanupExpiredKeys()
    {
        var now = DateTime.UtcNow;
        var expiredKeys = _oldKeys
            .Where(k => k.Value.ExpiresAt <= now)
            .Select(k => k.Key)
            .ToList();

        foreach (var keyId in expiredKeys)
        {
            if (_oldKeys.TryRemove(keyId, out var keyPair))
            {
                // Securely clear the old private key
                WireGuardCrypto.SecureClear(keyPair.PrivateKey);
                _logger.LogDebug("Cleaned up expired key: {KeyId}", keyId);
            }
        }

        // Also enforce max count
        while (_oldKeys.Count > _config.MaxOldKeysRetained)
        {
            var oldest = _oldKeys.OrderBy(k => k.Value.CreatedAt).First();
            if (_oldKeys.TryRemove(oldest.Key, out var keyPair))
            {
                WireGuardCrypto.SecureClear(keyPair.PrivateKey);
                _logger.LogDebug("Removed oldest key due to max count: {KeyId}", oldest.Key);
            }
        }
    }

    public override void Dispose()
    {
        _rotationTimer?.Dispose();
        _rotationTimer = null;

        // Clear all old keys
        foreach (var kvp in _oldKeys)
        {
            WireGuardCrypto.SecureClear(kvp.Value.PrivateKey);
        }
        _oldKeys.Clear();

        base.Dispose();
    }
}

/// <summary>
/// Information about a key pair.
/// </summary>
public class KeyPairInfo
{
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public bool IsCurrent { get; set; }
    public string KeyId { get; set; } = string.Empty;
}

/// <summary>
/// Result of a key rotation operation.
/// </summary>
public class KeyRotationResult
{
    public bool Success { get; set; }
    public string OldKeyId { get; set; } = string.Empty;
    public string NewKeyId { get; set; } = string.Empty;
    public DateTime RotatedAt { get; set; }
    public byte[] OldPublicKey { get; set; } = Array.Empty<byte>();
    public byte[] NewPublicKey { get; set; } = Array.Empty<byte>();
    public string ErrorMessage { get; set; } = string.Empty;
}

/// <summary>
/// Key rotation statistics.
/// </summary>
public class KeyRotationStats
{
    public long TotalRotations { get; set; }
    public DateTime LastRotationTime { get; set; }
    public DateTime NextRotationTime { get; set; }
    public int ActiveKeyCount { get; set; }
    public int ExpiredKeyCount { get; set; }
}

/// <summary>
/// Callback interface for key rotation events.
/// </summary>
public interface IKeyRotationCallback
{
    Task OnKeysRotatedAsync(KeyRotationResult result, CancellationToken cancellationToken);
}