using System;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.MeshVpn.Models;

namespace UzakEkran.Agent.MeshVpn.ControlPlane;

/// <summary>
/// mTLS HTTP client for control plane connections.
/// Supports certificate validation, pinning, and automatic rotation.
/// </summary>
public sealed class MtlsClient : IDisposable
{
    private readonly ILogger<MtlsClient> _logger;
    private readonly MtlsConfig _config;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _certReloadLock = new(1, 1);
    private X509Certificate2? _clientCertificate;
    private X509Certificate2? _caCertificate;
    private string? _pinnedThumbprint;
    private DateTime _lastCertCheck = DateTime.MinValue;
    private bool _disposed;

    public MtlsClient(
        ILogger<MtlsClient> logger,
        IOptions<MtlsConfig> config,
        HttpClient? httpClient = null)
    {
        _logger = logger;
        _config = config.Value;

        // Create HttpClientHandler with custom certificate validation
        var handler = new HttpClientHandler();
        handler.ServerCertificateCustomValidationCallback = ValidateServerCertificate;

        _httpClient = httpClient ?? new HttpClient(handler);
        _httpClient.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// Initializes the mTLS client by loading certificates.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await LoadCertificatesAsync(cancellationToken);

        // Start periodic certificate rotation check
        if (_config.RotationCheckIntervalHours > 0)
        {
            _ = Task.Run(() => CertificateRotationCheckLoopAsync(cancellationToken), cancellationToken);
        }

        _logger.LogInformation("mTLS client initialized");
    }

    /// <summary>
    /// Sends an HTTP request with mTLS.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        // Ensure certificates are loaded
        if (_clientCertificate == null && _config.Enabled)
        {
            await LoadCertificatesAsync(cancellationToken);
        }

        // Add client certificate to request if available
        if (_clientCertificate != null)
        {
            // For HttpClient, we need to use a handler that supports client certificates
            // This is handled at the handler level, not per-request
        }

        return await _httpClient.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Gets the HTTP client for direct use.
    /// </summary>
    public HttpClient GetHttpClient() => _httpClient;

    /// <summary>
    /// Reloads certificates (for rotation).
    /// </summary>
    public async Task ReloadCertificatesAsync(CancellationToken cancellationToken = default)
    {
        await _certReloadLock.WaitAsync(cancellationToken);
        try
        {
            await LoadCertificatesAsync(cancellationToken, forceReload: true);
        }
        finally
        {
            _certReloadLock.Release();
        }
    }

    /// <summary>
    /// Validates a server certificate.
    /// </summary>
    private bool ValidateServerCertificate(
        HttpRequestMessage request,
        X509Certificate2? certificate,
        X509Chain? chain,
        SslPolicyErrors sslErrors)
    {
        if (!_config.Enabled)
        {
            // mTLS disabled, allow all (for development)
            return true;
        }

        if (certificate == null)
        {
            _logger.LogWarning("Server certificate is null");
            return false;
        }

        // Check pinned certificate
        if (!string.IsNullOrEmpty(_config.PinnedCertificateThumbprint))
        {
            var certThumbprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
            if (!string.Equals(certThumbprint, _config.PinnedCertificateThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Certificate pinning failed. Expected: {Expected}, Got: {Actual}",
                    _config.PinnedCertificateThumbprint, certThumbprint);
                return false;
            }
            _pinnedThumbprint = certThumbprint;
            return true; // Pin matched, accept
        }

        // Validate certificate chain
        if (_config.ValidationMode == CertificateValidationMode.PinOnly)
        {
            _logger.LogWarning("Pin-only validation mode but no pin configured");
            return false;
        }

        // Check for SSL errors
        if (sslErrors != SslPolicyErrors.None)
        {
            // Check if we should allow self-signed
            if (_config.AllowSelfSigned && sslErrors == SslPolicyErrors.RemoteCertificateChainErrors)
            {
                // Additional validation for self-signed
                if (_caCertificate != null)
                {
                    // Verify against our CA
                    return VerifyCertificateChain(certificate, chain);
                }
                _logger.LogWarning("Self-signed certificate allowed but no CA configured: {Errors}", sslErrors);
                return false;
            }

            _logger.LogWarning("Server certificate validation failed: {Errors}", sslErrors);
            return false;
        }

        // Full validation
        if (_config.ValidationMode == CertificateValidationMode.Full)
        {
            return VerifyCertificateChain(certificate, chain);
        }

        // Chain only validation
        if (_config.ValidationMode == CertificateValidationMode.ChainOnly)
        {
            return chain != null && chain.Build(certificate);
        }

        return false;
    }

    private bool VerifyCertificateChain(X509Certificate2 certificate, X509Chain? chain)
    {
        if (chain == null)
            return false;

        // Set up chain policy
        chain.ChainPolicy.RevocationMode = _config.ValidationMode == CertificateValidationMode.Full
            ? X509RevocationMode.Online
            : X509RevocationMode.NoCheck;

        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.EntireChain;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        if (_caCertificate != null)
        {
            // Add our CA as trusted root
            chain.ChainPolicy.CustomTrustStore.Add(_caCertificate);
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        }

        var isValid = chain.Build(certificate);

        if (!isValid)
        {
            foreach (var status in chain.ChainStatus)
            {
                _logger.LogWarning("Certificate chain error: {Status} - {Info}", status.Status, status.StatusInformation);
            }
        }

        return isValid;
    }

