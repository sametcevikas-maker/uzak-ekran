using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class VideoScalingTests
{
    [Theory]
    [InlineData(1920, 1080, 720, 1280, 720)]
    [InlineData(1920, 1080, 1080, 1920, 1080)]
    [InlineData(1920, 1080, 0, 1920, 1080)]
    [InlineData(3840, 2160, 1080, 1920, 1080)]
    [InlineData(1366, 768, 720, 1280, 720)]
    [InlineData(2560, 1080, 720, 1706, 720)]
    [InlineData(1280, 1024, 720, 900, 720)]
    [InlineData(1281, 721, 1080, 1280, 720)] // odd sizes are cropped to even
    [InlineData(1080, 1920, 720, 720, 1280)] // a portrait screen: as many pixels as a landscape one
    [InlineData(1080, 1920, 1080, 1080, 1920)]
    [InlineData(1200, 1920, 720, 720, 1152)]
    public void FitKeepsAspectWithEvenSides(int w, int h, int max, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), VideoScaling.Fit(w, h, max));
    }

    [Fact]
    public void DownscaleAveragesTheCoveredPixels()
    {
        // 4x2 source to 2x1: each target pixel averages a 2x2 block.
        var source = new byte[]
        {
            0, 0, 0, 255,      100, 100, 100, 255,   200, 0, 0, 255,   200, 0, 0, 255,
            100, 100, 100, 255, 200, 200, 200, 255,  0, 200, 0, 255,   0, 200, 0, 255,
        };
        var target = new byte[2 * 1 * 4];

        VideoScaling.DownscaleBgra(source, 4, 2, 16, target, 2, 1);

        Assert.Equal(new byte[] { 100, 100, 100, 255, 100, 100, 0, 255 }, target);
    }

    [Fact]
    public void DownscaleOneAndAHalfKeepsAThinLine()
    {
        // 1920x1080 white with a one-pixel black vertical line; 720p must not lose it.
        const int w = 1920, h = 1080;
        var source = new byte[w * h * 4];
        System.Array.Fill(source, (byte)255);
        for (var y = 0; y < h; y++)
        {
            var i = (y * w + 961) * 4;
            source[i] = source[i + 1] = source[i + 2] = 0;
        }
        var target = new byte[1280 * 720 * 4];

        VideoScaling.DownscaleBgra(source, w, h, w * 4, target, 1280, 720);

        // Column 961 falls in target column 641 (source 961..962), half covered.
        var darkest = 255;
        for (var x = 638; x <= 642; x++) darkest = System.Math.Min(darkest, (int)target[(360 * 1280 + x) * 4]);
        Assert.True(darkest <= 128, $"line lost, darkest {darkest}");
        Assert.Equal(255, target[(360 * 1280 + 100) * 4]);
    }
}
