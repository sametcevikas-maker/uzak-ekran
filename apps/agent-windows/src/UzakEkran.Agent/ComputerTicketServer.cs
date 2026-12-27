using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Desktop;
using UzakEkran.Agent.Network;

namespace UzakEkran.Agent;

/// <summary>
/// Tells the program's window which computer it is on, so that the panel can show beside the
/// computer's name who is signed in there. The window itself cannot read the computer's key.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class ComputerTicketServer(ILogger<ComputerTicketServer> logger, ControlPlaneAuthClient auth) : LocalPipeServer(ComputerTicket.PipeName, logger)
{
    protected override async Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (auth.SignForWindow(at) is not { } signature) return; // no key: nothing to say
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(new ComputerTicket(auth.NodeId, at, signature).ToJson() + "\n"), ct);
    }
}
