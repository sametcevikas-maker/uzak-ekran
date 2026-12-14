using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
/// Every packet goes to a UDP socket on 127.0.0.1 that the test opens: nothing
/// is broadcast on the local network.
/// </summary>
public sealed class WakeOnLanServiceTests : IDisposable
{
    private readonly UdpClient _listener = new(new IPEndPoint(IPAddress.Loopback, 0));
    private int ListenPort => ((IPEndPoint)_listener.Client.LocalEndPoint!).Port;

    public WakeOnLanServiceTests()
    {
        _listener.Client.ReceiveTimeout = 5000;
    }

    public void Dispose() => _listener.Dispose();

    private WakeOnLanConfig Config(Dictionary<string, string>? macs = null, string broadcast = "127.0.0.1", int retries = 2) => new()
    {
        Enabled = true,
        DefaultPort = ListenPort,
        BroadcastAddress = broadcast,
        EnableMeshRelay = false,
        RetryCount = retries,
        RetryDelayMs = 1,
        KnownMacAddresses = macs ?? new Dictionary<string, string>(),
    };

    private static WakeOnLanService Service(WakeOnLanConfig config) =>
        new(NullLogger<WakeOnLanService>.Instance, Options.Create(config));

    private byte[] Receive()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        return _listener.Receive(ref from);
    }

    [Fact]
    public async Task KnownNode_SendsMagicPacketFromConfig()
    {
        var service = Service(Config(new() { ["node1"] = "AA:BB:CC:DD:EE:FF" }));
        WakeOnLanResponse? seen = null;
        service.WakeSent += (_, r) => seen = r;

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "node1" });

        Assert.True(response.Success);
        Assert.Equal(1, response.Attempts);
        Assert.Same(response, seen);
        MagicPacketTests.AssertMagicPacket(Receive(), new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF });
        Assert.True(service.GetStatus("node1")!.LastWakeSuccess);
    }

    [Fact]
    public async Task ExplicitMac_OverridesConfig()
    {
        var service = Service(Config(new() { ["node1"] = "AA:BB:CC:DD:EE:FF" }));

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "node1", MacAddress = "00-11-22-33-44-55" });

        Assert.True(response.Success);
        MagicPacketTests.AssertMagicPacket(Receive(), new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 });
    }

    [Fact]
    public async Task RequestPortAndAddress_OverrideConfig()
    {
        var config = Config(new() { ["node1"] = "AABBCCDDEEFF" }, broadcast: "203.0.113.255");
        config.DefaultPort = 9;
        var service = Service(config);

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "node1", BroadcastAddress = "127.0.0.1", Port = ListenPort });

        Assert.True(response.Success);
        Assert.Equal(102, Receive().Length);
    }

    [Fact]
    public async Task UnknownNode_FailsWithoutSending()
    {
        var service = Service(Config());

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "unknown" });

        Assert.False(response.Success);
        Assert.Equal(0, response.Attempts);
        Assert.Contains("No MAC address found", response.ErrorMessage);
        Assert.Equal(0, _listener.Available);
    }

    [Fact]
    public async Task MalformedMac_FailsAtOnceWithoutRetries()
    {
        var service = Service(Config(new() { ["node1"] = "INVALID" }));

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "node1" });

        Assert.False(response.Success);
        Assert.Equal(0, response.Attempts);
        Assert.Contains("Invalid MAC address format", response.ErrorMessage);
    }

    [Fact]
    public async Task UnusableAddress_RetriesRetryCountTimes()
    {
        var service = Service(Config(new() { ["node1"] = "AA:BB:CC:DD:EE:FF" }, broadcast: "not-an-address", retries: 2));

        var response = await service.WakeAsync(new WakeOnLanRequest { TargetNodeId = "node1" });

        Assert.False(response.Success);
        Assert.Equal(3, response.Attempts);
        Assert.False(service.GetStatus("node1")!.LastWakeSuccess);
    }

    [Fact]
    public void RegisterMacAddress_ValidatesInput()
    {
        var service = Service(Config());

        service.RegisterMacAddress("newnode", "aabb.ccdd.eeff");
        Assert.Equal("aabb.ccdd.eeff", service.GetMacAddress("newnode"));

        Assert.Throws<ArgumentException>(() => service.RegisterMacAddress("other", "INVALID"));
        Assert.Throws<ArgumentException>(() => service.RegisterMacAddress("", "AA:BB:CC:DD:EE:FF"));
        Assert.Throws<ArgumentException>(() => service.RegisterMacAddress("node1", "   "));
        Assert.Null(service.GetMacAddress("other"));
    }
}
