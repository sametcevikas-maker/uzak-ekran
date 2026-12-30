using System;
using System.Collections.Generic;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Which video codec a panel session gets. The panel's browser makes the offer and lists VP8
/// first, and SIPSorcery answers in the offerer's order, so offering both codecs would always
/// end in VP8. The agent therefore reads the offer itself and answers with exactly one codec:
/// H.264 when the agent has a working H.264 encoder and the browser can receive
/// packetization-mode=1 (the FU-A packets SIPSorcery sends), VP8 otherwise.
/// </summary>
public static class VideoCodecNegotiation
{
    public const int Vp8PayloadType = 96;
    public const int H264PayloadType = 102;

    /// <summary>
    /// Constrained baseline level 3.1, the profile browsers always decode; level-asymmetry lets
    /// the agent send a higher level (1080p) than it would receive.
    /// </summary>
    public const string H264Parameters = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f";

    /// <summary>
    /// What the browser may ask for when it lost video. The lost packets again (nack): SIPSorcery
    /// resends them, so the picture goes on after about a round trip. A keyframe (PLI, FIR), for
    /// when that is too late: without these its decoder waits for the next periodic keyframe and
    /// the picture freezes for seconds. Not the reports about each packet (transport-cc), which
    /// the agent does not read.
    /// </summary>
    private static readonly string[] Feedback = { "nack", "nack pli", "ccm fir" };

    /// <summary>A video format as the agent puts it in an offer or answer.</summary>
    public static SDPAudioVideoMediaFormat ToSdp(VideoFormat format) =>
        new SDPAudioVideoMediaFormat(format).WithUpdatedRtcpFeedbackMessages(Feedback);

    /// <summary>The SDP format the agent offers for a codec name ("h264" or "vp8").</summary>
    public static VideoFormat FormatFor(string codec) => codec.ToLowerInvariant() switch
    {
        "h264" or "h.264" => new VideoFormat(VideoCodecsEnum.H264, H264PayloadType, VideoFormat.DEFAULT_CLOCK_RATE, H264Parameters),
        "vp8" => new VideoFormat(VideoCodecsEnum.VP8, Vp8PayloadType),
        _ => throw new ArgumentException($"Unsupported video codec {codec}", nameof(codec))
    };

    /// <summary>Codec name ("h264", "vp8") of an SDP video format.</summary>
    public static string CodecName(VideoCodecsEnum codec) => codec switch
    {
        VideoCodecsEnum.H264 => "h264",
        VideoCodecsEnum.VP8 => "vp8",
        _ => codec.ToString().ToLowerInvariant()
    };

    /// <summary>
    /// The video codecs the first active video section of an offer can receive, lower case
    /// ("vp8", "vp9", "h264", "av1"...). H.264 counts only with packetization-mode=1.
    /// </summary>
    public static HashSet<string> OfferedVideoCodecs(string? sdp)
    {
        var codecs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(sdp))
        {
            return codecs;
        }

        var inVideo = false;
        var seenVideo = false;
        var names = new Dictionary<string, string>();
        var parameters = new Dictionary<string, string>();
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                if (inVideo)
                {
                    break; // only the first usable video section
                }
                var parts = line.Split(' ');
                inVideo = !seenVideo && parts[0] == "m=video" && parts.Length > 3 && parts[1] != "0";
                seenVideo |= inVideo;
                continue;
            }
            if (!inVideo)
            {
                continue;
            }

            if (line.StartsWith("a=rtpmap:", StringComparison.Ordinal))
            {
                var rest = line["a=rtpmap:".Length..];
                var space = rest.IndexOf(' ');
                if (space > 0)
                {
                    var pt = rest[..space];
                    var name = rest[(space + 1)..].Split('/')[0].Trim().ToLowerInvariant();
                    names[pt] = name;
                }
            }
            else if (line.StartsWith("a=fmtp:", StringComparison.Ordinal))
            {
                var rest = line["a=fmtp:".Length..];
                var space = rest.IndexOf(' ');
                if (space > 0)
                {
                    parameters[rest[..space]] = rest[(space + 1)..];
                }
            }
        }

        foreach (var (pt, name) in names)
        {
            if (name == "h264")
            {
                if (parameters.TryGetValue(pt, out var fmtp) && HasPacketizationMode1(fmtp))
                {
                    codecs.Add("h264");
                }
            }
            else
            {
                codecs.Add(name);
            }
        }
        return codecs;
    }

    private static bool HasPacketizationMode1(string fmtp)
    {
        foreach (var pair in fmtp.Split(';'))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim().Equals("packetization-mode", StringComparison.OrdinalIgnoreCase))
            {
                return kv[1].Trim() == "1";
            }
        }
        return false;
    }

    /// <summary>
    /// The first of the agent's codecs (preferred first) that the offer accepts; the last one
    /// (VP8, which every WebRTC browser must take) when the offer names none of them.
    /// </summary>
    public static string Choose(IReadOnlyList<string> available, string? offerSdp)
    {
        if (available.Count == 0)
        {
            return "vp8";
        }
        var offered = OfferedVideoCodecs(offerSdp);
        foreach (var codec in available)
        {
            if (offered.Contains(codec))
            {
                return codec;
            }
        }
        return available[^1];
    }
}
