using System;
using System.Linq;

namespace UzakEkran.Agent.Network;

/// <summary>RTP header extensions in a description.</summary>
public static class SdpHeaderExtensions
{
    public const string TransportSequence = "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01";

    /// <summary>
    /// Returns a panel's offer without the numbers for reports about each packet (transport-cc).
    /// The agent does not ask for those reports, but SIPSorcery writes the numbers on every packet
    /// when they are offered. Next to the playout delay they take 4 bytes, and a full video packet
    /// is then 1283 bytes over IPv6: 3 more than a VPN such as the mesh or Tailscale carries, so
    /// that each one travels as two and is lost when either is.
    /// </summary>
    public static string WithoutTransportSequence(string sdp) =>
        string.Join('\n', sdp.Split('\n').Where(l => !(l.StartsWith("a=extmap:", StringComparison.Ordinal) && l.Contains(TransportSequence, StringComparison.Ordinal))));
}
