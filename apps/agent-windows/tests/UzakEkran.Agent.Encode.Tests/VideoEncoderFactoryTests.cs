using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class VideoEncoderFactoryTests
{
    [Theory]
    [InlineData("vp8", true)]
    [InlineData("vp9", true)]
    [InlineData("h264", false)]
    [InlineData("H.264", false)]
    public void BestEncoder_IsVp8_WhenH264IsNotWantedOrNotAllowed(string codec, bool preferHardware)
    {
        using var encoder = VideoEncoderFactory.CreateBestEncoder(codec, preferHardware, NullLogger.Instance);

        Assert.IsType<SoftwareVp8Encoder>(encoder);
        Assert.Equal("vp8", encoder.CodecName);
    }

    [Fact]
    public void Encoders_AlwaysHaveVp8_WithTheScalingLimit()
    {
        using var encoders = VideoEncoderFactory.CreateEncoders(new VideoEncoderOptions(PreferredCodec: "vp8", MaxEncodeHeight: 720), NullLogger.Instance);

        var vp8 = Assert.IsType<SoftwareVp8Encoder>(encoders.Vp8);
        Assert.Equal(720, vp8.MaxEncodeHeight);
        Assert.Equal("vp8", encoders.CodecName);
    }

    [Fact]
    public void UnknownCodec_CannotBeSelected()
    {
        using var encoders = VideoEncoderFactory.CreateEncoders(new VideoEncoderOptions(PreferredCodec: "vp8"), NullLogger.Instance);

        Assert.False(encoders.Select("av1"));
        Assert.False(encoders.Select("h264"));
        Assert.True(encoders.Select("vp8"));
    }

    [Fact]
    public void H264Encoder_WithoutMediaFoundationEncoder_ProducesNothing()
    {
        // On Linux (and Windows without a GPU encoder) the hardware encoder finds no MFT:
        // it must fail cleanly, never hand out made-up bytes.
        using var encoder = new MediaFoundationH264Encoder(NullLogger.Instance, H264EncoderSource.HardwareOnly);
        if (OperatingSystem.IsWindows() && encoder.Probe(out _))
        {
            return; // this PC has a hardware encoder; MediaFoundationH264EncoderTests cover it
        }

        encoder.Initialize(64, 64, 30, 1000, 300);
        for (var i = 0; i < 4; i++)
        {
            Assert.Null(encoder.EncodeFrame(SoftwareVp8EncoderTests.Quadrants(64, 64, i)));
        }
        Assert.True(encoder.Faulted, "after repeated failures the encoder must report itself faulted");
    }
}
