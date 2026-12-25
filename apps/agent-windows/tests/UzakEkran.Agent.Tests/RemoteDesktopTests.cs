using System.Net;
using System.Text.Json;
using UzakEkran.Agent.Network;
using Xunit;
using static UzakEkran.Agent.Network.RemoteDesktopInfo;

namespace UzakEkran.Agent.Tests;

public class RemoteDesktopTests
{
    [Theory]
    [InlineData("Professional", 0, On)]
    [InlineData("Professional", 1, Off)]
    [InlineData("Professional", null, Off)]
    [InlineData(null, 0, On)]
    [InlineData("Core", 0, Unsupported)]
    [InlineData("CoreSingleLanguage", 1, Unsupported)]
    public void State_FollowsEditionAndSetting(string? edition, int? deny, string expected) =>
        Assert.Equal(expected, StateOf(edition, deny));

    [Fact]
    public void Addresses_TailscaleFirst_WithoutVirtualNetworksOfThisComputer()
    {
        static LocalAddress At(string address, bool routed) => new(IPAddress.Parse(address), routed);

        Assert.Equal(
            new[] { "100.64.0.10", "192.168.1.20" },
            PickAddresses(new[]
            {
                At("127.0.0.1", true),
                At("172.28.0.1", false), // Hyper-V, WSL
                At("192.168.1.20", true),
                At("fe80::1", true),
                At("100.64.0.10", false),
                At("192.168.1.20", true),
            }));
        // 100.x outside 100.64.0.0/10 is an ordinary address.
        Assert.Empty(PickAddresses(new[] { At("100.128.0.1", false) }));
    }

    [Fact]
    public void Messages_AreWhatTheControlPlaneReads()
    {
        Assert.Equal(
            """{"state":"on","port":3389,"addresses":["100.64.0.10"],"type":"desktop-info"}""",
            JsonSerializer.Serialize(new RemoteDesktopInfo(On, DefaultPort, new[] { "100.64.0.10" })));
        Assert.Equal(
            """{"ok":true,"error":null,"type":"desktop-release-result"}""",
            JsonSerializer.Serialize(new DesktopReleaseResult(true)));
    }

    [Theory]
    [InlineData(0, 2, true)] // open in Remote Desktop
    [InlineData(0, 0, false)] // on the computer's own screen
    [InlineData(4, 2, false)] // disconnected: the computer is locked and stays so
    [InlineData(null, 2, false)]
    [InlineData(0, null, false)]
    public void OnlyASessionOpenInRemoteDesktopIsGivenBack(int? state, int? protocol, bool allowed) =>
        Assert.Equal(allowed, ConsoleReturn.Refusal(state, protocol) is null);

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 2, false)] // Remote Desktop still shows it
    [InlineData(4, 0, false)] // disconnected
    [InlineData(null, 0, false)]
    [InlineData(0, null, false)]
    public void OnlyAnActiveSessionOnTheComputersScreenIsBack(int? state, int? protocol, bool back) =>
        Assert.Equal(back, ConsoleReturn.OnConsole(state, protocol));

    [Fact]
    public async Task TheScreenIsBack_EvenWhenTsconGoesOnRunning()
    {
        var looks = 0;
        var tscon = new TaskCompletionSource();

        Assert.True(await ConsoleReturn.ReturnedAsync(tscon.Task, () => ++looks > 2, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task TheScreenIsNotBack_WhenTsconFailsOrNeverMovesIt()
    {
        Assert.False(await ConsoleReturn.ReturnedAsync(Task.CompletedTask, () => false, TimeSpan.FromSeconds(30)));
        Assert.False(await ConsoleReturn.ReturnedAsync(new TaskCompletionSource().Task, () => false, TimeSpan.FromMilliseconds(150)));
    }
}
