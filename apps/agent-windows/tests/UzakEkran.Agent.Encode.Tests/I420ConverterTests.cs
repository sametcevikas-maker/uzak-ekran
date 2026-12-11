using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class I420ConverterTests
{
    [Theory]
    [InlineData(255, 255, 255, 235, 128, 128)] // white
    [InlineData(0, 0, 0, 16, 128, 128)]        // black
    [InlineData(255, 0, 0, 82, 90, 240)]       // red
    [InlineData(0, 255, 0, 144, 54, 34)]       // green
    [InlineData(0, 0, 255, 41, 240, 110)]      // blue
    public void SolidColor_MatchesBt601LimitedRange(int r, int g, int b, int y, int u, int v)
    {
        const int w = 4, h = 4;
        var bgra = Solid(w, h, r, g, b);
        var i420 = new byte[I420Converter.GetI420Size(w, h)];

        I420Converter.BgraToI420(bgra, w, h, w * 4, i420);

        Assert.All(i420[..(w * h)], value => Assert.Equal(y, value));
        Assert.All(i420[(w * h)..(w * h + 4)], value => Assert.Equal(u, value));
        Assert.All(i420[(w * h + 4)..], value => Assert.Equal(v, value));
    }

    [Fact]
    public void Chroma_IsAverageOfTwoByTwoBlock()
    {
        // One 2x2 block: two white and two black pixels -> mid gray, neutral chroma.
        var bgra = new byte[2 * 2 * 4];
        SetPixel(bgra, 2, 0, 0, 255, 255, 255);
        SetPixel(bgra, 2, 1, 1, 255, 255, 255);
        var i420 = new byte[I420Converter.GetI420Size(2, 2)];

        I420Converter.BgraToI420(bgra, 2, 2, 8, i420);

        Assert.Equal(new byte[] { 235, 16, 16, 235 }, i420[..4]);
        Assert.Equal(128, i420[4]);
        Assert.Equal(128, i420[5]);
    }

    [Fact]
    public void RowPadding_IsIgnored()
    {
        const int w = 2, h = 2, stride = 16;
        var bgra = new byte[stride * h];
        Array.Fill(bgra, (byte)0x7F); // padding garbage
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * stride + x * 4;
                bgra[i] = 0; bgra[i + 1] = 0; bgra[i + 2] = 255; bgra[i + 3] = 255; // red
            }
        var i420 = new byte[I420Converter.GetI420Size(w, h)];

        I420Converter.BgraToI420(bgra, w, h, stride, i420);

        Assert.All(i420[..4], value => Assert.Equal(82, value));
        Assert.Equal(90, i420[4]);
        Assert.Equal(240, i420[5]);
    }

    [Fact]
    public void OddDimensions_AreSupported()
    {
        const int w = 3, h = 3;
        Assert.Equal(9 + 2 * 4, I420Converter.GetI420Size(w, h));
        var bgra = Solid(w, h, 255, 255, 255);
        var i420 = new byte[I420Converter.GetI420Size(w, h)];

        I420Converter.BgraToI420(bgra, w, h, w * 4, i420);

        Assert.All(i420[..9], value => Assert.Equal(235, value));
        Assert.All(i420[9..], value => Assert.Equal(128, value));
    }

    [Fact]
    public void LargeFrame_ParallelPathMatchesSmallFramePath()
    {
        // 1280x720 goes through the multi-threaded path; compare with a per-tile reference.
        const int w = 1280, h = 720;
        var rng = new Random(42);
        var bgra = new byte[w * h * 4];
        rng.NextBytes(bgra);
        var i420 = new byte[I420Converter.GetI420Size(w, h)];

        I420Converter.BgraToI420(bgra, w, h, w * 4, i420);

        var expected = new byte[i420.Length];
        for (var y = 0; y < h; y += 2)
        {
            // Convert each 2-row strip on its own (small frames take the single-threaded path).
            var strip = new byte[2 * w * 4];
            Array.Copy(bgra, y * w * 4, strip, 0, strip.Length);
            var stripOut = new byte[I420Converter.GetI420Size(w, 2)];
            I420Converter.BgraToI420(strip, w, 2, w * 4, stripOut);
            Array.Copy(stripOut, 0, expected, y * w, 2 * w);
            Array.Copy(stripOut, 2 * w, expected, w * h + (y / 2) * (w / 2), w / 2);
            Array.Copy(stripOut, 2 * w + w / 2, expected, w * h + (w / 2) * (h / 2) + (y / 2) * (w / 2), w / 2);
        }

        Assert.Equal(expected, i420);
    }

    [Fact]
    public void TooSmallBuffers_Throw()
    {
        Assert.Throws<ArgumentException>(() => I420Converter.BgraToI420(new byte[15], 2, 2, 8, new byte[6]));
        Assert.Throws<ArgumentException>(() => I420Converter.BgraToI420(new byte[16], 2, 2, 8, new byte[5]));
        Assert.Throws<ArgumentOutOfRangeException>(() => I420Converter.BgraToI420(new byte[16], 2, 2, 7, new byte[6]));
    }

    internal static byte[] Solid(int w, int h, int r, int g, int b)
    {
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                SetPixel(bgra, w, x, y, r, g, b);
        return bgra;
    }

    internal static void SetPixel(byte[] bgra, int w, int x, int y, int r, int g, int b)
    {
        var i = (y * w + x) * 4;
        bgra[i] = (byte)b;
        bgra[i + 1] = (byte)g;
        bgra[i + 2] = (byte)r;
        bgra[i + 3] = 255;
    }
}
