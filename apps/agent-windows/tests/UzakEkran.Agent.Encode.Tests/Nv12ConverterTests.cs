using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class Nv12ConverterTests
{
    [Theory]
    [InlineData(64, 48, 64 * 4)]
    [InlineData(1280, 720, 1280 * 4)] // large enough for the parallel path
    [InlineData(32, 16, 40 * 4)]      // source rows wider than the picture
    public void Nv12_IsI420_WithInterleavedChroma(int width, int height, int stride)
    {
        var random = new Random(7);
        var bgra = new byte[stride * height];
        random.NextBytes(bgra);

        var i420 = new byte[I420Converter.GetI420Size(width, height)];
        var nv12 = new byte[I420Converter.GetI420Size(width, height)];
        I420Converter.BgraToI420(bgra, width, height, stride, i420);
        I420Converter.BgraToNv12(bgra, width, height, stride, nv12);

        var ySize = width * height;
        var chroma = ySize / 4;
        Assert.Equal(i420.AsSpan(0, ySize).ToArray(), nv12.AsSpan(0, ySize).ToArray());
        for (var i = 0; i < chroma; i++)
        {
            Assert.Equal(i420[ySize + i], nv12[ySize + 2 * i]);              // U
            Assert.Equal(i420[ySize + chroma + i], nv12[ySize + 2 * i + 1]); // V
        }
    }

    [Fact]
    public void Nv12_RejectsOddSizes()
    {
        var buffer = new byte[64 * 64 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() => I420Converter.BgraToNv12(buffer, 63, 64, 64 * 4, new byte[8192]));
        Assert.Throws<ArgumentOutOfRangeException>(() => I420Converter.BgraToNv12(buffer, 64, 63, 64 * 4, new byte[8192]));
    }
}
