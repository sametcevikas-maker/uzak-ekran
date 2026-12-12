using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Adds keyframe-request feedback to the video payloads of an SDP.
///
/// SIPSorcery advertises only "transport-cc" for video. Without "nack pli" / "ccm fir"
/// the browser never asks for a keyframe: after a lost packet its decoder waits for the
/// next periodic keyframe and the picture freezes for seconds. With them it sends RTCP
/// PLI/FIR, which <see cref="WebRtcClient"/> answers with a keyframe. Plain "nack" is
/// not added: the agent does not retransmit, so the browser would only wait longer.
/// </summary>
public static class SdpFeedback
{
    private static readonly string[] KeyframeRequests = { "nack pli", "ccm fir" };

    /// <summary>Returns the SDP with "nack pli" and "ccm fir" for every video payload type.</summary>
    public static string AddKeyframeRequests(string sdp)
    {
        if (string.IsNullOrEmpty(sdp))
        {
            return sdp;
        }

        var newline = sdp.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = sdp.Split(newline).ToList();
        var output = new List<string>(lines.Count + 8);

        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (!line.StartsWith("m=video ", StringComparison.Ordinal))
            {
                output.Add(line);
                i++;
                continue;
            }

            // One video media section: from its m= line to the next m= line.
            var end = i + 1;
            while (end < lines.Count && !lines[end].StartsWith("m=", StringComparison.Ordinal))
            {
                end++;
            }
            var section = lines.GetRange(i, end - i);
            output.AddRange(AddToSection(section));
            i = end;
        }

        return string.Join(newline, output);
    }

    private static List<string> AddToSection(List<string> section)
    {
        // m=video <port> <proto> <pt> <pt> ...
        var payloadTypes = section[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(3).ToList();
        var result = new List<string>(section);

        foreach (var pt in payloadTypes)
        {
            // Only real codecs (with an rtpmap), not rtx/red/ulpfec.
            var rtpmapIndex = result.FindIndex(l => l.StartsWith($"a=rtpmap:{pt} ", StringComparison.Ordinal));
            if (rtpmapIndex < 0)
            {
                continue;
            }
            var codec = result[rtpmapIndex].Substring($"a=rtpmap:{pt} ".Length);
            if (codec.StartsWith("rtx/", StringComparison.OrdinalIgnoreCase) ||
                codec.StartsWith("red/", StringComparison.OrdinalIgnoreCase) ||
                codec.StartsWith("ulpfec/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prefix = $"a=rtcp-fb:{pt} ";
            var insertAt = rtpmapIndex + 1;
            while (insertAt < result.Count &&
                   (result[insertAt].StartsWith(prefix, StringComparison.Ordinal) ||
                    result[insertAt].StartsWith($"a=fmtp:{pt} ", StringComparison.Ordinal)))
            {
                insertAt++;
            }

            foreach (var feedback in KeyframeRequests)
            {
                var attribute = prefix + feedback;
                if (!result.Contains(attribute))
                {
                    result.Insert(insertAt++, attribute);
                }
            }
        }

        return result;
    }
}
