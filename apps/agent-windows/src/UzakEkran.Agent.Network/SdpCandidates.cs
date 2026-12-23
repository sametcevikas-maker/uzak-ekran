using System;
using System.Linq;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Puts the ICE candidates of a description where a browser reads them.
///
/// All sections share one transport (BUNDLE), and Chromium takes its candidates only from the
/// first section. SIPSorcery writes them in the audio section, which the panel offers second,
/// so the addresses in the answer were never used: a session depended entirely on the ones
/// sent after it, one message each.
/// </summary>
public static class SdpCandidates
{
    /// <summary>Returns the description with every candidate line in its first media section.</summary>
    public static string MoveToFirstSection(string sdp)
    {
        if (string.IsNullOrEmpty(sdp))
        {
            return sdp;
        }
        var newline = sdp.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = sdp.Split(newline).ToList();
        var candidates = lines.Where(IsCandidate).ToList();
        lines.RemoveAll(IsCandidate);
        var first = lines.FindIndex(l => l.StartsWith("m=", StringComparison.Ordinal));
        if (candidates.Count == 0 || first < 0)
        {
            return sdp;
        }

        var end = lines.FindIndex(first + 1, l => l.Length == 0 || l.StartsWith("m=", StringComparison.Ordinal));
        lines.InsertRange(end < 0 ? lines.Count : end, candidates);
        return string.Join(newline, lines);
    }

    private static bool IsCandidate(string line) =>
        line.StartsWith("a=candidate:", StringComparison.Ordinal) || line == "a=end-of-candidates";
}
