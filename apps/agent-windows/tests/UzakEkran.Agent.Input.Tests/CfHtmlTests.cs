using System.Text;
using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class CfHtmlTests
{
    [Theory]
    [InlineData("<b>Kalın</b> ve <i>eğik</i>")]
    [InlineData("")]
    [InlineData("<p>Şişli → İstanbul 😀</p>")]
    public void RoundTrip(string fragment)
    {
        var bytes = CfHtml.FromFragment(fragment);
        Assert.Equal(fragment, CfHtml.ToFragment(bytes));
    }

    [Fact]
    public void HeaderOffsets_PointAtFragment()
    {
        var bytes = CfHtml.FromFragment("<b>ü</b>");
        var text = Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("Version:0.9\r\nStartHTML:", text);
        Assert.Contains("<!--StartFragment--><b>ü</b><!--EndFragment-->", text);
    }

    [Fact]
    public void ReadsBrowserStyleCfHtml_WithTrailingNull()
    {
        // Shape produced by Chrome; offsets computed for this exact string.
        var body = "<html>\r\n<body>\r\n<!--StartFragment--><a href=\"x\">link</a><!--EndFragment-->\r\n</body>\r\n</html>";
        var header = "Version:0.9\r\nStartHTML:0000000105\r\nEndHTML:{0:D10}\r\nStartFragment:{1:D10}\r\nEndFragment:{2:D10}\r\n";
        var probe = string.Format(header, 0, 0, 0);
        var start = probe.Length + body.IndexOf("<a", StringComparison.Ordinal);
        var end = probe.Length + body.IndexOf("<!--EndFragment", StringComparison.Ordinal);
        var full = string.Format(header, probe.Length + body.Length, start, end) + body;
        var bytes = Encoding.UTF8.GetBytes(full).Concat(new byte[] { 0 }).ToArray();
        Assert.Equal("<a href=\"x\">link</a>", CfHtml.ToFragment(bytes));
    }

    [Fact]
    public void FallsBackToMarkers_WhenOffsetsMissing()
    {
        var bytes = Encoding.UTF8.GetBytes("<html><!--StartFragment-->abc<!--EndFragment--></html>");
        Assert.Equal("abc", CfHtml.ToFragment(bytes));
    }
}
