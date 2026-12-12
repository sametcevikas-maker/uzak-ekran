using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class VideoEncoderFactoryTests
{
    [Theory]
    [InlineData("h264", true)]
    [InlineData("H.264", false)]
    [InlineData("vp8", true)]
    [InlineData("vp9", false)]
    [InlineData("", true)]
    public void BestEncoder_IsVp8_UntilH264IsImplemented(string codec, bool preferHardware)
    {
        using var encoder = VideoEncoderFactory.CreateBestEncoder(codec, preferHardware, NullLogger.Instance);

        Assert.IsType<SoftwareVp8Encoder>(encoder);
        Assert.Equal("vp8", encoder.CodecName);
    }

    [Fact]
    public void MediaFoundationH264_RefusesToStart_AndProducesNoFrames()
    {
        Assert.False(MediaFoundationH264Encoder.IsAvailable);
        using var encoder = new MediaFoundationH264Encoder(NullLogger.Instance);

        Assert.False(encoder.Initialize(1920, 1080, 30, 8000, 60));
        Assert.False(encoder.IsHardwareAccelerated);
        Assert.Null(encoder.EncodeFrame(SoftwareVp8EncoderTests.Quadrants(64, 64, 1)));
    }
}
