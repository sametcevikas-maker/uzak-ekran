using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class LocalCandidateHoldTests
{
    // Regression: the candidates reached the panel before the answer and the browser refused
    // them; the agent's Tailscale address was among them.
    [Fact]
    public void CandidatesBeforeTheAnswer_AreHeldAndReleasedInOrder()
    {
        var hold = new LocalCandidateHold<string>();

        Assert.True(hold.TryHold("192.168.1.160"));
        Assert.True(hold.TryHold("100.79.207.62"));

        Assert.Equal(new[] { "192.168.1.160", "100.79.207.62" }, hold.Release());
    }

    [Fact]
    public void CandidatesAfterTheAnswer_AreSentAtOnce()
    {
        var hold = new LocalCandidateHold<string>();
        hold.Release();

        Assert.False(hold.TryHold("srflx"));
        Assert.Empty(hold.Release());
    }
}
