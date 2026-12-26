using System.Collections.Generic;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Waking computers over the local network (Wake-on-LAN). A sleeping computer is woken by another
/// one next to it, so each tells the control plane where it is.
/// </summary>
public interface IWakeOnLanService
{
    /// <summary>
    /// The local networks this computer is on now. May take a few seconds after a change: it asks
    /// the router for its address.
    /// </summary>
    IReadOnlyList<LocalNetwork> Networks();

    /// <summary>
    /// Sends the waking packet for these hardware addresses on every local network this computer
    /// is on. Throws when it could not be sent on any.
    /// </summary>
    Task WakeAsync(IReadOnlyCollection<string> macAddresses);
}
