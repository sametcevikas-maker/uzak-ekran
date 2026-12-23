using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SdpCandidatesTests
{
    private const string Host = "a=candidate:1 1 udp 2113937663 192.0.2.2 54822 typ host generation 0";
    private const string Mapped = "a=candidate:2 1 udp 1677730047 198.51.100.7 29549 typ srflx raddr 0.0.0.0 rport 0 generation 0";

    private static string Sdp(params string[] lines) => string.Join("\r\n", lines) + "\r\n";

    // As SIPSorcery answers the panel (video first, then audio).
    [Fact]
    public void CandidatesOfTheAudioSection_MoveToTheFirstOne()
    {
        var answer = Sdp("v=0", "a=group:BUNDLE 0 1 2",
            "m=video 9 UDP/TLS/RTP/SAVP 96", "a=mid:0",
            "m=audio 9 UDP/TLS/RTP/SAVP 111", Host, Mapped, "a=end-of-candidates", "a=mid:1",
            "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:2");

        Assert.Equal(
            Sdp("v=0", "a=group:BUNDLE 0 1 2",
                "m=video 9 UDP/TLS/RTP/SAVP 96", "a=mid:0", Host, Mapped, "a=end-of-candidates",
                "m=audio 9 UDP/TLS/RTP/SAVP 111", "a=mid:1",
                "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:2"),
            SdpCandidates.MoveToFirstSection(answer));
    }

    [Fact]
    public void ASingleSection_KeepsItsCandidates()
    {
        var answer = Sdp("v=0", "m=video 9 UDP/TLS/RTP/SAVP 96", "a=mid:0", Host);
        Assert.Equal(answer, SdpCandidates.MoveToFirstSection(answer));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v=0\r\nm=video 9 UDP/TLS/RTP/SAVP 96\r\na=mid:0\r\n")]
    public void WithoutCandidates_NothingChanges(string sdp)
    {
        Assert.Equal(sdp, SdpCandidates.MoveToFirstSection(sdp));
    }
}
