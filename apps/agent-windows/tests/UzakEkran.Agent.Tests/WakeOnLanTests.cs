using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.WakeOnLan;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class MagicPacketTests
{
    private static readonly byte[] Mac = { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };

    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF")]
    [InlineData("aa:bb:cc:dd:ee:ff")]
    [InlineData("aa-bb-cc-dd-ee-ff")]
    [InlineData("AA-BB-CC-DD-EE-FF")]
    [InlineData("AABBCCDDEEFF")]
    [InlineData("aabbccddeeff")]
    [InlineData("aabb.ccdd.eeff")]
    [InlineData("AABB.CCDD.EEFF")]
    [InlineData("  AA:BB:CC:DD:EE:FF  ")]
    public void FromMacString_AcceptsCommonFormats(string macString)
    {
        AssertMagicPacket(MagicPacket.FromMacString(macString).Data, Mac);
    }

    [Theory]
    [InlineData("AA:BB:CC:DD:EE")]          // 5 groups
    [InlineData("AA:BB:CC:DD:EE:FF:00")]    // 7 groups
    [InlineData("GG:BB:CC:DD:EE:FF")]       // not hex
    [InlineData("AAA:BB:CC:DD:EE:F")]       // wrong group lengths
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("AABBCCDDEEF")]             // 11 digits
    [InlineData("AABBCCDDEEFF0")]           // 13 digits
    [InlineData("AABBCCDDEEGG")]            // 12 characters, not hex
    [InlineData("aa-bb-cc-dd-ee")]
    [InlineData("aabb.ccdd.ee")]
    [InlineData("aabb.ccdd.eeff.0011")]
    [InlineData("AA:BB:CC DD:EE:FF")]
    public void FromMacString_RejectsMalformedInput(string? macString)
    {
        Assert.Throws<ArgumentException>(() => MagicPacket.FromMacString(macString!));
    }

    internal static void AssertMagicPacket(byte[] data, byte[] mac)
    {
        Assert.Equal(102, data.Length);
        for (int i = 0; i < 6; i++)
            Assert.Equal(0xFF, data[i]);
        for (int repeat = 0; repeat < 16; repeat++)
            for (int i = 0; i < 6; i++)
                Assert.Equal(mac[i], data[6 + repeat * 6 + i]);
    }
}

/// <summary>
/// Every packet goes to a UDP socket on 127.0.0.1 that the test opens: nothing is broadcast on
/// the local network.
/// </summary>
public sealed class WakeOnLanServiceTests : IDisposable
{
    private static readonly byte[] Mac = { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };

    private readonly UdpClient _listener = new(new IPEndPoint(IPAddress.Loopback, 0));
    private int _looked;

    public WakeOnLanServiceTests() => _listener.Client.ReceiveTimeout = 5000;

    public void Dispose() => _listener.Dispose();

    private static LocalNetwork Network(string? gateway = "02:00:00:00:00:01", string address = "127.0.0.1") =>
        new("02:00:00:00:00:10", "192.168.1.0/24", gateway, true, null)
        {
            Address = IPAddress.Parse(address),
            Broadcast = IPAddress.Loopback,
        };

    /// <summary>TEST-NET-2: no computer has this address, so sending from it fails.</summary>
    private static readonly LocalNetwork Gone = Network(address: "198.51.100.1");

    private WakeOnLanService Service(params LocalNetwork[] networks) =>
        new(NullLogger.Instance, () => { _looked++; return networks; }, ((IPEndPoint)_listener.Client.LocalEndPoint!).Port);

    private byte[] Receive()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        return _listener.Receive(ref from);
    }

    [Fact]
    public async Task SendsAPacketForEachAddress()
    {
        using var service = Service(Network());
        await service.WakeAsync(new[] { "aa:bb:cc:dd:ee:ff", "00-11-22-33-44-55" });
        MagicPacketTests.AssertMagicPacket(Receive(), Mac);
        MagicPacketTests.AssertMagicPacket(Receive(), new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 });
    }

    [Fact]
    public async Task ANetworkThatJustWentAway_DoesNotStopTheOthers()
    {
        using var service = Service(Gone, Network());
        await service.WakeAsync(new[] { "aa:bb:cc:dd:ee:ff" });
        MagicPacketTests.AssertMagicPacket(Receive(), Mac);
    }

    [Fact]
    public async Task SaysWhenNothingCouldBeSent()
    {
        using var none = Service();
        await Assert.ThrowsAsync<InvalidOperationException>(() => none.WakeAsync(new[] { "aa:bb:cc:dd:ee:ff" }));
        using var gone = Service(Gone);
        await Assert.ThrowsAsync<SocketException>(() => gone.WakeAsync(new[] { "aa:bb:cc:dd:ee:ff" }));
        using var service = Service(Network());
        await Assert.ThrowsAsync<ArgumentException>(() => service.WakeAsync(new[] { "nonsense" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.WakeAsync(Array.Empty<string>()));
        Assert.Equal(0, _listener.Available);
    }

    [Fact]
    public void LooksAgainOnlyUntilTheRouterAnswered()
    {
        using var waiting = Service(Network(gateway: null));
        waiting.Networks();
        waiting.Networks();
        Assert.Equal(2, _looked);

        _looked = 0;
        using var service = Service(Network());
        Assert.Same(service.Networks(), service.Networks());
        Assert.Equal(1, _looked);
    }

    [Theory]
    [InlineData("192.168.1.20", 24, "192.168.1.0", "192.168.1.255")]
    [InlineData("10.1.2.3", 8, "10.0.0.0", "10.255.255.255")]
    [InlineData("172.16.5.130", 25, "172.16.5.128", "172.16.5.255")]
    [InlineData("203.0.113.6", 30, "203.0.113.4", "203.0.113.7")]
    public void Range_IsTheSubnet(string address, int prefixLength, string subnet, string broadcast)
    {
        Assert.Equal((IPAddress.Parse(subnet), IPAddress.Parse(broadcast)), LocalNetworks.Range(IPAddress.Parse(address), prefixLength));
    }

    /// <summary>The networks of the computer that runs the test, whatever they are.</summary>
    [Fact]
    public void Find_DescribesRealNetworks()
    {
        foreach (var network in LocalNetworks.Find())
        {
            Assert.Matches("^([0-9a-f]{2}:){5}[0-9a-f]{2}$", network.Mac);
            var prefix = int.Parse(network.Subnet.Split('/')[1]);
            var (subnet, broadcast) = LocalNetworks.Range(network.Address, prefix);
            Assert.Equal((network.Subnet, network.Broadcast), ($"{subnet}/{prefix}", broadcast));
            if (OperatingSystem.IsWindows()) Assert.Matches("^([0-9a-f]{2}:){5}[0-9a-f]{2}$", network.Gateway);
        }
    }
}