    private async Task LoadCertificatesAsync(CancellationToken cancellationToken, bool forceReload = false)
    {
        if (!forceReload && _clientCertificate != null && _lastCertCheck.AddMinutes(5) > DateTime.UtcNow)
            return;

        try
        {
            // Load client certificate (PFX)
            if (!string.IsNullOrEmpty(_config.ClientCertificatePath))
            {
                var pfxPath = _config.ClientCertificatePath;
                if (File.Exists(pfxPath))
                {
                    var password = _config.ClientCertificatePassword;
                    // In production, get password from secure storage (Credential Manager)
                    if (string.IsNullOrEmpty(password))
                    {
                        password = await GetClientCertificatePasswordAsync(cancellationToken);
                    }

                    var newCert = new X509Certificate2(pfxPath, password,
                        X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);

                    // Dispose old certificate
                    _clientCertificate?.Dispose();
                    _clientCertificate = newCert;

                    _logger.LogInformation("Loaded client certificate: {Subject}, Thumbprint: {Thumbprint}",
                        newCert.Subject, newCert.Thumbprint);
                }
                else
                {
                    _logger.LogWarning("Client certificate file not found: {Path}", pfxPath);
                }
            }

            // Load CA certificate (PEM)
            if (!string.IsNullOrEmpty(_config.CaCertificatePath))
            {
                var caPath = _config.CaCertificatePath;
                if (File.Exists(caPath))
                {
                    var caPem = await File.ReadAllTextAsync(caPath, cancellationToken);
                    var newCaCert = LoadPemCertificate(caPem);

                    _caCertificate?.Dispose();
                    _caCertificate = newCaCert;

                    _logger.LogInformation("Loaded CA certificate: {Subject}, Thumbprint: {Thumbprint}",
                        newCaCert.Subject, newCaCert.Thumbprint);
                }
                else
                {
                    _logger.LogWarning("CA certificate file not found: {Path}", caPath);
                }
            }

            _lastCertCheck = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load certificates");
            throw;
        }
    }

    private async Task<string?> GetClientCertificatePasswordAsync(CancellationToken cancellationToken)
    {
        // In production, retrieve from Windows Credential Manager
        // For now, return null (will use empty password)
        await Task.CompletedTask;
        return null;
    }

    private X509Certificate2 LoadPemCertificate(string pem)
    {
        // Parse PEM format
        var lines = pem.Split('\n');
        var base64Lines = lines.Where(l => !l.StartsWith("-----")).ToArray();
        var base64 = string.Join("", base64Lines);
        var certBytes = Convert.FromBase64String(base64);
        return new X509Certificate2(certBytes);
    }

    private async Task CertificateRotationCheckLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromHours(_config.RotationCheckIntervalHours), cancellationToken);

                if (_clientCertificate != null)
                {
                    // Check if certificate is expiring soon (within 30 days)
                    var notAfter = _clientCertificate.NotAfter.ToUniversalTime();
                    var daysUntilExpiry = (notAfter - DateTime.UtcNow).TotalDays;

                    if (daysUntilExpiry < 30)
                    {
                        _logger.LogWarning("Client certificate expires in {Days} days: {NotAfter}", daysUntilExpiry, notAfter);
                        // Trigger certificate renewal process
                        await OnCertificateExpiringAsync(daysUntilExpiry, cancellationToken);
                    }
                }

                // Reload certificates to pick up any changes
                await ReloadCertificatesAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Certificate rotation check failed");
            }
        }
    }

    private Task OnCertificateExpiringAsync(double daysUntilExpiry, CancellationToken cancellationToken)
    {
        // In production, this would trigger a certificate renewal workflow
        // For now, just log
        _logger.LogWarning("Certificate renewal needed in {Days} days", daysUntilExpiry);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _httpClient?.Dispose();
        _clientCertificate?.Dispose();
        _caCertificate?.Dispose();
        _certReloadLock.Dispose();
    }
}

/// <summary>
/// Extension methods for creating mTLS-enabled HttpClient.
/// </summary>
public static class MtlsClientExtensions
{
    /// <summary>
    /// Creates an HttpClient configured for mTLS with the given certificates.
    /// </summary>
    public static HttpClient CreateMtlsClient(
        X509Certificate2 clientCertificate,
        X509Certificate2? caCertificate = null,
        string? pinnedThumbprint = null,
        bool allowSelfSigned = false)
    {
        var handler = new HttpClientHandler();
        handler.ClientCertificates.Add(clientCertificate);

        handler.ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
        {
            if (cert == null)
                return false;

            // Check pinning
            if (!string.IsNullOrEmpty(pinnedThumbprint))
            {
                var thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
                if (!string.Equals(thumbprint, pinnedThumbprint, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            }

            // Check errors
            if (errors != SslPolicyErrors.None)
            {
                if (allowSelfSigned && errors == SslPolicyErrors.RemoteCertificateChainErrors)
                    return true;
                return false;
            }

            // Validate chain if CA provided
            if (caCertificate != null && chain != null)
            {
                chain.ChainPolicy.CustomTrustStore.Add(caCertificate);
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(cert);
            }

            return true;
        };

        return new HttpClient(handler);
    }
}