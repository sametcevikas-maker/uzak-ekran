using System.Reflection;
using SIPSorcery.Net;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SctpBurstTests
{
    /// <summary>Fails when a SIPSorcery update moves the limit: downloads would silently slow down.</summary>
    [Fact]
    public void Raise_ReachesTheLibrarysSender()
    {
        using var connection = PeerConnections.Create(null);

        Assert.True(SctpBurst.Raise(connection));

        var sender = Field(typeof(SctpAssociation), "_dataSender").GetValue(connection.sctp.RTCSctpAssociation)!;
        Assert.Equal(SctpBurst.Packets, Field(typeof(SctpDataSender), "_maxBurst").GetValue(sender));
    }

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
}
