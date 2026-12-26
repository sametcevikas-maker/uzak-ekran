using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.WakeOnLan;

/// <summary>Knows the computer's local networks and sends magic packets on them.</summary>
public sealed class WakeOnLanService : IWakeOnLanService, IDisposable
{
    /// <summary>The usual port. The sleeping computer's network adapter does not look at it.</summary>
    private const int DefaultPort = 9;

    /// <summary>Nothing tells whether a packet arrived, so a few go out.</summary>
    private const int Rounds = 3;

    private static readonly TimeSpan BetweenRounds = TimeSpan.FromMilliseconds(100);

    private readonly ILogger _logger;
    private readonly Func<IReadOnlyList<LocalNetwork>> _find;
    private readonly int _port;
    private IReadOnlyList<LocalNetwork>? _networks;

    public WakeOnLanService(ILogger<WakeOnLanService> logger)
        : this(logger, LocalNetworks.Find, DefaultPort)
    {
    }

    public WakeOnLanService(ILogger logger, Func<IReadOnlyList<LocalNetwork>> find, int port)
    {
        _logger = logger;
        _find = find;
        _port = port;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    public void Dispose() => NetworkChange.NetworkAddressChanged -= OnAddressChanged;

    private void OnAddressChanged(object? sender, EventArgs e) => Volatile.Write(ref _networks, null);

    public IReadOnlyList<LocalNetwork> Networks()
    {
        if (Volatile.Read(ref _networks) is { } known) return known;

        var networks = _find();
        // Right after a change the router may not answer yet; ask again next time.
        if (networks.Count > 0 && networks.All(n => n.Gateway != null)) Volatile.Write(ref _networks, networks);
        return networks;
    }

    public async Task WakeAsync(IReadOnlyCollection<string> macAddresses)
    {
        var packets = macAddresses.Select(mac => MagicPacket.FromMacString(mac).Data).ToList();
        if (packets.Count == 0) throw new ArgumentException("No hardware address to wake", nameof(macAddresses));

        var networks = Networks();
        if (networks.Count == 0) throw new InvalidOperationException("This computer is on no local network");

        Exception? problem = null;
        var sent = 0;
        for (var round = 0; round < Rounds; round++)
        {
            if (round > 0) await Task.Delay(BetweenRounds);
            foreach (var network in networks)
            {
                try
                {
                    // Sent from the computer's address on that network, to its broadcast address:
                    // Windows sends 255.255.255.255 on one network only, which may be a VPN.
                    using var udp = new UdpClient(new IPEndPoint(network.Address, 0)) { EnableBroadcast = true };
                    foreach (var packet in packets)
                    {
                        await udp.SendAsync(packet, new IPEndPoint(network.Broadcast, _port));
                        sent++;
                    }
                }
                catch (SocketException ex)
                {
                    _logger.LogWarning("Could not send a waking packet on {Subnet}: {Problem}", network.Subnet, ex.Message);
                    problem = ex;
                }
            }
        }
        if (sent == 0) throw problem!;
        _logger.LogInformation("Sent {Count} waking packets for {Macs} on {Subnets}", sent, macAddresses, networks.Select(n => n.Subnet));
    }
}
