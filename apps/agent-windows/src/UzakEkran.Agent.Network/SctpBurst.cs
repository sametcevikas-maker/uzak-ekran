using System.Runtime.CompilerServices;
using SIPSorcery.Net;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Lets the data channels fill a fast line. SIPSorcery sends at most 4 packets each time an
/// acknowledgement arrives, and acknowledgements that arrive together count as one. On a line with
/// 20 ms round trip that held a download at 1-2 MB/s, whatever the line could carry, because the
/// congestion window only grows while it is full. The library has no setting for it.
/// </summary>
public static class SctpBurst
{
    /// <summary>Packets of 1300 bytes sent at once, when the congestion window has room for them.</summary>
    public const int Packets = 16;

    /// <summary>
    /// Raises the limit on a connection that hasn't been negotiated yet.
    /// Returns false when this SIPSorcery version keeps it elsewhere: transfers then work, but slowly.
    /// </summary>
    public static bool Raise(RTCPeerConnection connection)
    {
        try
        {
            MaxBurst(Sender(connection.sctp.RTCSctpAssociation)) = Packets;
            return true;
        }
        catch (Exception ex) when (ex is MissingFieldException or NullReferenceException)
        {
            return false;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_dataSender")]
    private static extern ref SctpDataSender Sender(SctpAssociation association);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_maxBurst")]
    private static extern ref int MaxBurst(SctpDataSender sender);
}
