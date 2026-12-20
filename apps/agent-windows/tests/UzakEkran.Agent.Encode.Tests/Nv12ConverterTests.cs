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
    public void Nv12ToI420_SplitsTheChroma()
    {
        const int w = 6, h = 4;
        var nv12 = new byte[w * h * 3 / 2];
        for (var i = 0; i < nv12.Length; i++) nv12[i] = (byte)i;

        var i420 = new byte[I420Converter.GetI420Size(w, h)];
        I420Converter.Nv12ToI420(nv12, w, h, i420);

        Assert.Equal(nv12.AsSpan(0, w * h).ToArray(), i420.AsSpan(0, w * h).ToArray());
        // NV12 chroma: U0 V0 U1 V1 ... -> I420: U0 U1 ... V0 V1 ...
        Assert.Equal(new byte[] { 24, 26, 28, 30, 32, 34 }, i420.AsSpan(w * h, 6).ToArray());
        Assert.Equal(new byte[] { 25, 27, 29, 31, 33, 35 }, i420.AsSpan(w * h + 6, 6).ToArray());
        Assert.Throws<ArgumentException>(() => I420Converter.Nv12ToI420(nv12, 5, 4, i420));
    }

    [Fact]
    public void CapturedFrame_SizesFollowThePixelFormat()
    {
        var bgra = new UzakEkran.Agent.Core.Models.CapturedFrame { Width = 1920, Height = 1080 };
        Assert.Equal(1920L * 1080 * 4, bgra.RequiredBytes);
        Assert.Equal(1920, bgra.DesktopWidth);

        var nv12 = new UzakEkran.Agent.Core.Models.CapturedFrame
        {
            Width = 1280, Height = 720, SourceWidth = 1920, SourceHeight = 1080,
            PixelFormat = UzakEkran.Agent.Core.Abstractions.VideoPixelFormat.NV12,
        };
        Assert.Equal(1280L * 720 * 3 / 2, nv12.RequiredBytes);
        Assert.Equal((1920, 1080), (nv12.DesktopWidth, nv12.DesktopHeight));

        // The panel's video size: the GPU already scaled the NV12 frame; BGRA is scaled by the encoder.
        Assert.Equal((1280, 720), UzakEkran.Agent.Network.WebRtcClient.FrameVideoSize(nv12, 720));
        Assert.Equal((1280, 720), UzakEkran.Agent.Network.WebRtcClient.FrameVideoSize(bgra, 720));
        Assert.Equal((1920, 1080), UzakEkran.Agent.Network.WebRtcClient.FrameVideoSize(bgra, 0));
    }

    [Fact]
    public void Nv12_RejectsOddSizes()
    {
        var buffer = new byte[64 * 64 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() => I420Converter.BgraToNv12(buffer, 63, 64, 64 * 4, new byte[8192]));
        Assert.Throws<ArgumentOutOfRangeException>(() => I420Converter.BgraToNv12(buffer, 64, 63, 64 * 4, new byte[8192]));
    }
}
