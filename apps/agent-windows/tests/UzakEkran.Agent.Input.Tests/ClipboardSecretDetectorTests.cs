using UzakEkran.Agent.Input.Clipboard;
using Xunit;

namespace UzakEkran.Agent.Input.Tests;

public class ClipboardSecretDetectorTests
{
    private static byte[]? None(string _) => null;

    [Theory]
    [InlineData("ExcludeClipboardContentFromMonitorProcessing")]
    [InlineData("Clipboard Viewer Ignore")]
    [InlineData("clipboard viewer ignore")]
    public void PresenceMarkers_AreSecret(string format)
    {
        Assert.True(ClipboardSecretDetector.IsSecret(new[] { "HTML Format", format }, None));
    }

    [Theory]
    [InlineData("CanIncludeInClipboardHistory")]
    [InlineData("CanUploadToCloudClipboard")]
    public void DwordZero_IsSecret_DwordOne_IsNot(string format)
    {
        Assert.True(ClipboardSecretDetector.IsSecret(new[] { format }, _ => new byte[] { 0, 0, 0, 0 }));
        Assert.False(ClipboardSecretDetector.IsSecret(new[] { format }, _ => new byte[] { 1, 0, 0, 0 }));
        Assert.False(ClipboardSecretDetector.IsSecret(new[] { format }, None));
    }

    [Fact]
    public void OrdinaryFormats_AreNotSecret()
    {
        Assert.False(ClipboardSecretDetector.IsSecret(new[] { "HTML Format", "Rich Text Format", "PNG" }, None));
    }
}
