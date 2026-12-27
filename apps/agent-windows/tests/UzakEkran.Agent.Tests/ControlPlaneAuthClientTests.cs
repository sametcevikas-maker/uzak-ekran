using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class ControlPlaneAuthClientTests
{
    private const string NodeId = "test-node";

    /// <summary>
    /// Regression: after the control plane restarted, the agent's reconnect loop called
    /// InvalidateAccessToken and every following GetAccessTokenAsync threw
    /// ArgumentOutOfRangeException (DateTimeOffset.MinValue - 60 s), so the agent never
    /// came back online.
    /// </summary>
    [Fact]
    public async Task InvalidatedToken_IsRenewed_WithoutThrowing()
    {
        var server = new FakeControlPlane();
        using var client = CreateClient(server);

        var first = await client.GetAccessTokenAsync();
        Assert.Equal("access-1", Name(first));

        client.InvalidateAccessToken();
        var second = await client.GetAccessTokenAsync();

        Assert.Equal("access-2", Name(second));
        Assert.Equal(1, server.Registers);
        Assert.Equal(1, server.Refreshes);
    }

    [Fact]
    public async Task InvalidatedToken_RegistersAgain_WhenRefreshIsRefused()
    {
        // A control plane that lost its refresh tokens (restart) answers 401.
        var server = new FakeControlPlane { RefuseRefresh = true };
        using var client = CreateClient(server);

        Assert.Equal("access-1", Name(await client.GetAccessTokenAsync()));

        client.InvalidateAccessToken();
        Assert.Equal("access-2", Name(await client.GetAccessTokenAsync()));
        Assert.Equal(2, server.Registers);
    }

    [Fact]
    public async Task InvalidateBeforeFirstToken_DoesNotThrow()
    {
        var server = new FakeControlPlane();
        using var client = CreateClient(server);

        client.InvalidateAccessToken();

        Assert.Equal("access-1", Name(await client.GetAccessTokenAsync()));
    }

    [Fact]
    public async Task ValidToken_IsReused_WithoutHttpCalls()
    {
        var server = new FakeControlPlane();
        using var client = CreateClient(server);

        Assert.Equal("access-1", Name(await client.GetAccessTokenAsync()));
        Assert.Equal("access-1", Name(await client.GetAccessTokenAsync()));

        Assert.Equal(1, server.Registers);
        Assert.Equal(0, server.Refreshes);
    }

    [Fact]
    public async Task TokenAboutToExpire_IsRefreshed()
    {
        // Expires in 30 s, inside the one-minute renewal window.
        var server = new FakeControlPlane { Lifetime = TimeSpan.FromSeconds(30) };
        using var client = CreateClient(server);

        Assert.Equal("access-1", Name(await client.GetAccessTokenAsync()));
        Assert.Equal("access-2", Name(await client.GetAccessTokenAsync()));
        Assert.Equal(1, server.Refreshes);
    }

    private const string ServerKey = "0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task EnrollmentKey_IsSentTrimmed_AndAccepted()
    {
        var server = new FakeControlPlane { RequiredKey = ServerKey };
        using var client = CreateClient(server, enrollmentKey: $"  {ServerKey}\r\n");

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.Success, result.Status);
        Assert.Equal(ServerKey, server.LastEnrollmentKey);
        Assert.True(client.HasEnrollmentKey);
    }

    [Fact]
    public async Task NoEnrollmentKey_SendsNoHeader_AndIsReportedAsMissing()
    {
        var server = new FakeControlPlane { RequiredKey = ServerKey };
        using var client = CreateClient(server, enrollmentKey: "   ");

        var result = await client.RegisterAsync();

        Assert.Null(server.LastEnrollmentKey);
        Assert.False(client.HasEnrollmentKey);
        Assert.Equal(RegistrationStatus.EnrollmentKeyMissing, result.Status);
        Assert.False(result.IsTransient);
        Assert.Contains("Agent:EnrollmentKey", result.Describe());
        Assert.Contains("--save", result.Describe());
    }

    [Fact]
    public async Task WrongEnrollmentKey_IsReportedAsRejected()
    {
        var server = new FakeControlPlane { RequiredKey = ServerKey };
        using var client = CreateClient(server, enrollmentKey: "yanlis-anahtar-0000");

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.EnrollmentKeyRejected, result.Status);
        Assert.False(result.IsTransient);
        Assert.Contains("yanlış", result.Describe());
        Assert.Null(await client.GetAccessTokenAsync());
    }

    [Theory]
    [InlineData("used", "daha önce kullanılmış")]
    [InlineData("expired", "süresi dolmuş")]
    [InlineData("revoked", "iptal edilmiş")]
    [InlineData("unknown", "yanlış")]
    [InlineData(null, "yanlış")] // a control plane from before one-time keys
    public async Task RefusedOneTimeKey_SaysWhy(string? reason, string expected)
    {
        var server = new FakeControlPlane { RequiredKey = ServerKey, KeyReason = reason };
        using var client = CreateClient(server, enrollmentKey: "UZK-00000-00000-00000-00000-00000");

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.EnrollmentKeyRejected, result.Status);
        Assert.False(result.IsTransient);
        Assert.Contains(expected, result.Describe());
        Assert.Contains("Cihaz Kaydı", result.Describe());
    }

    [Fact]
    public async Task DeletedInThePanel_IsReported_AndRetried()
    {
        var server = new FakeControlPlane { Blocked = true };
        using var client = CreateClient(server, enrollmentKey: ServerKey);

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.NodeBlocked, result.Status);
        Assert.True(result.IsTransient); // comes back by itself once unblocked in the panel
        Assert.Contains("panelden silinmiş", result.Describe());
        Assert.Null(await client.GetAccessTokenAsync());
    }

    [Fact]
    public async Task ServerWithoutKey_IsClosed_AndRetried()
    {
        // The control plane has no UZEK_ENROLLMENT_KEY: every registration gets 503.
        var server = new FakeControlPlane { Closed = true };
        using var client = CreateClient(server, enrollmentKey: ServerKey);

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.EnrollmentClosed, result.Status);
        Assert.True(result.IsTransient); // the agent keeps retrying until the server has a key
        Assert.Contains("UZEK_ENROLLMENT_KEY", result.Describe());
    }

    [Theory]
    [InlineData("123456789", " Bu bilgisayarın ID'si: 123 456 789")]
    [InlineData(null, "")] // a server from before ADR-017
    public async Task Registration_TellsTheComputersNumber(string? number, string shown)
    {
        var server = new FakeControlPlane { Number = number };
        using var client = CreateClient(server);

        var result = await client.RegisterAsync();

        Assert.Equal(number, result.Number);
        Assert.Equal("✓ Kayıt başarılı. Cihaz panelde görünecek." + shown, result.Describe());
    }

    [Fact]
    public async Task Plain503_IsStillUnreachable()
    {
        var server = new FakeControlPlane { Fail = HttpStatusCode.ServiceUnavailable };
        using var client = CreateClient(server, enrollmentKey: ServerKey);

        var result = await client.RegisterAsync();

        Assert.Equal(RegistrationStatus.Unreachable, result.Status);
        Assert.True(result.IsTransient);
    }

    [Fact]
    public void WhatTheWindowShowsIsSignedWithTheComputersKey()
    {
        using var client = CreateClient(new FakeControlPlane());
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(client.PublicKey), out _);

        var signature = Convert.FromBase64String(client.SignForWindow(1_800_000_000)!);

        // The bytes of WindowSignedMessage in apps/control-plane/internal/node/enroll.go.
        Assert.True(key.VerifyData("uzak-ekran-window\ntest-node\n1800000000"u8, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public void WithoutAKeyThereIsNothingToShow()
    {
        var config = new AgentConfig { NodeId = NodeId, ControlPlaneUrl = "http://control-plane.test", PrivateKey = "x" };
        using var client = new ControlPlaneAuthClient(config, new HttpClient(new FakeControlPlane()), NullLogger.Instance);
        Assert.Null(client.SignForWindow(1_800_000_000));
    }

    private static ControlPlaneAuthClient CreateClient(FakeControlPlane server, string enrollmentKey = "")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var config = new AgentConfig
        {
            NodeId = NodeId,
            ControlPlaneUrl = "http://control-plane.test",
            EnrollmentKey = enrollmentKey,
            PrivateKey = Convert.ToBase64String(key.ExportECPrivateKey()),
        };
        return new ControlPlaneAuthClient(config, new HttpClient(server), NullLogger.Instance);
    }

    /// <summary>Answers /api/v1/register and /api/v1/auth/refresh like the Go control plane.</summary>
    private sealed class FakeControlPlane : HttpMessageHandler
    {
        private int _issued;

        public int Registers { get; private set; }
        public int Refreshes { get; private set; }
        public bool RefuseRefresh { get; init; }
        public TimeSpan Lifetime { get; init; } = TimeSpan.FromHours(1);

        /// <summary>Key that /register requires (UZEK_ENROLLMENT_KEY); null: no check.</summary>
        public string? RequiredKey { get; init; }

        /// <summary>"reason" sent with a refused key; null: a server that does not send it.</summary>
        public string? KeyReason { get; init; }

        /// <summary>The node was deleted in the panel: /register answers 403 node_blocked.</summary>
        public bool Blocked { get; init; }

        /// <summary>No enrollment key on the server: /register answers 503 enrollment_closed.</summary>
        public bool Closed { get; init; }

        /// <summary>Answer /register with this status and no error code.</summary>
        public HttpStatusCode? Fail { get; init; }

        /// <summary>The nine digits /register answers with; null: a server that has none.</summary>
        public string? Number { get; init; }

        /// <summary>X-Enrollment-Key of the last /register request (null: not sent).</summary>
        public string? LastEnrollmentKey { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/v1/register")
            {
                Registers++;
                LastEnrollmentKey = request.Headers.TryGetValues("X-Enrollment-Key", out var values)
                    ? values.Single()
                    : null;
                if (Fail is { } status)
                {
                    return Task.FromResult(Json(status, new { error = "upstream unavailable" }));
                }
                if (Closed)
                {
                    return Task.FromResult(Json(HttpStatusCode.ServiceUnavailable,
                        new { error = "node registration is closed", code = "enrollment_closed" }));
                }
                if (Blocked)
                {
                    return Task.FromResult(Json(HttpStatusCode.Forbidden,
                        new { error = "this computer was removed in the panel", code = "node_blocked" }));
                }
                if (RequiredKey != null && LastEnrollmentKey != RequiredKey)
                {
                    return Task.FromResult(Json(HttpStatusCode.Unauthorized, new
                    {
                        error = LastEnrollmentKey == null ? "enrollment key required" : "invalid enrollment key",
                        code = "enrollment_key",
                        reason = KeyReason,
                    }));
                }
                return Task.FromResult(Tokens());
            }
            if (request.Method == HttpMethod.Post && path == "/api/v1/auth/refresh")
            {
                Refreshes++;
                return Task.FromResult(RefuseRefresh
                    ? Json(HttpStatusCode.Unauthorized, new { error = "invalid refresh token" })
                    : Tokens());
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private HttpResponseMessage Tokens()
        {
            _issued++;
            var exp = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
            return Json(HttpStatusCode.OK, new
            {
                node_id = NodeId,
                access_token = Jwt(exp, $"access-{_issued}"),
                refresh_token = $"refresh-{_issued}",
                expires_in = (long)Lifetime.TotalSeconds,
                number = Number,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
    }

    /// <summary>
    /// An unsigned JWT: the client only reads the payload's exp. The signature part
    /// carries a name ("access-1", ...) so a test can tell which token it got.
    /// </summary>
    private static string Jwt(long exp, string name)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("{\"alg\":\"HS256\"}")}.{B64($"{{\"exp\":{exp}}}")}.{name}";
    }

    private static string? Name(string? token) => token?[(token.LastIndexOf('.') + 1)..];
}
