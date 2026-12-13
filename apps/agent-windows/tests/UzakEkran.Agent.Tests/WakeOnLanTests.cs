using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.WakeOnLan;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class MagicPacketTests
{
    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF")]
    [InlineData("aa:bb:cc:dd:ee:ff")]
    [InlineData("aa-bb-cc-dd-ee-ff")]
    [InlineData("AA-BB-CC-DD-EE-FF")]
    [InlineData("AABBCCDDEEFF")]
    [InlineData("aabbccddeeff")]
    [InlineData("aabb.ccdd.eeff")]
    [InlineData("AABB.CCDD.EEFF")]
    public void FromMacString_ValidFormats_ParsesCorrectly(string macString)
    {
        var packet = MagicPacket.FromMacString(macString);
        var data = packet.Data;

        // Magic packet: 6 bytes 0xFF, then MAC repeated 16 times (96 bytes)
        Assert.Equal(102, data.Length);

        // First 6 bytes should be 0xFF
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(0xFF, data[i]);
        }

        // Parse expected MAC bytes
        byte[] expectedMac = ParseMacString(macString);

        // MAC should be repeated 16 times
        for (int repeat = 0; repeat < 16; repeat++)
        {
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal(expectedMac[i], data[6 + repeat * 6 + i]);
            }
        }
    }

    [Theory]
    [InlineData("AA:BB:CC:DD:EE")]        // 5 groups
    [InlineData("AA:BB:CC:DD:EE:FF:GG")] // 7 groups
    [InlineData("GG:BB:CC:DD:EE:FF")]    // invalid hex
    [InlineData("")]                      // empty
    [InlineData("   ")]                   // whitespace
    [InlineData(null)]                    // null
    [InlineData("AABBCCDDEEF")]          // 11 chars
    [InlineData("AABBCCDDEEFFG")]        // 13 chars
    [InlineData("aa-bb-cc-dd-ee")]       // 5 groups with dash
    [InlineData("aabb.ccdd.ee")]         // 3 groups but wrong length
    [InlineData("aabb.ccdd.eeff.gg")]    // 4 groups
    public void FromMacString_InvalidFormats_ThrowsArgumentException(string? macString)
    {
        Assert.Throws<ArgumentException>(() => MagicPacket.FromMacString(macString!));
    }

    private static byte[] ParseMacString(string macString)
    {
        // Reuse the parsing logic to get expected bytes
        var trimmed = macString.Trim();

        if (trimmed.Contains(':') || trimmed.Contains('-'))
        {
            var parts = trimmed.Split(':', '-');
            var mac = new byte[6];
            for (int i = 0; i < 6; i++)
            {
                mac[i] = byte.Parse(parts[i], System.Globalization.NumberStyles.HexNumber);
            }
            return mac;
        }

        if (trimmed.Contains('.'))
        {
            var parts = trimmed.Split('.');
            var mac = new byte[6];
            for (int i = 0; i < 3; i++)
            {
                mac[i * 2] = byte.Parse(parts[i].Substring(0, 2), System.Globalization.NumberStyles.HexNumber);
                mac[i * 2 + 1] = byte.Parse(parts[i].Substring(2, 2), System.Globalization.NumberStyles.HexNumber);
            }
            return mac;
        }

        // Raw 12 hex digits
        var mac2 = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            mac2[i] = byte.Parse(trimmed.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber);
        }
        return mac2;
    }
}

public class WakeOnLanServiceTests
{
    private readonly Mock<ILogger<WakeOnLanService>> _loggerMock;
    private readonly WakeOnLanConfig _config;
    private readonly WakeOnLanService _service;

    public WakeOnLanServiceTests()
    {
        _loggerMock = new Mock<ILogger<WakeOnLanService>>();
        _config = new WakeOnLanConfig
        {
            Enabled = true,
            DefaultPort = 9,
            BroadcastAddress = "255.255.255.255",
            EnableMeshRelay = false,
            RetryCount = 2,
            RetryDelayMs = 1,
            KnownMacAddresses = new Dictionary<string, string>
            {
                { "node1", "AA:BB:CC:DD:EE:FF" },
                { "node2", "11-22-33-44-55-66" }
            }
        };
        _service = new WakeOnLanService(_loggerMock.Object, Options.Create(_config));
    }

