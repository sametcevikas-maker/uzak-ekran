using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using SIPSorcery.Net;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Counts the ICE checks of one peer connection per address. When a session never connects,
/// <see cref="Summary"/> tells whether the panel's packets reached this PC at all and whether
/// anything answered ours; the connection states alone look the same in every case.
/// </summary>
public sealed class IceCheckLog
{
    private readonly ConcurrentDictionary<(Kind Kind, string Address), int> _counts = new();

    private enum Kind { Asked, Refused, Sent, Answered }

    public void Received(STUNMessageTypesEnum type, IPEndPoint? remote)
    {
        if (type == STUNMessageTypesEnum.BindingRequest)
        {
            Count(Kind.Asked, remote);
        }
        else if (type == STUNMessageTypesEnum.BindingSuccessResponse)
        {
            Count(Kind.Answered, remote);
        }
    }

    public void Sent(STUNMessageTypesEnum type, IPEndPoint? remote)
    {
        if (type == STUNMessageTypesEnum.BindingRequest)
        {
            Count(Kind.Sent, remote);
        }
        else if (type == STUNMessageTypesEnum.BindingErrorResponse)
        {
            Count(Kind.Refused, remote);
        }
    }

    /// <summary>
    /// "checks from the panel: none; checks sent: 198.51.100.7:26092 x25; answers: none". The
    /// addresses of the STUN servers are among the last two.
    /// </summary>
    public string Summary()
    {
        var refused = List(Kind.Refused);
        return $"checks from the panel: {List(Kind.Asked) ?? "none"}" +
               (refused == null ? "" : $" (refused: {refused})") +
               $"; checks sent: {List(Kind.Sent) ?? "none"}; answers: {List(Kind.Answered) ?? "none"}";
    }

    private void Count(Kind kind, IPEndPoint? remote)
    {
        if (remote == null) return;
        // The dual-mode socket reports IPv4 as ::ffff:a.b.c.d.
        var address = remote.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(remote.Address.MapToIPv4(), remote.Port) : remote;
        _counts.AddOrUpdate((kind, address.ToString()), 1, (_, n) => n + 1);
    }

    private string? List(Kind kind)
    {
        var items = _counts.Where(c => c.Key.Kind == kind)
            .OrderBy(c => c.Key.Address, StringComparer.Ordinal)
            .Select(c => $"{c.Key.Address} x{c.Value}")
            .ToList();
        return items.Count == 0 ? null : string.Join(", ", items);
    }
}
