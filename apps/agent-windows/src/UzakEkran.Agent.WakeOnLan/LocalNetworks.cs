using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.WakeOnLan;

/// <summary>Finds the local networks this computer is on.</summary>
public static class LocalNetworks
{
    /// <summary>The registry keys of the network adapters' drivers.</summary>
    private const string AdapterClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    /// <summary>
    /// Adapters that are connected and have a router. That leaves out what only exists inside this
    /// computer or in a VPN such as Tailscale: virtual machines' switches, WSL, Docker.
    /// </summary>
    public static IReadOnlyList<LocalNetwork> Find()
    {
        var networks = new List<LocalNetwork>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var mac = adapter.GetPhysicalAddress().GetAddressBytes();
            if (mac.Length != 6) continue;

            var properties = adapter.GetIPProperties();
            var router = properties.GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (router == null) continue;

            foreach (var unicast in properties.UnicastAddresses)
            {
                // The one in the router's subnet; /31 and /32 have no broadcast address.
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.PrefixLength is < 1 or > 30) continue;
                var (subnet, broadcast) = Range(unicast.Address, unicast.PrefixLength);
                if (!Range(router, unicast.PrefixLength).Subnet.Equals(subnet)) continue;

                networks.Add(new LocalNetwork(
                    Format(mac),
                    $"{subnet}/{unicast.PrefixLength}",
                    HardwareAddress(router),
                    adapter.NetworkInterfaceType != NetworkInterfaceType.Wireless80211,
                    WakesComputer(adapter.Id))
                {
                    Address = unicast.Address,
                    Broadcast = broadcast,
                });
                break;
            }
        }
        return networks;
    }

    /// <summary>The first and last address of the subnet an address is in.</summary>
    public static (IPAddress Subnet, IPAddress Broadcast) Range(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        var value = (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);
        var hosts = uint.MaxValue >> prefixLength;
        return (ToAddress(value & ~hosts), ToAddress(value | hosts));
    }

    private static IPAddress ToAddress(uint value) =>
        new(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });

    private static string Format(byte[] mac) => Convert.ToHexString(mac).ToLowerInvariant().Chunk(2)
        .Select(pair => new string(pair)).Aggregate((a, b) => $"{a}:{b}");

    /// <summary>Asks a computer on the local network for its hardware address (ARP).</summary>
    private static string? HardwareAddress(IPAddress address)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var mac = new byte[6];
        var length = mac.Length;
        var result = SendARP(BitConverter.ToUInt32(address.GetAddressBytes()), 0, mac, ref length);
        return result == 0 && length == mac.Length ? Format(mac) : null;
    }

    /// <summary>"Wake on Magic Packet" in the adapter's advanced settings.</summary>
    private static bool? WakesComputer(string adapterId)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var adapters = Registry.LocalMachine.OpenSubKey(AdapterClass);
            foreach (var name in adapters?.GetSubKeyNames() ?? [])
            {
                if (!int.TryParse(name, out _)) continue; // "Properties", closed to administrators too
                using var driver = adapters!.OpenSubKey(name);
                if (!adapterId.Equals(driver?.GetValue("NetCfgInstanceId") as string, StringComparison.OrdinalIgnoreCase)) continue;
                return driver!.GetValue("*WakeOnMagicPacket")?.ToString() switch { "1" => true, "0" => false, _ => null };
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Then the panel does not say it either.
        }
        return null;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destination, uint source, [Out] byte[] mac, ref int length);
}
