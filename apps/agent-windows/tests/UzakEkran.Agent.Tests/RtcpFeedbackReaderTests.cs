using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class RtcpFeedbackReaderTests
{
    private const uint VideoSsrc = 1111;
    private const uint ViewerSsrc = 9999;

    private static ReceptionReportSample Block(uint ssrc, byte lost) =>
        new(ssrc, lost, 0, 100, 5, 0, 0);

    private static RTCPCompoundPacket ReceiverReport(params ReceptionReportSample[] blocks) =>
        new(new RTCPReceiverReport(ViewerSsrc, new List<ReceptionReportSample>(blocks)).GetBytes());

    [Fact]
    public void ReceiverReport_GivesTheFractionLostOfTheVideo()
    {
        var feedback = RtcpFeedbackReader.FromReport(ReceiverReport(Block(VideoSsrc, 64)), VideoSsrc);

        Assert.NotNull(feedback);
        Assert.Equal(64, feedback!.FractionLost);
        Assert.Null(feedback.RttMs);
        Assert.Null(feedback.RembBps);
    }

    [Fact]
    public void ZeroLoss_IsStillFeedback()
    {
        // "Nothing lost" is what lets the controller climb back up, so it must not read as "no report".
        var feedback = RtcpFeedbackReader.FromReport(ReceiverReport(Block(VideoSsrc, 0)), VideoSsrc);

        Assert.NotNull(feedback);
        Assert.Equal(0, feedback!.FractionLost);
    }

    [Fact]
    public void BlocksAboutOtherStreams_AreIgnored()
    {
        var audioOnly = ReceiverReport(Block(2222, 200));
        Assert.Null(RtcpFeedbackReader.FromReport(audioOnly, VideoSsrc));

        var both = ReceiverReport(Block(2222, 200), Block(VideoSsrc, 10));
        Assert.Equal(10, RtcpFeedbackReader.FromReport(both, VideoSsrc)!.FractionLost);
    }

    [Fact]
    public void WithoutAKnownSsrc_TheWorstBlockDecides()
    {
        var report = ReceiverReport(Block(VideoSsrc, 10), Block(2222, 50));

        Assert.Equal(50, RtcpFeedbackReader.FromReport(report, null)!.FractionLost);
    }

    [Fact]
    public void SenderReportsCarryReceptionBlocksToo()
    {
        var sr = new RTCPSenderReport(ViewerSsrc, 0, 0, 0, 0, new List<ReceptionReportSample> { Block(VideoSsrc, 30) });
        var report = new RTCPCompoundPacket(sr.GetBytes());

        Assert.Equal(30, RtcpFeedbackReader.FromReport(report, VideoSsrc)!.FractionLost);
    }

    [Fact]
    public void ReportsWithoutReceptionBlocks_GiveNothing()
    {
        var pli = new RTCPCompoundPacket(new RTCPFeedback(ViewerSsrc, VideoSsrc, PSFBFeedbackTypesEnum.PLI).GetBytes());

        Assert.Null(RtcpFeedbackReader.FromReport(pli, VideoSsrc));
        Assert.Null(RtcpFeedbackReader.FromReport(ReceiverReport(), VideoSsrc));
        Assert.Null(RtcpFeedbackReader.FromReport(null, VideoSsrc));
    }

    [Fact]
    public void LossInAReport_LowersTheControllersTarget()
    {
        // The two together, as WebRtcClient connects them: a report with 30% loss makes the
        // controller lower the bitrate the encoder is given.
        var abr = new BitrateController(NullLogger.Instance,
            new BitrateControllerConfig { StartBitrateKbps = 8000, MinBitrateKbps = 500, MaxBitrateKbps = 30000 });
        Assert.Equal(8000, abr.GetTargetBitrateKbps());

        abr.OnRtcpFeedback(RtcpFeedbackReader.FromReport(ReceiverReport(Block(VideoSsrc, 77)), VideoSsrc)!);

        Assert.True(abr.GetTargetBitrateKbps() < 8000);
        Assert.Equal(BitrateState.Drain, abr.State);
    }
}
