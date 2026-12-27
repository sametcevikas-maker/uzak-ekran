using System;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Outcome of a registration attempt with the control plane.
/// </summary>
public enum RegistrationStatus
{
    /// <summary>Registered; tokens are available.</summary>
    Success,
    /// <summary>Server unreachable or 5xx. Retry later.</summary>
    Unreachable,
    /// <summary>The server refused the enrollment key that was sent (401, code enrollment_key).</summary>
    EnrollmentKeyRejected,
    /// <summary>
    /// The server wants an enrollment key and this agent has none (401, code enrollment_key,
    /// with Agent:EnrollmentKey empty).
    /// </summary>
    EnrollmentKeyMissing,
    /// <summary>
    /// The server takes no registrations because it has no enrollment key of its own
    /// (503, code enrollment_closed). Its administrator has to set UZEK_ENROLLMENT_KEY.
    /// </summary>
    EnrollmentClosed,
    /// <summary>
    /// This computer was deleted in the panel (403, code node_blocked). It gets back in when
    /// it is unblocked there, or with a new one-time key.
    /// </summary>
    NodeBlocked,
    /// <summary>The server refused the signature (wrong key pair or clock skew).</summary>
    SignatureRejected,
    /// <summary>Local and server clocks differ by more than the allowed skew.</summary>
    ClockSkew,
    /// <summary>The node ID belongs to another key, or this key to another node ID (409).</summary>
    Conflict,
    /// <summary>The agent's PrivateKey/ControlPlaneUrl is missing or unusable.</summary>
    InvalidConfiguration,
    /// <summary>Any other rejection (400 etc.).</summary>
    Rejected,
}

/// <summary>
/// Result of <see cref="ControlPlaneAuthClient.RegisterAsync"/>.
/// </summary>
/// <param name="Status">What happened.</param>
/// <param name="Message">The server's (English) message.</param>
/// <param name="KeyReason">
/// Why the server refused the enrollment key: "used", "expired" or "revoked" for a one-time
/// key, "unknown" or "missing" otherwise. Null from a server that does not say.
/// </param>
/// <param name="Number">The nine digits others ask for permission to connect with (ADR-017); null from an older server.</param>
public sealed record RegistrationResult(RegistrationStatus Status, string Message, string? KeyReason = null, string? Number = null)
{
    /// <summary>
    /// True when retrying later can succeed without changing this agent's configuration
    /// (the server may come back, get its enrollment key, or unblock this computer).
    /// </summary>
    public bool IsTransient => Status is RegistrationStatus.Unreachable
        or RegistrationStatus.ClockSkew
        or RegistrationStatus.EnrollmentClosed
        or RegistrationStatus.NodeBlocked;

    private const string NewKeyHint =
        "Panelde \"Cihaz Kaydı\" sayfasından yeni bir anahtar oluşturun ve girin " +
        "(`UzakEkran.Agent.exe register --enrollment-key ANAHTAR --save`).";

