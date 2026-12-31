using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SdpHeaderExtensionsTests
{
    private const string PlayoutDelay = "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay";

    private static readonly string BrowserOffer = string.Join("\r\n",
        "v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", "a=group:BUNDLE 0",
        "a=extmap-allow-mixed", "m=video 9 UDP/TLS/RTP/SAVPF 96", "c=IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx",
        "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF",
        "a=setup:actpass", "a=mid:0",
        $"a=extmap:4 {SdpHeaderExtensions.TransportSequence}", $"a=extmap:5 {PlayoutDelay}",
        "a=recvonly", "a=rtcp-mux", "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 transport-cc", "");

    [Fact]
    public void OnlyThePacketNumbersAreTakenOut()
    {
        var expected = BrowserOffer.Replace($"a=extmap:4 {SdpHeaderExtensions.TransportSequence}\r\n", "");
        Assert.NotEqual(BrowserOffer, expected);
        Assert.Equal(expected, SdpHeaderExtensions.WithoutTransportSequence(BrowserOffer));
        Assert.Equal(expected, SdpHeaderExtensions.WithoutTransportSequence(expected));
    }

    /// <summary>
    /// Regression: with the numbers on every packet a full video packet was 3 bytes too long for
    /// the mesh over IPv6. SIPSorcery agrees to them whenever they are offered, and then writes them.
    /// </summary>
    [Fact]
    public void TheAnswerDoesNotAgreeToPacketNumbers()
    {
        Assert.Contains(SdpHeaderExtensions.TransportSequence, AnswerTo(BrowserOffer));
        Assert.DoesNotContain(SdpHeaderExtensions.TransportSequence, AnswerTo(SdpHeaderExtensions.WithoutTransportSequence(BrowserOffer)));
    }

    private static string AnswerTo(string offer)
    {
        using var pc = PeerConnections.Create(null);
        pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false,
            new List<SDPAudioVideoMediaFormat> { VideoCodecNegotiation.ToSdp(VideoCodecNegotiation.FormatFor("vp8")) }, MediaStreamStatusEnum.SendOnly));
        Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));
        return pc.createAnswer(null).sdp;
    }
}