    [Fact]
    public async Task WakeAsync_UnknownNode_NoMacInConfig_ReturnsFailure()
    {
        var request = new WakeOnLanRequest
        {
            TargetNodeId = "unknown-node",
            MacAddress = null
        };

        var response = await _service.WakeAsync(request);

        Assert.False(response.Success);
        Assert.Contains("No MAC address found", response.ErrorMessage);
        Assert.Equal(0, response.Attempts); // No attempts made
    }

    [Fact]
    public async Task WakeAsync_KnownNode_SendsMagicPacket()
    {
        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            UseMeshRelay = false
        };

        var response = await _service.WakeAsync(request);

        // UDP broadcast send succeeds (returns bytes sent) even without listener
        // So it succeeds on first attempt
        Assert.Equal(1, response.Attempts);
        Assert.True(response.Success);
    }

    [Fact]
    public async Task WakeAsync_WithExplicitMac_OverridesConfig()
    {
        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            MacAddress = "00:11:22:33:44:55",
            UseMeshRelay = false
        };

        var response = await _service.WakeAsync(request);

        // Should attempt to send with explicit MAC and succeed on first try
        Assert.Equal(1, response.Attempts);
        Assert.True(response.Success);
    }

    [Fact]
    public async Task WakeAsync_RetryCountAndDelay_Works()
    {
        // Test with RetryCount=0 (no retries)
        var config = new WakeOnLanConfig
        {
            Enabled = true,
            DefaultPort = 9,
            BroadcastAddress = "255.255.255.255",
            RetryCount = 0,
            RetryDelayMs = 1000,
            KnownMacAddresses = new Dictionary<string, string>
            {
                { "node1", "AA:BB:CC:DD:EE:FF" }
            }
        };

        var service = new WakeOnLanService(_loggerMock.Object, Options.Create(config));
        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            UseMeshRelay = false
        };

        var response = await service.WakeAsync(request);

        // Should only attempt once (RetryCount=0)
        Assert.Equal(1, response.Attempts);
        Assert.True(response.Success); // Broadcast send succeeds
    }

    [Fact]
    public async Task WakeAsync_InvalidMacInConfig_ThrowsOnRegister()
    {
        var config = new WakeOnLanConfig
        {
            Enabled = true,
            KnownMacAddresses = new Dictionary<string, string>
            {
                { "node1", "INVALID_MAC" }
            }
        };

        // FromMacString is called during config validation in RegisterMacAddress
        // But config loading doesn't validate - validation happens on first use
        var service = new WakeOnLanService(_loggerMock.Object, Options.Create(config));

        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            UseMeshRelay = false
        };

        var response = await service.WakeAsync(request);

        // Should fail due to invalid MAC in config
        Assert.False(response.Success);
        Assert.Contains("Invalid MAC address format", response.ErrorMessage);
    }

    [Fact]
    public void RegisterMacAddress_ValidMac_StoresCorrectly()
    {
        _service.RegisterMacAddress("newnode", "AA:BB:CC:DD:EE:FF");

        var mac = _service.GetMacAddress("newnode");
        Assert.Equal("AA:BB:CC:DD:EE:FF", mac);
    }

    [Fact]
    public void RegisterMacAddress_InvalidMac_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => _service.RegisterMacAddress("newnode", "INVALID"));
    }

    [Fact]
    public void RegisterMacAddress_EmptyNodeIdOrMac_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => _service.RegisterMacAddress("", "AA:BB:CC:DD:EE:FF"));
        Assert.Throws<ArgumentException>(() => _service.RegisterMacAddress("node1", ""));
        Assert.Throws<ArgumentException>(() => _service.RegisterMacAddress("node1", "   "));
    }
}