    /// <summary>Turkish, user-facing explanation of the result.</summary>
    public string Describe() => Status switch
    {
        RegistrationStatus.Success => "✓ Kayıt başarılı. Cihaz panelde görünecek." +
            (Number is { Length: 9 } ? $" Bu bilgisayarın ID'si: {Number[..3]} {Number[3..6]} {Number[6..]}" : ""),
        RegistrationStatus.Unreachable => $"✗ Sunucuya ulaşılamadı ({Message}). Adresi ve ağı kontrol edin.",
        RegistrationStatus.EnrollmentKeyMissing =>
            "✗ Kayıt anahtarı girilmemiş (appsettings.json, Agent:EnrollmentKey). " + NewKeyHint,
        RegistrationStatus.EnrollmentKeyRejected => KeyReason switch
        {
            "used" => "✗ Bu tek kullanımlık kayıt anahtarı daha önce kullanılmış. " + NewKeyHint,
            "expired" => "✗ Bu kayıt anahtarının süresi dolmuş. " + NewKeyHint,
            "revoked" => "✗ Bu kayıt anahtarı panelden iptal edilmiş. " + NewKeyHint,
            _ => "✗ Kayıt anahtarı yanlış: ne panelden alınmış bir anahtar ne de sunucudaki UZEK_ENROLLMENT_KEY. " + NewKeyHint,
        },
        RegistrationStatus.NodeBlocked =>
            "✗ Bu bilgisayar panelden silinmiş. Geri almak için panelde \"Cihaz Kaydı\" sayfasında engelini kaldırın " +
            "ya da yeni bir tek kullanımlık anahtar girin (`UzakEkran.Agent.exe register --enrollment-key ANAHTAR --save`).",
        RegistrationStatus.EnrollmentClosed =>
            "✗ Sunucu yeni cihaz kaydı almıyor: control plane'de kayıt anahtarı (UZEK_ENROLLMENT_KEY) tanımlı değil. " +
            "Sunucu yöneticisi anahtarı tanımlayınca ajan kendiliğinden yeniden dener.",
        RegistrationStatus.ClockSkew => "✗ Bilgisayar saati sunucudan 5 dakikadan fazla farklı. Saati eşitleyin.",
        RegistrationStatus.SignatureRejected => $"✗ İmza reddedildi ({Message}).",
        RegistrationStatus.Conflict =>
            $"✗ Çakışma: {Message}. Bu Node ID başka bir anahtarla kayıtlı (ya da bu anahtar başka bir Node ID ile). " +
            "Eski cihazı panelden silin veya appsettings.json'da farklı bir NodeId kullanın.",
        RegistrationStatus.InvalidConfiguration => $"✗ Yapılandırma hatası: {Message}",
        _ => $"✗ Kayıt reddedildi: {Message}",
    };
}

/// <summary>
/// Registers this agent with the control plane and keeps a valid node access token.
///
/// Registration (POST /api/v1/register) is signed with the agent's ECDSA P-256 private
/// key, so the server can tell that the caller owns the node's public key. The signed
/// message is "uzak-ekran-register\n{node_id}\n{public_key}\n{unix_seconds}" (SHA-256,
/// DER signature), matching apps/control-plane/internal/node/enroll.go. The enrollment key
/// (Agent:EnrollmentKey: a one-time key from the panel, or the server's UZEK_ENROLLMENT_KEY)
/// is sent as the X-Enrollment-Key header. The server needs it only the first time; later it
/// knows the node by its signature, so a used-up key in appsettings.json does no harm.
///
/// Tokens are renewed with POST /api/v1/auth/refresh before they expire; if the refresh
/// token is refused (for example the node was deleted, or the server restarted with a
/// random JWT secret) the agent registers again.
/// </summary>
public sealed class ControlPlaneAuthClient : IDisposable
{
    private static readonly TimeSpan RenewBefore = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private readonly string _baseUrl;
    private readonly string _enrollmentKey;
    private readonly ECDsa? _key;
    private readonly string _publicKey = string.Empty;
    private readonly string? _configError;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private string _accessToken = string.Empty;
    private string _refreshToken = string.Empty;
    private DateTimeOffset _accessExpiresAt = DateTimeOffset.MinValue;

    /// <summary>The node ID this client registers.</summary>
    public string NodeId { get; }

    /// <summary>The public key (base64 SubjectPublicKeyInfo) derived from the private key.</summary>
    public string PublicKey => _publicKey;

    /// <summary>True when an enrollment key is configured (Agent:EnrollmentKey).</summary>
    public bool HasEnrollmentKey => _enrollmentKey.Length > 0;

    /// <summary>The last registration result, or null before the first attempt.</summary>
    public RegistrationResult? LastResult { get; private set; }

    /// <summary>Creates the client from the agent configuration.</summary>
    public ControlPlaneAuthClient(AgentConfig config, HttpClient http, ILogger logger)
    {
        _http = http;
        _logger = logger;
        _baseUrl = (config.ControlPlaneUrl ?? string.Empty).TrimEnd('/');
        _enrollmentKey = (config.EnrollmentKey ?? string.Empty).Trim();
        NodeId = config.NodeId ?? string.Empty;

        if (string.IsNullOrWhiteSpace(_baseUrl))
        {
            _configError = "Agent:ControlPlaneUrl is empty.";
            return;
        }
        if (string.IsNullOrWhiteSpace(NodeId))
        {
            _configError = "Agent:NodeId is empty.";
            return;
        }

        try
        {
            _key = LoadPrivateKey(config.PrivateKey);
            _publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            _configError = "Agent:PrivateKey is not a base64 ECDSA P-256 key. Delete PrivateKey and PublicKey " +
                           "from appsettings.json and start the agent again: the setup wizard creates a new pair.";
            _logger.LogDebug(ex, "Private key could not be loaded");
            return;
        }

        if (!string.IsNullOrWhiteSpace(config.PublicKey) && config.PublicKey != _publicKey)
        {
            _logger.LogWarning("Agent:PublicKey does not match Agent:PrivateKey; using the key derived from PrivateKey");
        }
    }

