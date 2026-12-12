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

    private static ControlPlaneAuthClient CreateClient(FakeControlPlane server)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var config = new AgentConfig
        {
            NodeId = NodeId,
            ControlPlaneUrl = "http://control-plane.test",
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/v1/register")
            {
                Registers++;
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
