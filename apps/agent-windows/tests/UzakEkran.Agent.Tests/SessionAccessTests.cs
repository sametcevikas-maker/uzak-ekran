using System.Text.Json;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class SessionAccessTests
{
    [Theory]
    [InlineData("user:a:1", """{"users":["a"]}""", false)]
    [InlineData("user:a:1", """{"users":["b","a"]}""", false)]
    [InlineData("user:a:1", """{"users":["b"]}""", true)]
    [InlineData("user:a:1", """{"users":[]}""", true)]
    // The connection is not the account.
    [InlineData("user:a:b", """{"users":["b"]}""", true)]
    [InlineData("user:ab:1", """{"users":["a"]}""", true)]
    // No session, or not of a panel.
    [InlineData("", """{"users":[]}""", false)]
    [InlineData("node-2", """{"users":[]}""", false)]
    // Not what this agent knows.
    [InlineData("user:a:1", """{"users":null}""", false)]
    [InlineData("user:a:1", """{}""", false)]
    [InlineData("user:a:1", "[]", false)]
    public void TellsWhoLostTheComputer(string peerId, string allowed, bool lost) =>
        Assert.Equal(lost, SessionAccess.IsLost(peerId, JsonDocument.Parse(allowed).RootElement));
}
