using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.MeshVpn.Crypto;
using UzakEkran.Agent.MeshVpn.ControlPlane;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn;

/// <summary>
/// Extension methods for registering Mesh VPN services.
/// </summary>
public static class MeshVpnExtensions
{
    /// <summary>
    /// Adds Mesh VPN services to the service collection.
    /// </summary>
    public static IServiceCollection AddMeshVpn(this IServiceCollection services, Action<MeshVpnOptions>? configure = null)
    {
        var options = new MeshVpnOptions();
        configure?.Invoke(options);

        // Register configuration
        services.Configure<MeshVpnSecurityConfig>(o =>
        {
            o.PrivateKey = options.PrivateKey;
            o.PublicKey = options.PublicKey;
            o.PreSharedKey = options.PreSharedKey;
            o.KeyRotationIntervalHours = options.KeyRotationIntervalHours;
            o.EnableKeyRotation = options.EnableKeyRotation;
            o.MaxOldKeysRetained = options.MaxOldKeysRetained;
            o.ReplayWindowSize = options.ReplayWindowSize;
            o.StrictReplayProtection = options.StrictReplayProtection;
            o.KeepaliveIntervalSeconds = options.KeepaliveIntervalSeconds;
            o.HandshakeTimeoutSeconds = options.HandshakeTimeoutSeconds;
            o.KeyStoragePath = options.KeyStoragePath;
        });

        services.Configure<MtlsConfig>(o =>
        {
            o.Enabled = options.MtlsEnabled;
            o.ClientCertificatePath = options.MtlsClientCertificatePath;
            o.ClientCertificatePassword = options.MtlsClientCertificatePassword;
            o.CaCertificatePath = options.MtlsCaCertificatePath;
            o.PinnedCertificateThumbprint = options.MtlsPinnedCertificateThumbprint;
            o.AllowSelfSigned = options.MtlsAllowSelfSigned;
            o.ValidationMode = options.MtlsValidationMode;
            o.RotationCheckIntervalHours = options.MtlsRotationCheckIntervalHours;
        });

        services.Configure<DerpConfig>(o =>
        {
            o.Enabled = options.DerpEnabled;
            o.Servers = options.DerpServers.Select(s => ParseDerpServer(s)).ToList();
            o.ServerPublicKeys = options.DerpServerPublicKeys;
            o.PreferDerp = options.DerpPreferDerp;
            o.ConnectionTimeoutSeconds = options.DerpConnectionTimeoutSeconds;
            o.MaxMessageSize = options.DerpMaxMessageSize;
            o.EncryptTraffic = options.DerpEncryptTraffic;
        });

        // Register core services
        services.AddSingleton<KeyManager>();
        services.AddSingleton<TransportEncryption>();
        services.AddSingleton<MtlsClient>();

        // Register hosted services
        services.AddHostedService<KeyRotationService>();
        services.AddHostedService<MeshVpnManager>();

        return services;
    }

    private static DerpServer ParseDerpServer(string serverString)
    {
        // Parse "host:port" or "region:host:port" format
        var parts = serverString.Split(':');
        var server = new DerpServer();

        if (parts.Length >= 2)
        {
            if (parts.Length == 3)
            {
                server.Region = parts[0];
                server.Host = parts[1];
                server.Port = int.TryParse(parts[2], out var port) ? port : 443;
            }
            else
            {
                server.Host = parts[0];
                server.Port = int.TryParse(parts[1], out var port) ? port : 443;
            }
        }
        else
        {
            server.Host = serverString;
            server.Port = 443;
        }

        server.Protocol = "wss";
        return server;
    }
}

/// <summary>
/// Mesh VPN configuration options for programmatic setup.
/// </summary>
public class MeshVpnOptions
{
    // Key configuration
    public string PrivateKey { get; set; } = string.Empty;
    public string PublicKey { get; set; } = string.Empty;
    public string PreSharedKey { get; set; } = string.Empty;

    // Key rotation
    public int KeyRotationIntervalHours { get; set; } = 24;
    public bool EnableKeyRotation { get; set; } = true;
    public int MaxOldKeysRetained { get; set; } = 3;

    // Replay protection
    public int ReplayWindowSize { get; set; } = 64;
    public bool StrictReplayProtection { get; set; } = true;

    // WireGuard parameters
    public int KeepaliveIntervalSeconds { get; set; } = 25;
    public int HandshakeTimeoutSeconds { get; set; } = 5;

    // Storage
    public string KeyStoragePath { get; set; } = "UzakEkran/MeshVpn/PrivateKey";

    // mTLS
    public bool MtlsEnabled { get; set; } = true;
    public string MtlsClientCertificatePath { get; set; } = string.Empty;
    public string MtlsClientCertificatePassword { get; set; } = string.Empty;
    public string MtlsCaCertificatePath { get; set; } = string.Empty;
    public string MtlsPinnedCertificateThumbprint { get; set; } = string.Empty;
    public bool MtlsAllowSelfSigned { get; set; } = false;
    public CertificateValidationMode MtlsValidationMode { get; set; } = CertificateValidationMode.Full;
    public int MtlsRotationCheckIntervalHours { get; set; } = 24;

    // DERP
    public bool DerpEnabled { get; set; } = true;
    public List<string> DerpServers { get; set; } = new()
    {
        "derp1.example.com:443",
        "derp2.example.com:443"
    };
    public List<string> DerpServerPublicKeys { get; set; } = new();
    public bool DerpPreferDerp { get; set; } = false;
    public int DerpConnectionTimeoutSeconds { get; set; } = 10;
    public int DerpMaxMessageSize { get; set; } = 1024 * 1024;
    public bool DerpEncryptTraffic { get; set; } = true;
}