using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

/// <summary>
/// How SIPSorcery answers the panel's offer with and without the agent's audio track, for
/// new and old panels and agents (they are upgraded separately).
/// </summary>
public class AudioNegotiationTests
{
    private const string Fingerprint =
        "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF";

    private static readonly string[] Video =
    {
        "m=video 9 UDP/TLS/RTP/SAVPF 96 97", "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle", Fingerprint,
        "a=setup:actpass", "a=mid:0", "a=recvonly", "a=rtcp-mux", "a=rtcp-rsize",
        "a=rtpmap:96 VP8/90000", "a=rtcp-fb:96 transport-cc", "a=rtcp-fb:96 nack pli", "a=rtpmap:97 rtx/90000", "a=fmtp:97 apt=96",
    };

    private static readonly string[] Audio =
    {
        "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126", "c=IN IP4 0.0.0.0", "a=rtcp:9 IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", "a=ice-options:trickle", Fingerprint,
        "a=setup:actpass", "a=mid:1", "a=recvonly", "a=rtcp-mux",
        "a=rtpmap:111 opus/48000/2", "a=rtcp-fb:111 transport-cc", "a=fmtp:111 minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1",
        "a=rtpmap:63 red/48000/2", "a=fmtp:63 111/111", "a=rtpmap:9 G722/8000", "a=rtpmap:0 PCMU/8000", "a=rtpmap:8 PCMA/8000",
        "a=rtpmap:13 CN/8000", "a=rtpmap:110 telephone-event/48000", "a=rtpmap:126 telephone-event/8000",
    };

    private static string[] Application(string mid) => new[]
    {
        "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0",
        "a=ice-ufrag:abcd", "a=ice-pwd:abcdefghijklmnopqrstuvwx", Fingerprint,
        "a=setup:actpass", $"a=mid:{mid}", "a=sctp-port:5000",
    };

    private static string Offer(bool withAudio)
    {
        var lines = new List<string> { "v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", withAudio ? "a=group:BUNDLE 0 1 2" : "a=group:BUNDLE 0 1", "a=msid-semantic: WMS" };
        lines.AddRange(Video);
        if (withAudio) lines.AddRange(Audio);
        lines.AddRange(Application(withAudio ? "2" : "1"));
        lines.Add("");
        return string.Join("\r\n", lines);
    }

    private static RTCPeerConnection AgentPeerConnection()
    {
        var pc = PeerConnections.Create(null);
        pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { new(VideoCodecsEnum.VP8, 96) }, MediaStreamStatusEnum.SendOnly));
        pc.createDataChannel("input").Wait();
        return pc;
    }

    private static List<string> MediaLines(string sdp) =>
        sdp.Split("\r\n").Where(l => l.StartsWith("m=", StringComparison.Ordinal)).Select(l => l.Split(' ')[0]).ToList();

    [Fact]
    public void NewPanel_NewAgent_AnswersOpusSendOnly()
    {
        var offer = Offer(withAudio: true);
        Assert.True(AudioSender.OfferReceivesAudio(offer));
        using var pc = AgentPeerConnection();
        pc.addTrack(WebRtcClient.CreateAudioTrack());

        Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));
        var answer = pc.createAnswer(null).sdp;

        Assert.Equal(new[] { "m=video", "m=audio", "m=application" }, MediaLines(answer));
        var audio = answer[answer.IndexOf("m=audio", StringComparison.Ordinal)..answer.IndexOf("m=application", StringComparison.Ordinal)];
        Assert.StartsWith("m=audio 9 UDP/TLS/RTP/SAVP 111 ", audio); // Opus first, with the panel's payload type
        Assert.Contains("a=rtpmap:111 OPUS/48000/2", audio, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("a=sendonly", audio);
        Assert.Contains("a=mid:1", audio);
        // The panel's stereo request is echoed with its payload type.
        Assert.Contains("stereo=1", audio);
    }

    /// <summary>
    /// Why the track is added only when the offer has audio: SIPSorcery appends an audio
    /// m-line the offer lacks, and the browser rejects such an answer (no picture either).
    /// </summary>
    [Fact]
    public void OldPanel_WouldGetAnInvalidAnswer_IfTheTrackWereAdded()
    {
        var offer = Offer(withAudio: false);
        Assert.False(AudioSender.OfferReceivesAudio(offer));

        using (var pc = AgentPeerConnection())
        {
            pc.addTrack(WebRtcClient.CreateAudioTrack());
            pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer });
            Assert.Contains("m=audio", MediaLines(pc.createAnswer(null).sdp));
        }

        using (var pc = AgentPeerConnection()) // what the agent does: no track
        {
            Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));
            Assert.Equal(new[] { "m=video", "m=application" }, MediaLines(pc.createAnswer(null).sdp));
        }
    }

    [Fact]
    public void NewPanel_OldAgent_AnswersAudioInactive()
    {
        using var pc = AgentPeerConnection(); // an agent without the audio track
        Assert.Equal(SetDescriptionResultEnum.OK,
            pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = Offer(withAudio: true) }));
        var answer = pc.createAnswer(null).sdp;

        Assert.Equal(new[] { "m=video", "m=audio", "m=application" }, MediaLines(answer));
        var audio = answer[answer.IndexOf("m=audio", StringComparison.Ordinal)..answer.IndexOf("m=application", StringComparison.Ordinal)];
        Assert.Contains("a=inactive", audio);
    }
}
