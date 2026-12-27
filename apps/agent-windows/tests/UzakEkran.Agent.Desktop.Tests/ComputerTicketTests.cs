using System.IO.Pipes;
using System.Text;
using Xunit;

namespace UzakEkran.Agent.Desktop.Tests;

public class ComputerTicketTests
{
    private static readonly ComputerTicket Ticket = new("ofis-pc", 1_800_000_000, "aW16YQ==");

    [Fact]
    public void WhatTheAgentSaysIsUnderstood() => Assert.Equal(Ticket, ComputerTicket.Parse(Ticket.ToJson()));

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"type":"answer","call":"m1","video":true}""")]
    [InlineData("""{"type":"computer","id":"","at":1,"signature":"x"}""")]
    [InlineData("""{"type":"computer","id":"a","at":"1","signature":"x"}""")]
    [InlineData("""{"type":"computer","id":"a","at":1}""")]
    public void AnythingElseNeverReachesThePage(string line) => Assert.Null(ComputerTicket.Parse(line));

    [Fact]
    public async Task TheWindowAsksTheAgentOverThePipe()
    {
        // A computer that runs the program has a pipe of this name already.
        await using var agent = new NamedPipeServerStream(ComputerTicket.PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var asked = ComputerTicket.AskAsync();
        await agent.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await agent.WriteAsync(Encoding.UTF8.GetBytes(Ticket.ToJson() + "\n"));
        Assert.Equal(Ticket, await asked.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
