using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SdpFeedbackTests
{
    private const string Fingerprint =
        "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF";

    // What Chrome offers for a receive-only video and a data channel.
    private static readonly string BrowserOffer = string.Join("\r\n",
        "v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", "a=group:BUNDLE 0 1", "a=msid-semantic: WMS",
        "m=video 9 UDP/TLS/RTP/SAVPF 96 97 103", "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle", Fingerprint,
        "a=setup:actpass", "a=mid:0", "a=recvonly", "a=rtcp-mux", "a=rtcp-rsize",
        "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 goog-remb", "a=rtcp-fb:96 transport-cc", "a=rtcp-fb:96 ccm fir",
        "a=rtcp-fb:96 nack", "a=rtcp-fb:96 nack pli", "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96",
        "a=rtpmap:103 H264/90000", "a=rtcp-fb:103 goog-remb", "a=rtcp-fb:103 transport-cc", "a=rtcp-fb:103 ccm fir",
        "a=rtcp-fb:103 nack", "a=rtcp-fb:103 nack pli", $"a=fmtp:103 {VideoCodecNegotiation.H264Parameters}",
        "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", Fingerprint,
        "a=setup:actpass", "a=mid:1", "a=sctp-port:5000", "");

    /// <summary>
    /// Regression: the agent's answer offered only transport-cc, so the browser never sent
    /// PLI and the picture froze for 3-10 s after a lost packet (until the periodic keyframe).
    /// With PLI alone it still froze for 3-4 s: Chrome waits that long before it asks.
    /// </summary>
    [Theory]
    [InlineData("vp8", 96)]
    [InlineData("h264", 103)]
    public void TheBrowserMayAskForLostPacketsAndKeyframes(string codec, int payloadType)
    {
        using var pc = PeerConnections.Create(null);
        pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false,
            new List<SDPAudioVideoMediaFormat> { VideoCodecNegotiation.ToSdp(VideoCodecNegotiation.FormatFor(codec)) }, MediaStreamStatusEnum.SendOnly));
        Assert.Equal(SetDescriptionResultEnum.OK,
            pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = BrowserOffer }));

        Assert.True(pc.VideoStream.IsNackAgreed); // SIPSorcery keeps what it sends, to send it again
        var feedback = pc.createAnswer(null).sdp.Split("\r\n").Where(l => l.StartsWith("a=rtcp-fb:", StringComparison.Ordinal));

        Assert.Equal(new[] { $"a=rtcp-fb:{payloadType} ccm fir", $"a=rtcp-fb:{payloadType} nack", $"a=rtcp-fb:{payloadType} nack pli" }, feedback.Order());
    }
}
