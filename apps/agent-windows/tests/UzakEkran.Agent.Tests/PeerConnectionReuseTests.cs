using SIPSorcery.Net;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class PeerConnectionReuseTests
{
    [Fact]
    public void FirstOfferOnAFreshConnection_KeepsIt()
    {
        Assert.False(WebRtcClient.NeedsNewPeerConnection(false, RTCPeerConnectionState.@new));
    }

    // Regression: after the panel page was reloaded, its new offer was applied to the
    // connection of the previous session and never connected.
    [Theory]
    [InlineData(true, RTCPeerConnectionState.connected)]
    [InlineData(true, RTCPeerConnectionState.connecting)]
    [InlineData(false, RTCPeerConnectionState.closed)]
    [InlineData(false, RTCPeerConnectionState.failed)]
    [InlineData(false, RTCPeerConnectionState.disconnected)]
    public void OfferAfterASession_GetsANewConnection(bool remoteDescriptionSet, RTCPeerConnectionState state)
    {
        Assert.True(WebRtcClient.NeedsNewPeerConnection(remoteDescriptionSet, state));
    }
}