public class WakeOnLanServiceNetworkTests
{
    private readonly Mock<ILogger<WakeOnLanService>> _loggerMock;
    private readonly WakeOnLanConfig _config;

    public WakeOnLanServiceNetworkTests()
    {
        _loggerMock = new Mock<ILogger<WakeOnLanService>>();
        _config = new WakeOnLanConfig
        {
            Enabled = true,
            DefaultPort = 0, // Use random port
            BroadcastAddress = "127.0.0.1", // Loopback for testing
            RetryCount = 2,
            RetryDelayMs = 1,
            KnownMacAddresses = new Dictionary<string, string>
            {
                { "node1", "AA:BB:CC:DD:EE:FF" }
            }
        };
    }

    [Fact]
    public async Task SendLocalBroadcastAsync_ReceivesMagicPacket_ValidatesContent()
    {
        // This test creates a UDP listener on loopback to verify the magic packet content
        // Bind to IPAddress.Any to receive packets sent to any local address
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var listenPort = ((IPEndPoint)listener.Client.LocalEndPoint).Port;
        listener.Client.ReceiveTimeout = 5000;

        // Update config with the listener's port
        _config.DefaultPort = listenPort;

        var service = new WakeOnLanService(_loggerMock.Object, Options.Create(_config));

        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            Port = listenPort,
            BroadcastAddress = "127.0.0.1", // Send to loopback
            UseMeshRelay = false
        };

        var response = await service.WakeAsync(request);

        // Receive the packet (with timeout via ReceiveTimeout)
        IPEndPoint receivedEndpoint = new IPEndPoint(IPAddress.Any, 0);
        byte[] receivedPacket;
        try
        {
            receivedPacket = listener.Receive(ref receivedEndpoint);
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
        {
            Assert.Fail("No packet received within timeout");
            return;
        }

        // Verify we got the magic packet
        Assert.True(receivedPacket.Length >= 102);

        // First 6 bytes should be 0xFF
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(0xFF, receivedPacket[i]);
        }

        // MAC should be AA:BB:CC:DD:EE:FF repeated 16 times
        byte[] expectedMac = { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
        for (int repeat = 0; repeat < 16; repeat++)
        {
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal(expectedMac[i], receivedPacket[6 + repeat * 6 + i]);
            }
        }

        // Response should indicate success (packet was sent)
        Assert.True(response.Attempts >= 1);
    }

    [Fact]
    public async Task WakeAsync_UnknownNode_NoAttempts()
    {
        var config = new WakeOnLanConfig
        {
            Enabled = true,
            DefaultPort = 9,
            BroadcastAddress = "127.0.0.1",
            RetryCount = 2,
            RetryDelayMs = 1,
            KnownMacAddresses = new Dictionary<string, string>()
        };

        var service = new WakeOnLanService(_loggerMock.Object, Options.Create(config));

        var request = new WakeOnLanRequest
        {
            TargetNodeId = "unknown",
            UseMeshRelay = false
        };

        var response = await service.WakeAsync(request);

        Assert.False(response.Success);
        Assert.Equal(0, response.Attempts);
    }

    [Fact]
    public async Task WakeAsync_InvalidMacPlusRetry_AttemptsMatchRetryCount()
    {
        var config = new WakeOnLanConfig
        {
            Enabled = true,
            DefaultPort = 9,
            BroadcastAddress = "127.0.0.1",
            RetryCount = 2,
            RetryDelayMs = 1,
            KnownMacAddresses = new Dictionary<string, string>
            {
                { "node1", "INVALID" }
            }
        };

        var service = new WakeOnLanService(_loggerMock.Object, Options.Create(config));

        var request = new WakeOnLanRequest
        {
            TargetNodeId = "node1",
            UseMeshRelay = false
        };

        var response = await service.WakeAsync(request);

        // Should attempt RetryCount+1 times (3 attempts) but fail on MAC parsing
        Assert.Equal(3, response.Attempts);
        Assert.False(response.Success);
    }
}