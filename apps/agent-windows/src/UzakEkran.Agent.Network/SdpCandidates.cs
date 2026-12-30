using System.Linq;

namespace UzakEkran.Agent.Network;

/// <summary>ICE candidates in a description.</summary>
public static class SdpCandidates
{
    /// <summary>
    /// Returns a received description without its end-of-candidates lines. SIPSorcery ignores every
    /// candidate that is signaled after such a line, but the other side may still send some: an
    /// agent repeats its candidates one by one after the description.
    /// </summary>
    public static string WithoutEnd(string sdp) =>
        string.Join('\n', sdp.Split('\n').Where(l => l.TrimEnd('\r') != "a=end-of-candidates"));
}