    /// <summary>
    /// Loads a key written by the setup wizard (ECPrivateKey/SEC1) or PKCS#8.
    /// </summary>
    internal static ECDsa LoadPrivateKey(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            throw new ArgumentException("private key is empty");
        }
        var der = Convert.FromBase64String(base64.Trim());
        var key = ECDsa.Create();
        try
        {
            key.ImportECPrivateKey(der, out _);
        }
        catch (CryptographicException)
        {
            key.ImportPkcs8PrivateKey(der, out _);
        }
        if (key.KeySize != 256)
        {
            key.Dispose();
            throw new CryptographicException("private key is not P-256");
        }
        return key;
    }

    /// <summary>The message that is signed for registration.</summary>
    public static byte[] RegisterSignedMessage(string nodeId, string publicKey, long timestamp) =>
        Encoding.UTF8.GetBytes($"uzak-ekran-register\n{nodeId}\n{publicKey}\n{timestamp}");

    /// <summary>The message that is signed for the program's window on this computer.</summary>
    public static byte[] WindowSignedMessage(string nodeId, long timestamp) =>
        Encoding.UTF8.GetBytes($"uzak-ekran-window\n{nodeId}\n{timestamp}");

    /// <summary>
    /// Signs what the window shows the control plane to say which computer it is on
    /// (apps/control-plane/internal/access/signedin.go). Null without a usable key.
    /// </summary>
    public string? SignForWindow(long timestamp) =>
        _configError != null || _key == null ? null : Sign(_key, WindowSignedMessage(NodeId, timestamp));

    // The window may ask while the agent registers; one ECDsa object does one thing at a time.
    private static string Sign(ECDsa key, byte[] message)
    {
        lock (key)
        {
            return Convert.ToBase64String(key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        }
    }

    /// <summary>
    /// Registers (or re-registers) this node and stores the returned tokens.
    /// </summary>
    public async Task<RegistrationResult> RegisterAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return LastResult = await RegisterLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Returns a node access token that is valid for at least a minute, refreshing or
    /// registering as needed. Returns null when no token can be obtained;
    /// <see cref="LastResult"/> then says why.
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // UtcNow + RenewBefore, not _accessExpiresAt - RenewBefore: the expiry can be
            // DateTimeOffset.MinValue, and MinValue - 60 s throws ArgumentOutOfRangeException.
            var current = Volatile.Read(ref _accessToken);
            if (!string.IsNullOrEmpty(current) && DateTimeOffset.UtcNow + RenewBefore < _accessExpiresAt)
            {
                return current;
            }

            if (!string.IsNullOrEmpty(_refreshToken) && await TryRefreshLockedAsync(cancellationToken).ConfigureAwait(false))
            {
                return _accessToken;
            }

            LastResult = await RegisterLockedAsync(cancellationToken).ConfigureAwait(false);
            return LastResult.Status == RegistrationStatus.Success ? _accessToken : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Forgets the current access token so the next <see cref="GetAccessTokenAsync"/>
    /// refreshes it (or registers again). Called when the control plane rejects the token,
    /// for example after it restarted. Only the token reference is cleared: it is written
    /// atomically, so this needs no lock.
    /// </summary>
    public void InvalidateAccessToken() => Volatile.Write(ref _accessToken, string.Empty);

    private async Task<RegistrationResult> RegisterLockedAsync(CancellationToken cancellationToken)
    {
        if (_configError != null || _key == null)
        {
            return new RegistrationResult(RegistrationStatus.InvalidConfiguration, _configError ?? "private key missing");
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Sign(_key, RegisterSignedMessage(NodeId, _publicKey, timestamp));

        var body = JsonSerializer.Serialize(new
        {
            node_id = NodeId,
            public_key = _publicKey,
            hostname = Environment.MachineName,
            timestamp,
            signature,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/v1/register")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(_enrollmentKey))
        {
            request.Headers.Add("X-Enrollment-Key", _enrollmentKey);
        }

        _logger.LogInformation("Registering node {NodeId} with {Url}", NodeId, _baseUrl);

        HttpResponseMessage response;
        string text;
        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Control plane unreachable: {Message}", ex.Message);
            return new RegistrationResult(RegistrationStatus.Unreachable, ex.Message);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var tokens = Deserialize(text);
                if (tokens == null || string.IsNullOrEmpty(tokens.AccessToken))
                {
                    return new RegistrationResult(RegistrationStatus.Rejected, "registration response has no access token");
                }
                if (!string.IsNullOrEmpty(tokens.NodeId) && tokens.NodeId != NodeId)
                {
                    return new RegistrationResult(RegistrationStatus.Rejected, $"server returned node {tokens.NodeId}, expected {NodeId}");
                }
                StoreTokens(tokens);
                _logger.LogInformation("Node {NodeId} registered", NodeId);
                return new RegistrationResult(RegistrationStatus.Success, "registered", Number: tokens.Number);
            }

            var error = Deserialize(text);
            var message = error?.Error ?? $"HTTP {(int)response.StatusCode}";
            var code = error?.Code ?? string.Empty;
            var status = (response.StatusCode, code) switch
            {
                (HttpStatusCode.ServiceUnavailable, "enrollment_closed") => RegistrationStatus.EnrollmentClosed,
                (HttpStatusCode.Unauthorized, "enrollment_key") => HasEnrollmentKey
                    ? RegistrationStatus.EnrollmentKeyRejected
                    : RegistrationStatus.EnrollmentKeyMissing,
                (HttpStatusCode.Forbidden, "node_blocked") => RegistrationStatus.NodeBlocked,
                (HttpStatusCode.Unauthorized, "clock_skew") => RegistrationStatus.ClockSkew,
                (HttpStatusCode.Unauthorized, _) => RegistrationStatus.SignatureRejected,
                (HttpStatusCode.Conflict, _) => RegistrationStatus.Conflict,
                ({ } s, _) when (int)s >= 500 || s == HttpStatusCode.TooManyRequests => RegistrationStatus.Unreachable,
                _ => RegistrationStatus.Rejected,
            };
            _logger.LogError("Node registration refused: {Status} {Code} {Message}", (int)response.StatusCode, code, message);
            return new RegistrationResult(status, message, error?.Reason);
        }
    }

    private async Task<bool> TryRefreshLockedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var body = JsonSerializer.Serialize(new { refresh_token = _refreshToken });
            using var response = await _http.PostAsync(
                $"{_baseUrl}/api/v1/auth/refresh",
                new StringContent(body, Encoding.UTF8, "application/json"),
                cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Token refresh refused ({Status}); registering again", (int)response.StatusCode);
                _refreshToken = string.Empty;
                return false;
            }
            var tokens = Deserialize(text);
            if (tokens == null || string.IsNullOrEmpty(tokens.AccessToken))
            {
                return false;
            }
            StoreTokens(tokens);
            _logger.LogDebug("Node token refreshed");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Token refresh failed: {Message}", ex.Message);
            return false;
        }
    }

    private void StoreTokens(TokenResponse tokens)
    {
        _accessToken = tokens.AccessToken;
        if (!string.IsNullOrEmpty(tokens.RefreshToken))
        {
            _refreshToken = tokens.RefreshToken;
        }
        _accessExpiresAt = ReadJwtExpiry(tokens.AccessToken)
            ?? DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn > 0 ? tokens.ExpiresIn : 300);
    }

    /// <summary>Reads the exp claim of a JWT without validating it.</summary>
    internal static DateTimeOffset? ReadJwtExpiry(string jwt)
    {
        try
        {
            var parts = jwt.Split('.');
            if (parts.Length < 2)
            {
                return null;
            }
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            if (doc.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
        }
        return null;
    }

    private static TokenResponse? Deserialize(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<TokenResponse>(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _key?.Dispose();
        _lock.Dispose();
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("node_id")] public string NodeId { get; set; } = string.Empty;
        [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
        [JsonPropertyName("refresh_token")] public string RefreshToken { get; set; } = string.Empty;
        [JsonPropertyName("expires_in")] public long ExpiresIn { get; set; }
        [JsonPropertyName("number")] public string? Number { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("reason")] public string? Reason { get; set; }
    }
}
