using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SdpCandidatesTests
{
    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void WithoutEnd_LeavesTheRest(string newline)
    {
        string Sdp(params string[] lines) => string.Join(newline, lines) + newline;
        const string host = "a=candidate:1 1 udp 2113937663 192.0.2.2 54822 typ host generation 0";

        Assert.Equal(
            Sdp("v=0", "m=audio 9 UDP/TLS/RTP/SAVP 0", host, "a=mid:0", "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:1"),
            SdpCandidates.WithoutEnd(Sdp("v=0", "m=audio 9 UDP/TLS/RTP/SAVP 0", host, "a=end-of-candidates", "a=mid:0",
                "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=end-of-candidates", "a=mid:1")));
    }

    /// <summary>
    /// Chromium takes the candidates of a bundled connection only from the first section; where
    /// they were in another one, a session depended on the ones sent after the answer.
    /// </summary>
    [Fact]
    public async Task AnAnswer_HasItsCandidatesInTheFirstSection()
    {
        using var panel = PeerConnections.Create(null);
        panel.addTrack(new MediaStreamTrack(new List<VideoFormat> { new(VideoCodecsEnum.VP8, 96) }, MediaStreamStatusEnum.RecvOnly));
        panel.addTrack(new MediaStreamTrack(new AudioFormat(AudioCodecsEnum.OPUS, 111, 48000, 2), MediaStreamStatusEnum.RecvOnly));
        await panel.createDataChannel("input");
        using var agent = PeerConnections.Create(null);
        agent.addTrack(new MediaStreamTrack(new List<VideoFormat> { new(VideoCodecsEnum.VP8, 96) }, MediaStreamStatusEnum.SendOnly));
        agent.addTrack(WebRtcClient.CreateAudioTrack());
        await agent.createDataChannel("input");

        Assert.Equal(SetDescriptionResultEnum.OK, agent.setRemoteDescription(panel.createOffer()));
        var sections = agent.createAnswer().sdp.Split("\r\nm=");

        Assert.Equal(4, sections.Length); // the part before the first section, video, audio, application
        Assert.Contains("a=candidate:", sections[1]);
    }
}
