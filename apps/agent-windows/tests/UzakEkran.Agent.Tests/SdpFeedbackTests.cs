using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SdpFeedbackTests
{
    private const string Fingerprint =
        "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF";

    // What Chrome offers for a receive-only VP8 video and a data channel.
    private static readonly string BrowserOffer = string.Join("\r\n",
        "v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", "a=group:BUNDLE 0 1", "a=msid-semantic: WMS",
        "m=video 9 UDP/TLS/RTP/SAVPF 96 97", "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle", Fingerprint,
        "a=setup:actpass", "a=mid:0", "a=recvonly", "a=rtcp-mux", "a=rtcp-rsize",
        "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 goog-remb", "a=rtcp-fb:96 transport-cc", "a=rtcp-fb:96 ccm fir",
        "a=rtcp-fb:96 nack", "a=rtcp-fb:96 nack pli", "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96",
        "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", Fingerprint,
        "a=setup:actpass", "a=mid:1", "a=sctp-port:5000", "");

    /// <summary>
    /// Regression: the agent's answer offered only transport-cc, so the browser never sent
    /// PLI and the picture froze for 3-10 s after a lost packet (until the periodic keyframe).
    /// </summary>
    [Fact]
    public void SipSorceryAnswer_GetsKeyframeRequests()
    {
        using var pc = PeerConnections.Create(null);
        pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { new(VideoCodecsEnum.VP8, 96) }, MediaStreamStatusEnum.SendOnly));
        Assert.Equal(SetDescriptionResultEnum.OK,
            pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = BrowserOffer }));
        var answer = pc.createAnswer(null);
        Assert.DoesNotContain("a=rtcp-fb:96 nack pli", answer.sdp);

        var sdp = SdpFeedback.AddKeyframeRequests(answer.sdp);

        Assert.Contains("a=rtcp-fb:96 nack pli\r\n", sdp);
        Assert.Contains("a=rtcp-fb:96 ccm fir\r\n", sdp);
        Assert.DoesNotContain("a=rtcp-fb:96 nack\r\n", sdp); // the agent does not retransmit
        Assert.NotNull(SDP.ParseSDPDescription(sdp));
    }

    [Fact]
    public void AddsAfterTheCodecsFeedback_AndLeavesOtherSectionsAlone()
    {
        var sdp = string.Join("\r\n",
            "v=0", "m=video 9 UDP/TLS/RTP/SAVP 96 97", "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 transport-cc",
            "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96", "a=sendonly",
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:1", "");

        var result = SdpFeedback.AddKeyframeRequests(sdp);

        Assert.Equal(string.Join("\r\n",
            "v=0", "m=video 9 UDP/TLS/RTP/SAVP 96 97", "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 transport-cc",
            "a=rtcp-fb:96 nack pli", "a=rtcp-fb:96 ccm fir",
            "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96", "a=sendonly",
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:1", ""), result);
    }

    [Fact]
    public void IsIdempotent_AndKeepsLfLineEndings()
    {
        var sdp = "v=0\nm=video 9 RTP/AVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack pli\n";

        var once = SdpFeedback.AddKeyframeRequests(sdp);
        var twice = SdpFeedback.AddKeyframeRequests(once);

        Assert.Equal("v=0\nm=video 9 RTP/AVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack pli\na=rtcp-fb:96 ccm fir\n", once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void NoVideo_IsUnchanged()
    {
        var sdp = "v=0\r\nm=audio 9 RTP/AVP 0\r\na=rtpmap:0 PCMU/8000\r\n";
        Assert.Equal(sdp, SdpFeedback.AddKeyframeRequests(sdp));
        Assert.Equal("", SdpFeedback.AddKeyframeRequests(""));
    }
}
