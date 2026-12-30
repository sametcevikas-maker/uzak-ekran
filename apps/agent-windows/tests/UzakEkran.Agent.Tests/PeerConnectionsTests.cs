using System.Net.Sockets;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class PeerConnectionsTests
{
    private const int NoBuffers = (int)SocketError.NoBufferSpaceAvailable;

    // Regression (28 Dec 2026): Windows refused a port once and the panel's offer went unanswered.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void NoPortForAMoment_IsAskedAgain(int refusals)
    {
        var asked = 0;

        var result = PeerConnections.WithPort(() => ++asked <= refusals ? throw new SocketException(NoBuffers) : "connection");

        Assert.Equal("connection", result);
        Assert.Equal(refusals + 1, asked);
    }

    [Fact]
    public void NoPortAtAll_IsReported()
    {
        var asked = 0;

        var error = Assert.Throws<SocketException>(() => PeerConnections.WithPort<string>(() =>
        {
            asked++;
            throw new SocketException(NoBuffers);
        }));

        Assert.Equal(SocketError.NoBufferSpaceAvailable, error.SocketErrorCode);
        Assert.Equal(5, asked);
    }

    [Fact]
    public void AnotherError_IsNotTriedAgain()
    {
        var asked = 0;

        Assert.Throws<SocketException>(() => PeerConnections.WithPort<string>(() =>
        {
            asked++;
            throw new SocketException((int)SocketError.NetworkDown);
        }));

        Assert.Equal(1, asked);
    }
}
