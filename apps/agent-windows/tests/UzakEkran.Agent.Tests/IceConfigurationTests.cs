using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class IceConfigurationTests
{
    // Regression: the panel ran on a PC that reached this one only over Tailscale (the two
    // Wi-Fi networks of the same modem isolate their clients). SIPSorcery offered only the
    // default-route address, so the device showed online but the video failed after ~15 s.
    [Fact]
    public void ByDefault_AllInterfacesAreOffered()
    {
        var config = WebRtcClient.BuildRtcConfiguration(new NetworkConfig(), NullLogger.Instance);

        Assert.True(config.X_ICEIncludeAllInterfaceAddresses);
    }

    [Fact]
    public void Setting_CanLimitCandidatesToTheDefaultRoute()
    {
        var config = WebRtcClient.BuildRtcConfiguration(
            new NetworkConfig { IceIncludeAllInterfaces = false }, NullLogger.Instance);

        Assert.False(config.X_ICEIncludeAllInterfaceAddresses);
    }

    [Fact]
    public void IceServersAndPolicy_AreKept()
    {
        var config = WebRtcClient.BuildRtcConfiguration(new NetworkConfig
        {
            StunServers = "stun:a.example:3478, stun:b.example:3478",
            TurnServersJson = "[{\"urls\":\"turn:t.example:3478\",\"username\":\"u\",\"credential\":\"c\"}]",
            IceTransportPolicy = "relay",
        }, NullLogger.Instance);

        Assert.Equal(new[] { "stun:a.example:3478", "stun:b.example:3478", "turn:t.example:3478" },
            config.iceServers.Select(s => s.urls).ToArray());
        Assert.Equal("u", config.iceServers[2].username);
        Assert.Equal(RTCIceTransportPolicy.relay, config.iceTransportPolicy);
    }
}
