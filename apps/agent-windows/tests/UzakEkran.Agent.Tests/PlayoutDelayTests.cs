using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class PlayoutDelayTests
{
    // Trimmed from a Chrome 131 offer: audio first, then video, each with its own extmaps.
    private const string ChromeOffer =
        "v=0\r\n" +
        "o=- 1 2 IN IP4 127.0.0.1\r\n" +
        "s=-\r\n" +
        "t=0 0\r\n" +
        "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\n" +
        "a=mid:0\r\n" +
        "a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level\r\n" +
        "a=rtpmap:111 opus/48000/2\r\n" +
        "m=video 9 UDP/TLS/RTP/SAVPF 96 102\r\n" +
        "a=mid:1\r\n" +
        "a=extmap:2 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time\r\n" +
        "a=extmap:6 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay\r\n" +
        "a=extmap:13 urn:3gpp:video-orientation\r\n" +
        "a=rtpmap:96 VP8/90000\r\n" +
        "a=rtpmap:102 H264/90000\r\n";

    [Fact]
    public void FindsTheIdInTheVideoSection()
    {
        Assert.Equal(6, PlayoutDelay.FindId(ChromeOffer));
    }

    [Fact]
    public void NotOffered_GivesNull()
    {
        Assert.Null(PlayoutDelay.FindId(ChromeOffer.Replace("playout-delay", "something-else")));
        Assert.Null(PlayoutDelay.FindId(null));
        // Only in the audio section: not ours.
        var audioOnly = ChromeOffer
            .Replace("a=extmap:6 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay\r\n", "")
            .Replace("a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level", "a=extmap:1 " + PlayoutDelay.Uri);
        Assert.Null(PlayoutDelay.FindId(audioOnly));
    }

    [Fact]
    public void TwoByteIds_AreNotUsed()
    {
        // SIPSorcery only writes one-byte header elements (ids 1-14).
        Assert.Null(PlayoutDelay.FindId(ChromeOffer.Replace("a=extmap:6 ", "a=extmap:15 ")));
    }

    [Fact]
    public void AnswerGetsTheExtmapInItsVideoSectionOnce()
    {
        const string answer =
            "v=0\r\n" +
            "m=audio 9 UDP/TLS/RTP/SAVPF 111\r\n" +
            "a=mid:0\r\n" +
            "a=rtpmap:111 opus/48000/2\r\n" +
            "m=video 9 UDP/TLS/RTP/SAVPF 102\r\n" +
            "a=mid:1\r\n" +
            "a=rtpmap:102 H264/90000\r\n";

        var result = PlayoutDelay.AddToAnswer(answer, 6);

        var lines = result.Split("\r\n");
        var mid = System.Array.IndexOf(lines, "a=mid:1");
        Assert.Equal("a=extmap:6 " + PlayoutDelay.Uri, lines[mid + 1]);
        Assert.Single(lines, l => l.Contains("playout-delay"));
        Assert.Equal(result, PlayoutDelay.AddToAnswer(result, 6));
        Assert.Equal("v=0\r\nm=audio 9 X 111\r\n", PlayoutDelay.AddToAnswer("v=0\r\nm=audio 9 X 111\r\n", 6));
    }

    [Fact]
    public void Packets_CarryZeroMinAndMax()
    {
        var ext = new PlayoutDelay.Extension(6);
        // One-byte element: id 6, length 3 (encoded as 2), then min = max = 0.
        Assert.Equal(new byte[] { 0x62, 0, 0, 0 }, ext.Marshal());
        Assert.Equal(PlayoutDelay.Uri, ext.Uri);
    }
}
