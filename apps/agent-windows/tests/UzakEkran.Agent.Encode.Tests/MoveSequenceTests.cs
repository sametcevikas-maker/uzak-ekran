using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class MoveSequenceTests
{
    [Fact]
    public void DropsAMoveThatArrivesAfterANewerOne()
    {
        var seq = new MoveSequence();
        Assert.True(seq.Accept(1));
        Assert.True(seq.Accept(3));
        Assert.False(seq.Accept(2)); // sent before 3, arrived after it
        Assert.False(seq.Accept(3)); // the same move twice
        Assert.True(seq.Accept(4));
    }

    [Fact]
    public void KeepsWorkingAcrossTheWrap()
    {
        var seq = new MoveSequence();
        Assert.True(seq.Accept(uint.MaxValue - 1));
        Assert.True(seq.Accept(uint.MaxValue));
        Assert.True(seq.Accept(0));
        Assert.True(seq.Accept(1));
        Assert.False(seq.Accept(uint.MaxValue));
    }

    [Fact]
    public void ANewSessionStartsAgain()
    {
        var seq = new MoveSequence();
        Assert.True(seq.Accept(500));
        seq.Reset();
        Assert.True(seq.Accept(1));
    }
}
