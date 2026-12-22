using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.Net;

namespace UzakEkran.Agent.Network;

/// <summary>
/// The RTP playout-delay header extension (webrtc.org experiments) with min = max = 0.
///
/// A browser buffers received video for smooth playback: it holds each frame until a render
/// time computed from its jitter estimate and expected decode time. For a remote desktop,
/// where the picture answers the user's own mouse, that wait is pure lag. A zero playout delay
/// tells Chrome to decode and draw each frame the moment it is complete (its low-latency
/// renderer). SIPSorcery 10 neither parses this extension from the offer nor answers it, so
/// <see cref="FindId"/> reads its id from the offer, <see cref="AddToAnswer"/> writes the
/// extmap into the answer and <see cref="Extension"/> puts the 3 bytes on every video packet.
/// </summary>
public static class PlayoutDelay
{
    public const string Uri = "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay";

    /// <summary>The extension's id in the offer's video section, or null when not offered.</summary>
    public static int? FindId(string? sdp)
    {
        foreach (var line in VideoSection(sdp))
        {
            if (!line.StartsWith("a=extmap:", StringComparison.Ordinal))
            {
                continue;
            }
            // a=extmap:<id>[/<direction>] <uri> [<attributes>]
            var parts = line.Substring("a=extmap:".Length).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[1] != Uri)
            {
                continue;
            }
            var idText = parts[0].Split('/')[0];
            // One-byte header form: ids 1-14.
            if (int.TryParse(idText, out var id) && id >= 1 && id <= 14)
            {
                return id;
            }
        }
        return null;
    }

    /// <summary>Returns the answer with the extension's extmap in its (first) video section.</summary>
    public static string AddToAnswer(string sdp, int id)
    {
        if (string.IsNullOrEmpty(sdp))
        {
            return sdp;
        }
        var newline = sdp.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = sdp.Split(newline).ToList();
        var start = lines.FindIndex(l => l.StartsWith("m=video ", StringComparison.Ordinal));
        if (start < 0)
        {
            return sdp;
        }
        var end = start + 1;
        while (end < lines.Count && !lines[end].StartsWith("m=", StringComparison.Ordinal))
        {
            end++;
        }
        var section = lines.GetRange(start, end - start);
        if (section.Any(l => l.StartsWith("a=extmap:", StringComparison.Ordinal) && l.Contains(Uri, StringComparison.Ordinal)))
        {
            return sdp;
        }

        // After the section's last extmap, else after its a=mid (attributes before the rtpmaps).
        var insertAt = section.FindLastIndex(l => l.StartsWith("a=extmap:", StringComparison.Ordinal));
        if (insertAt < 0) insertAt = section.FindIndex(l => l.StartsWith("a=mid:", StringComparison.Ordinal));
        if (insertAt < 0) insertAt = 0;
        lines.Insert(start + insertAt + 1, $"a=extmap:{id} {Uri}");
        return string.Join(newline, lines);
    }

    /// <summary>
    /// The extension SIPSorcery writes on every packet of a local track: a one-byte header
    /// element, length 3, holding two 12-bit delays (min, max) in 10 ms units, here both 0.
    /// </summary>
    public sealed class Extension : RTPHeaderExtension
    {
        public Extension(int id)
            : base(id, PlayoutDelay.Uri, 3, RTPHeaderExtensionType.OneByte, SDPMediaTypesEnum.video)
        {
        }

        public override void Set(object obj)
        {
        }

        public override byte[] Marshal() => new byte[] { (byte)((Id << 4) | (ExtensionSize - 1)), 0, 0, 0 };

        public override object Unmarshal(RTPHeader header, byte[] data) => null!;
    }

    private static IEnumerable<string> VideoSection(string? sdp)
    {
        if (string.IsNullOrEmpty(sdp))
        {
            yield break;
        }
        var inVideo = false;
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                if (inVideo) yield break;
                inVideo = line.StartsWith("m=video ", StringComparison.Ordinal);
                continue;
            }
            if (inVideo) yield return line;
        }
    }
}
