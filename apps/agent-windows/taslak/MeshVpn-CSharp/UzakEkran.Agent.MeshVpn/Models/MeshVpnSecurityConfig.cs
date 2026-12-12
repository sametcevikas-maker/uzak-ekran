namespace UzakEkran.Agent.MeshVpn.Models;

/// <summary>
/// Mesh VPN security configuration settings.
/// </summary>
public class MeshVpnSecurityConfig
{
    /// <summary>
    /// WireGuard private key (Base64 encoded). If empty, a new key will be generated.
    /// </summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// WireGuard public key (Base64 encoded). Derived from private key.
    /// </summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>
    /// Preshared key for additional security (Base64 encoded, optional).
    /// </summary>
    public string PreSharedKey { get; set; } = string.Empty;

    /// <summary>
    /// Key rotation interval in hours. Default: 24 hours.
    /// Set to 0 to disable automatic key rotation.
    /// </summary>
    public int KeyRotationIntervalHours { get; set; } = 24;

    /// <summary>
    /// Enable automatic key rotation with forward secrecy.
    /// </summary>
    public bool EnableKeyRotation { get; set; } = true;

    /// <summary>
    /// Maximum number of old keys to keep for replay protection during rotation.
    /// </summary>
    public int MaxOldKeysRetained { get; set; } = 3;

    /// <summary>
    /// Replay protection window size (number of packets). Default: 64.
    /// Must be a power of 2.
    /// </summary>
    public int ReplayWindowSize { get; set; } = 64;

    /// <summary>
    /// Enable strict replay protection (drop out-of-order packets).
    /// </summary>
    public bool StrictReplayProtection { get; set; } = true;

    /// <summary>
    /// Control plane mTLS configuration.
    /// </summary>
    public MtlsConfig Mtls { get; set; } = new();

    /// <summary>
    /// DERP relay security configuration.
    /// </summary>
    public DerpSecurityConfig Derp { get; set; } = new();

    /// <summary>
    /// WireGuard keepalive interval in seconds. Default: 25 seconds.
    /// </summary>
    public int KeepaliveIntervalSeconds { get; set; } = 25;

    /// <summary>
    /// WireGuard handshake timeout in seconds. Default: 5 seconds.
    /// </summary>
    public int HandshakeTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// Cookie reply rate limit (per second). Default: 10.
    /// </summary>
    public int CookieRateLimit { get; set; } = 10;

    /// <summary>
    /// Maximum number of concurrent handshakes. Default: 100.
    /// </summary>
    public int MaxConcurrentHandshakes { get; set; } = 100;

    /// <summary>
    /// Enable logging of handshake events for debugging.
    /// </summary>
    public bool LogHandshakes { get; set; } = false;

    /// <summary>
    /// Path to store private key in Windows Credential Manager/DPAPI.
    /// Default: "UzakEkran/MeshVpn/PrivateKey"
    /// </summary>
    public string KeyStoragePath { get; set; } = "UzakEkran/MeshVpn/PrivateKey";
}

/// <summary>
/// mTLS configuration for control plane connections.
/// </summary>
public class MtlsConfig
{
    /// <summary>
    /// Enable mTLS for control plane connections.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Client certificate path (PFX format).
    /// </summary>
    public string ClientCertificatePath { get; set; } = string.Empty;

    /// <summary>
    /// Client certificate password (stored in Credential Manager).
    /// </summary>
    public string ClientCertificatePassword { get; set; } = string.Empty;

    /// <summary>
    /// CA certificate path for server validation (PEM format).
    /// </summary>
    public string CaCertificatePath { get; set; } = string.Empty;

    /// <summary>
    /// Certificate thumbprint for pinning (SHA-256 hex).
    /// </summary>
    public string PinnedCertificateThumbprint { get; set; } = string.Empty;

    /// <summary>
    /// Allow self-signed certificates (for development only).
    /// </summary>
    public bool AllowSelfSigned { get; set; } = false;

    /// <summary>
    /// Certificate validation mode.
    /// </summary>
    public CertificateValidationMode ValidationMode { get; set; } = CertificateValidationMode.Full;

    /// <summary>
    /// Certificate rotation check interval in hours.
    /// </summary>
    public int RotationCheckIntervalHours { get; set; } = 24;
}

/// <summary>
/// Certificate validation mode.
/// </summary>
public enum CertificateValidationMode
{
    /// <summary>
    /// Full validation (chain, revocation, hostname).
    /// </summary>
    Full = 0,

    /// <summary>
    /// Validate chain only (no revocation check).
    /// </summary>
    ChainOnly = 1,

    /// <summary>
    /// Pin validation only (thumbprint match).
    /// </summary>
    PinOnly = 2,
}

/// <summary>
/// DERP relay security configuration.
/// </summary>
public class DerpSecurityConfig
{
    /// <summary>
    /// Enable DERP relay for NAT traversal.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// DERP relay server URLs (region:host:port format).
    /// </summary>
    public List<string> Servers { get; set; } = new()
    {
        "derp1.example.com:443",
        "derp2.example.com:443"
    };

    /// <summary>
    /// DERP server public keys for verification (Base64).
    /// </summary>
    public List<string> ServerPublicKeys { get; set; } = new();

    /// <summary>
    /// Prefer DERP over direct connection.
    /// </summary>
    public bool PreferDerp { get; set; } = false;

    /// <summary>
    /// DERP connection timeout in seconds.
    /// </summary>
    public int ConnectionTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Maximum DERP message size in bytes.
    /// </summary>
    public int MaxMessageSize { get; set; } = 1024 * 1024; // 1MB

    /// <summary>
    /// Encrypt DERP traffic with WireGuard keys (end-to-end).
    /// </summary>
    public bool EncryptTraffic { get; set; } = true;

    /// <summary>
    /// DERP homing region (closest region to this node).
    /// </summary>
    public string HomeRegion { get; set; } = string.Empty;
}