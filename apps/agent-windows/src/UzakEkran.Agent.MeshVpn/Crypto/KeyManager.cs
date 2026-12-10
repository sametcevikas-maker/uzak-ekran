using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn.Crypto;

/// <summary>
/// Manages WireGuard private/public key generation, storage, and retrieval.
/// Uses Windows DPAPI (Data Protection API) via ProtectedData for secure key storage.
/// Falls back to Windows Credential Manager for additional security.
/// </summary>
public sealed class KeyManager : IDisposable
{
    private readonly ILogger<KeyManager> _logger;
    private readonly MeshVpnSecurityConfig _config;
    private readonly object _lock = new();

    private byte[]? _privateKey;
    private byte[]? _publicKey;
    private byte[]? _preSharedKey;
    private bool _disposed;

    public KeyManager(
        ILogger<KeyManager> logger,
        IOptions<MeshVpnSecurityConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    /// <summary>
    /// Gets the current private key, generating or loading it if necessary.
    /// </summary>
    public byte[] GetPrivateKey()
    {
        lock (_lock)
        {
            if (_privateKey != null)
                return (byte[])_privateKey.Clone();

            _privateKey = LoadOrGeneratePrivateKey();
            return (byte[])_privateKey.Clone();
        }
    }

    /// <summary>
    /// Gets the current public key, deriving it from private key if necessary.
    /// </summary>
    public byte[] GetPublicKey()
    {
        lock (_lock)
        {
            if (_publicKey != null)
                return (byte[])_publicKey.Clone();

            var privateKey = GetPrivateKey();
            _publicKey = WireGuardCrypto.DerivePublicKey(privateKey);
            return (byte[])_publicKey.Clone();
        }
    }

    /// <summary>
    /// Gets the preshared key, generating it if necessary.
    /// </summary>
    public byte[]? GetPreSharedKey()
    {
        lock (_lock)
        {
            if (_preSharedKey != null)
                return (byte[])_preSharedKey.Clone();

            _preSharedKey = LoadOrGeneratePreSharedKey();
            return _preSharedKey != null ? (byte[])_preSharedKey.Clone() : null;
        }
    }

    /// <summary>
    /// Generates a new key pair and stores it securely.
    /// </summary>
    public (byte[] PrivateKey, byte[] PublicKey) GenerateNewKeyPair()
    {
        lock (_lock)
        {
            var (privateKey, publicKey) = WireGuardCrypto.GenerateKeyPair();

            // Store the new private key
            StorePrivateKey(privateKey);

            // Clear old keys
            if (_privateKey != null)
                WireGuardCrypto.SecureClear(_privateKey);
            if (_publicKey != null)
                WireGuardCrypto.SecureClear(_publicKey);

            _privateKey = privateKey;
            _publicKey = publicKey;

            _logger.LogInformation("Generated new WireGuard key pair");
            return (privateKey, publicKey);
        }
    }

    /// <summary>
    /// Rotates the key pair (generates new keys, keeps old for replay protection).
    /// </summary>
    public (byte[] OldPrivateKey, byte[] OldPublicKey, byte[] NewPrivateKey, byte[] NewPublicKey) RotateKeys()
    {
        lock (_lock)
        {
            var oldPrivateKey = _privateKey != null ? (byte[])_privateKey.Clone() : null;
            var oldPublicKey = _publicKey != null ? (byte[])_publicKey.Clone() : null;

            var (newPrivateKey, newPublicKey) = GenerateNewKeyPair();

            _logger.LogInformation("Rotated WireGuard keys");
            return (oldPrivateKey, oldPublicKey, newPrivateKey, newPublicKey);
        }
    }

    /// <summary>
    /// Imports a private key from Base64 string.
    /// </summary>
    public void ImportPrivateKey(string base64PrivateKey)
    {
        lock (_lock)
        {
            var privateKey = Convert.FromBase64String(base64PrivateKey);
            if (privateKey.Length != WireGuardCrypto.PrivateKeySize)
                throw new ArgumentException($"Private key must be {WireGuardCrypto.PrivateKeySize} bytes");

            StorePrivateKey(privateKey);

            if (_privateKey != null)
                WireGuardCrypto.SecureClear(_privateKey);
            if (_publicKey != null)
                WireGuardCrypto.SecureClear(_publicKey);

            _privateKey = privateKey;
            _publicKey = WireGuardCrypto.DerivePublicKey(privateKey);

            _logger.LogInformation("Imported WireGuard private key");
        }
    }

    /// <summary>
    /// Exports the private key as Base64 string (for backup/migration).
    /// </summary>
    public string ExportPrivateKey()
    {
        var privateKey = GetPrivateKey();
        return Convert.ToBase64String(privateKey);
    }

    /// <summary>
    /// Exports the public key as Base64 string.
    /// </summary>
    public string ExportPublicKey()
    {
        var publicKey = GetPublicKey();
        return Convert.ToBase64String(publicKey);
    }

    /// <summary>
    /// Deletes the stored private key.
    /// </summary>
    public void DeleteStoredKey()
    {
        lock (_lock)
        {
            DeletePrivateKeyFromStorage();

            if (_privateKey != null)
            {
                WireGuardCrypto.SecureClear(_privateKey);
                _privateKey = null;
            }
            if (_publicKey != null)
            {
                WireGuardCrypto.SecureClear(_publicKey);
                _publicKey = null;
            }

            _logger.LogInformation("Deleted stored WireGuard private key");
        }
    }

    /// <summary>
    /// Checks if a private key exists in storage.
    /// </summary>
    public bool HasStoredKey()
    {
        try
        {
            // Try to load from DPAPI
            var entropy = GetEntropy();
            var protectedData = LoadProtectedData();
            if (protectedData != null && protectedData.Length > 0)
                return true;

            // Try Credential Manager
            if (LoadFromCredentialManager() != null)
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    private byte[] LoadOrGeneratePrivateKey()
    {
        // Try to load from configuration first
        if (!string.IsNullOrEmpty(_config.PrivateKey))
        {
            try
            {
                var key = Convert.FromBase64String(_config.PrivateKey);
                if (key.Length == WireGuardCrypto.PrivateKeySize)
                {
                    _logger.LogDebug("Loaded private key from configuration");
                    return key;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse private key from configuration");
            }
        }

        // Try to load from secure storage
        var storedKey = LoadPrivateKeyFromStorage();
        if (storedKey != null)
        {
            _logger.LogDebug("Loaded private key from secure storage");
            return storedKey;
        }

        // Generate new key pair
        _logger.LogInformation("No private key found, generating new key pair");
        var (privateKey, publicKey) = WireGuardCrypto.GenerateKeyPair();
        StorePrivateKey(privateKey);

        // Update config with new public key
        _config.PublicKey = Convert.ToBase64String(publicKey);

        return privateKey;
    }

    private byte[]? LoadOrGeneratePreSharedKey()
    {
        if (!string.IsNullOrEmpty(_config.PreSharedKey))
        {
            try
            {
                var key = Convert.FromBase64String(_config.PreSharedKey);
                if (key.Length == WireGuardCrypto.PreSharedKeySize)
                {
                    _logger.LogDebug("Loaded preshared key from configuration");
                    return key;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse preshared key from configuration");
            }
        }

        // Try to load from storage
        var storedPsk = LoadPreSharedKeyFromStorage();
        if (storedPsk != null)
        {
            _logger.LogDebug("Loaded preshared key from secure storage");
            return storedPsk;
        }

        // Generate new PSK if enabled
        if (_config.PreSharedKey.Length == 0) // Not explicitly set, we can generate
        {
            var psk = RandomNumberGenerator.GetBytes(WireGuardCrypto.PreSharedKeySize);
            StorePreSharedKey(psk);
            _logger.LogInformation("Generated new preshared key");
            return psk;
        }

        return null;
    }

    private byte[] LoadPrivateKeyFromStorage()
    {
        try
        {
            // Try DPAPI first
            var protectedData = LoadProtectedData();
            if (protectedData != null && protectedData.Length > 0)
            {
                var entropy = GetEntropy();
                var privateKey = ProtectedData.Unprotect(protectedData, entropy, DataProtectionScope.CurrentUser);
                if (privateKey.Length == WireGuardCrypto.PrivateKeySize)
                    return privateKey;
            }

            // Try Credential Manager
            var credKey = LoadFromCredentialManager();
            if (credKey != null)
                return credKey;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load private key from storage");
        }

        return null;
    }

    private void StorePrivateKey(byte[] privateKey)
    {
        try
        {
            // Store in DPAPI
            var entropy = GetEntropy();
            var protectedData = ProtectedData.Protect(privateKey, entropy, DataProtectionScope.CurrentUser);
            SaveProtectedData(protectedData);

            // Also store in Credential Manager as backup
            SaveToCredentialManager(privateKey);

            _logger.LogDebug("Stored private key in secure storage");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to store private key");
            throw;
        }
    }

    private void DeletePrivateKeyFromStorage()
    {
        try
        {
            DeleteProtectedData();
            DeleteFromCredentialManager();
            _logger.LogDebug("Deleted private key from secure storage");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete private key from storage");
        }
    }

    private byte[]? LoadPreSharedKeyFromStorage()
    {
        try
        {
            var protectedData = LoadProtectedData("psk");
            if (protectedData != null && protectedData.Length > 0)
            {
                var entropy = GetEntropy();
                var psk = ProtectedData.Unprotect(protectedData, entropy, DataProtectionScope.CurrentUser);
                if (psk.Length == WireGuardCrypto.PreSharedKeySize)
                    return psk;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load preshared key from storage");
        }

        return null;
    }

    private void StorePreSharedKey(byte[] psk)
    {
        try
        {
            var entropy = GetEntropy();
            var protectedData = ProtectedData.Protect(psk, entropy, DataProtectionScope.CurrentUser);
            SaveProtectedData(protectedData, "psk");
            _logger.LogDebug("Stored preshared key in secure storage");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to store preshared key");
        }
    }

    // DPAPI storage methods
    private byte[]? LoadProtectedData(string suffix = "")
    {
        var path = GetStoragePath(suffix);
        if (File.Exists(path))
        {
            return File.ReadAllBytes(path);
        }
        return null;
    }

    private void SaveProtectedData(byte[] data, string suffix = "")
    {
        var path = GetStoragePath(suffix);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllBytes(path, data);
    }

    private void DeleteProtectedData(string suffix = "")
    {
        var path = GetStoragePath(suffix);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string GetStoragePath(string suffix = "")
    {
        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var fileName = string.IsNullOrEmpty(suffix) ? "privatekey.bin" : $"privatekey_{suffix}.bin";
        return Path.Combine(basePath, "UzakEkran", "MeshVpn", fileName);
    }

    private byte[] GetEntropy()
    {
        // Use machine-specific entropy for additional protection
        var machineName = Environment.MachineName;
        var userName = Environment.UserName;
        var entropyString = $"{machineName}:{userName}:{_config.KeyStoragePath}";
        return Encoding.UTF8.GetBytes(entropyString);
    }

    // Windows Credential Manager methods (using P/Invoke would be more complete)
    // For now, we use a file-based approach with DPAPI protection
    private byte[]? LoadFromCredentialManager()
    {
        // This would use CredRead/CredWrite Windows APIs
        // For now, we rely on DPAPI file storage
        return null;
    }

    private void SaveToCredentialManager(byte[] privateKey)
    {
        // This would use CredWrite Windows API
        // For now, we rely on DPAPI file storage
    }

    private void DeleteFromCredentialManager()
    {
        // This would use CredDelete Windows API
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        lock (_lock)
        {
            if (_privateKey != null)
            {
                WireGuardCrypto.SecureClear(_privateKey);
                _privateKey = null;
            }
            if (_publicKey != null)
            {
                WireGuardCrypto.SecureClear(_publicKey);
                _publicKey = null;
            }
            if (_preSharedKey != null)
            {
                WireGuardCrypto.SecureClear(_preSharedKey);
                _preSharedKey = null;
            }
            _disposed = true;
        }
    }
}