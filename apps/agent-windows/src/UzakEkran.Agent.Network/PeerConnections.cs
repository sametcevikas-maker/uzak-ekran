using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Makes peer connections. Each needs a UDP port, and Windows now and then refuses the request for
/// "any free port" with WSAENOBUFS (10055) although ports are free: it gives them in rising order,
/// and refuses when it comes to the end of the range (seen on 30 Dec 2026 after ports 65528 to
/// 65532, in six of six cases). The next request works. SIPSorcery asks again only when the port
/// is in use, so the panel's offer failed and the panel got no answer.
/// </summary>
public static class PeerConnections
{
    // The waits before the 2nd, 3rd... request: 160 ms in all, as the signaling reader waits too.
    private static readonly int[] RetryDelaysMs = { 0, 10, 50, 100 };

    public static RTCPeerConnection Create(RTCConfiguration? configuration, ILogger? logger = null) =>
        WithPort(() => new RTCPeerConnection(configuration), logger);

    /// <summary>Runs <paramref name="create"/>, again if Windows had no port to give at that moment.</summary>
    public static T WithPort<T>(Func<T> create, ILogger? logger = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return create();
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.NoBufferSpaceAvailable && attempt < RetryDelaysMs.Length)
            {
                logger?.LogWarning("Windows gave no UDP port ({Error}); asking again ({Attempt}/{Attempts})",
                    ex.SocketErrorCode, attempt + 1, RetryDelaysMs.Length);
                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }
}
