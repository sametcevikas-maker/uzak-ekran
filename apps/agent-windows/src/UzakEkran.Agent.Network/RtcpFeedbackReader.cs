using System;
using SIPSorcery.Net;
using UzakEkran.Agent.Encode;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Reads what the viewer's browser says about the video it receives (the reception report in
/// its RTCP receiver report) and hands it to the adaptive bitrate controller in the form that
/// controller wants.
/// </summary>
public static class RtcpFeedbackReader
{
    /// <summary>
    /// Returns the loss the report states for the video stream, or null when the report holds no
    /// reception report for it (a PLI, a NACK, a report about audio, a plain sender report).
    /// </summary>
    /// <param name="report">The RTCP packet the peer connection received.</param>
    /// <param name="videoSsrc">
    /// The SSRC of the video the agent sends. A reception report names the stream it is about, so
    /// with this given, blocks about other streams are ignored. Null accepts every block.
    /// </param>
    /// <remarks>
    /// Only the fraction lost is read. The round-trip time is not: it needs the middle 32 bits of
    /// the NTP time of the sender report the browser answers, and the agent does not keep those.
    /// The controller only logs the round-trip time, so leaving it out costs nothing.
    /// </remarks>
    public static RtcpFeedback? FromReport(RTCPCompoundPacket? report, uint? videoSsrc)
    {
        if (report == null) return null;

        byte? worst = null;
        Take(report.ReceiverReport?.ReceptionReports, videoSsrc, ref worst);
        Take(report.SenderReport?.ReceptionReports, videoSsrc, ref worst);

        return worst is byte lost ? new RtcpFeedback { FractionLost = lost } : null;
    }

    private static void Take(System.Collections.Generic.List<ReceptionReportSample>? blocks, uint? videoSsrc, ref byte? worst)
    {
        if (blocks == null) return;
        foreach (var block in blocks)
        {
            if (videoSsrc is uint ssrc && block.SSRC != ssrc) continue;
            // Several blocks (more than one viewer stream): the worst one decides.
            if (worst is null || block.FractionLost > worst) worst = block.FractionLost;
        }
    }
}
