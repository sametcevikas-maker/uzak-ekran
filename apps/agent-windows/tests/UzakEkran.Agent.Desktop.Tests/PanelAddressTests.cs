using System.Net;
using Xunit;

namespace UzakEkran.Agent.Desktop.Tests;

public class PanelAddressTests
{
    [Theory]
    [InlineData("panel.ornek.ts.net", "https://panel.ornek.ts.net/ http://panel.ornek.ts.net/")]
    [InlineData("  100.64.0.7:3000 ", "https://100.64.0.7:3000/ http://100.64.0.7:3000/")]
    [InlineData("https://panel.ornek/?toplanti=abc", "https://panel.ornek/")]
    [InlineData("http://kisi:parola@panel.ornek:3000/x", "http://panel.ornek:3000/")]
    [InlineData("", "")]
    [InlineData("iki kelime", "")]
    [InlineData("file:///c:/windows", "")]
    [InlineData("javascript://panel.ornek/%0aalert(1)", "")]
    public void WhatSomebodyTypesBecomesAddresses(string typed, string expected) =>
        Assert.Equal(expected, string.Join(' ', PanelAddress.Candidates(typed)));

    [Theory]
    [InlineData("https://panel.ornek/a?b#c", true)]
    [InlineData("https://PANEL.ornek:443", true)]
    [InlineData("http://panel.ornek", false)]
    [InlineData("https://panel.ornek:8443", false)]
    [InlineData("https://panel.ornek.baska.com", false)]
    [InlineData("https://panel.ornek@baska.com", false)]
    [InlineData("about:blank", false)]
    [InlineData(null, false)]
    public void OnlyThePanelItselfIsThePanel(string? address, bool expected) =>
        Assert.Equal(expected, PanelAddress.IsAt(new Uri("https://panel.ornek/"), address));
}

public class PanelFinderTests
{
    private const string Manifest = """{"name":"UzakEkran Panel","short_name":"UzakEkran"}""";

    private sealed class Web(params (string Address, string Body)[] pages) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var address = request.RequestUri!.AbsoluteUri;
            Asked.Add(address);
            var page = pages.FirstOrDefault(p => p.Address == address);
            if (page.Address is null) throw new HttpRequestException("no such host");
            return Task.FromResult(new HttpResponseMessage(page.Body.Length == 0 ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = new StringContent(page.Body), RequestMessage = request });
        }
    }

    private static Task<Uri?> Find(string typed, HttpMessageHandler web) => new PanelFinder(web).FindAsync(PanelAddress.Candidates(typed));

    [Fact]
    public async Task TheEncryptedAddressComesFirst()
    {
        var web = new Web(("https://p.ornek/manifest.webmanifest", Manifest), ("http://p.ornek/manifest.webmanifest", Manifest));
        Assert.Equal("https://p.ornek/", (await Find("p.ornek", web))?.AbsoluteUri);
        Assert.Single(web.Asked);
    }

    [Fact]
    public async Task APanelWithoutEncryptionLeadsToItsEncryptedAddress()
    {
        var web = new Web(("http://10.0.0.5:3000/manifest.webmanifest", Manifest), ("http://10.0.0.5:3000/api/control-plane/panel", """{"url":"https://p.ornek"}"""),
            ("https://p.ornek/manifest.webmanifest", Manifest));
        Assert.Equal("https://p.ornek/", (await Find("10.0.0.5:3000", web))?.AbsoluteUri);
    }

    [Theory]
    [InlineData("""{"url":""}""")]
    [InlineData("""{"url":"https://kapali.ornek"}""")]
    [InlineData("<html>")]
    [InlineData("")]
    public async Task WithoutOneThatWorksItStaysThere(string answer)
    {
        var web = new Web(("http://10.0.0.5:3000/manifest.webmanifest", Manifest), ("http://10.0.0.5:3000/api/control-plane/panel", answer));
        Assert.Equal("http://10.0.0.5:3000/", (await Find("http://10.0.0.5:3000", web))?.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>")]
    [InlineData("[]")]
    [InlineData("""{"short_name":"Baska"}""")]
    [InlineData("""{"short_name":5}""")]
    public async Task AnotherSiteIsNoPanel(string body) => Assert.Null(await Find("https://p.ornek", new Web(("https://p.ornek/manifest.webmanifest", body))));

    [Fact]
    public async Task TheServerSaysWhereItsPanelIs()
    {
        var web = new Web(("http://sunucu:8080/api/v1/panel", """{"url":"https://p.ornek/"}"""));
        Assert.Equal("https://p.ornek/", (await new PanelFinder(web).OfServerAsync("http://sunucu:8080"))?.AbsoluteUri);
        Assert.Null(await new PanelFinder(web).OfServerAsync("http://baska:8080"));
        Assert.Null(await new PanelFinder(web).OfServerAsync(""));
    }
}
