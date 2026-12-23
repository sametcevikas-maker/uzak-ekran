using System.Net;
using SIPSorcery.Net;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class IceCheckLogTests
{
    private static readonly IPEndPoint Router = new(IPAddress.Parse("198.51.100.7"), 26092);

    [Fact]
    public void NothingFromThePanel_SaysSo()
    {
        var log = new IceCheckLog();
        log.Sent(STUNMessageTypesEnum.BindingRequest, Router);
        log.Sent(STUNMessageTypesEnum.BindingRequest, Router);

        Assert.Equal("checks from the panel: none; checks sent: 198.51.100.7:26092 x2; answers: none", log.Summary());
    }

    [Fact]
    public void ChecksFromThePanel_AreListedPerAddress_WithTheRefusedOnes()
    {
        var log = new IceCheckLog();
        var mapped = new IPEndPoint(IPAddress.Parse("192.0.2.5").MapToIPv6(), 57375);
        log.Received(STUNMessageTypesEnum.BindingRequest, mapped);
        log.Received(STUNMessageTypesEnum.BindingRequest, new IPEndPoint(IPAddress.Parse("2001:db8::5"), 54022));
        log.Sent(STUNMessageTypesEnum.BindingErrorResponse, new IPEndPoint(IPAddress.Parse("192.0.2.5"), 57375));
        log.Sent(STUNMessageTypesEnum.BindingRequest, Router);
        log.Received(STUNMessageTypesEnum.BindingSuccessResponse, Router);

        Assert.Equal(
            "checks from the panel: 192.0.2.5:57375 x1, [2001:db8::5]:54022 x1 (refused: 192.0.2.5:57375 x1); " +
            "checks sent: 198.51.100.7:26092 x1; answers: 198.51.100.7:26092 x1",
            log.Summary());
    }
}
