using Microsoft.Extensions.Logging.Abstractions;
using SIPSorceryMedia.Encoders.Codecs;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using Xunit;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Encodes with the real libvpx (vpxmd.dll) and decodes the result again. libvpx ships for Windows
/// only, so on other systems these tests return without checking anything; CI runs them on Windows.
/// </summary>
public class SoftwareVp8EncoderTests
{
    private static bool CanRun => OperatingSystem.IsWindows();

    [Fact]
    public void FirstFrame_IsRealVp8Keyframe_WithFrameSize()
    {
        if (!CanRun) return;
        using var encoder = NewEncoder(640, 480);

        var encoded = encoder.EncodeFrame(Quadrants(640, 480, 1));

        Assert.NotNull(encoded);
        Assert.True(encoded!.IsKeyFrame);
        var data = encoded.Data;
        // VP8 keyframe: frame tag bit 0 == 0, start code 9d 01 2a, then 14-bit width and height.
        Assert.Equal(0, data[0] & 0x01);
        Assert.Equal(new byte[] { 0x9d, 0x01, 0x2a }, data[3..6]);
        Assert.Equal(640, BitConverter.ToUInt16(data, 6) & 0x3FFF);
        Assert.Equal(480, BitConverter.ToUInt16(data, 8) & 0x3FFF);
    }

    [Fact]
    public void Output_DecodesBackToTheCapturedPicture()
    {
        if (!CanRun) return;
        const int w = 320, h = 240;
        using var encoder = NewEncoder(w, h);
        using var decoder = new Vp8Codec();
        decoder.InitialiseDecoder();

        var frame = Quadrants(w, h, 1);
        var source = new byte[I420Converter.GetI420Size(w, h)];
        I420Converter.BgraToI420(frame.PixelData, w, h, w * 4, source);

        byte[]? decoded = null;
        // A few frames so rate control settles; the picture is the same each time.
        for (var i = 0; i < 5; i++)
        {
            var encoded = encoder.EncodeFrame(Quadrants(w, h, i + 1));
            Assert.NotNull(encoded);
            var frames = decoder.Decode(encoded!.Data, encoded.Data.Length, out var dw, out var dh);
            Assert.Single(frames);
            Assert.Equal((uint)w, dw);
            Assert.Equal((uint)h, dh);
            decoded = frames[0];
        }

        Assert.Equal(source.Length, decoded!.Length);
        var lumaError = MeanAbsoluteError(source.AsSpan(0, w * h), decoded.AsSpan(0, w * h));
        var chromaError = MeanAbsoluteError(source.AsSpan(w * h), decoded.AsSpan(w * h));
        Assert.True(lumaError < 3, $"Luma differs by {lumaError:F2} on average");
        Assert.True(chromaError < 3, $"Chroma differs by {chromaError:F2} on average");
    }

    [Fact]
    public void UnchangedScreen_GivesSmallInterFrames_AndKeyframeOnRequest()
    {
        if (!CanRun) return;
        using var encoder = NewEncoder(640, 480);

        var key = encoder.EncodeFrame(Quadrants(640, 480, 1))!;
        var inter = encoder.EncodeFrame(Quadrants(640, 480, 2))!;
        Assert.True(key.IsKeyFrame);
        Assert.False(inter.IsKeyFrame);
        Assert.Equal(1, inter.Data[0] & 0x01);
        Assert.True(inter.Data.Length < key.Data.Length, $"inter {inter.Data.Length} vs key {key.Data.Length} bytes");

        encoder.RequestKeyframe();
        Assert.True(encoder.EncodeFrame(Quadrants(640, 480, 3))!.IsKeyFrame);
        Assert.False(encoder.EncodeFrame(Quadrants(640, 480, 4))!.IsKeyFrame);
        Assert.True(encoder.EncodeFrame(Quadrants(640, 480, 5), forceKeyframe: true)!.IsKeyFrame);

        var stats = encoder.GetStatistics();
        Assert.Equal(5, stats.FramesEncoded);
        Assert.Equal(3, stats.KeyFramesEncoded);
    }

    [Fact]
    public void ScreenSizeChange_RestartsWithKeyframeOfNewSize()
    {
        if (!CanRun) return;
        using var encoder = NewEncoder(640, 480);
        Assert.True(encoder.EncodeFrame(Quadrants(640, 480, 1))!.IsKeyFrame);
        Assert.False(encoder.EncodeFrame(Quadrants(640, 480, 2))!.IsKeyFrame);

        var resized = encoder.EncodeFrame(Quadrants(800, 600, 3))!;

        Assert.True(resized.IsKeyFrame);
        Assert.Equal(800, BitConverter.ToUInt16(resized.Data, 6) & 0x3FFF);
        Assert.Equal(600, BitConverter.ToUInt16(resized.Data, 8) & 0x3FFF);
        Assert.Equal(800, encoder.EncodeWidth);
    }

    [Fact]
    public void MaxEncodeHeight_ScalesTheScreenDown()
    {
        if (!CanRun) return;
        using var encoder = new SoftwareVp8Encoder(NullLogger.Instance) { MaxEncodeHeight = 720 };

        var encoded = encoder.EncodeFrame(Quadrants(1920, 1080, 1))!;

        Assert.True(encoded.IsKeyFrame);
        Assert.Equal(1280, BitConverter.ToUInt16(encoded.Data, 6) & 0x3FFF);
        Assert.Equal(720, BitConverter.ToUInt16(encoded.Data, 8) & 0x3FFF);
        Assert.Equal(1280, encoder.EncodeWidth);
        Assert.False(encoder.EncodeFrame(Quadrants(1920, 1080, 2))!.IsKeyFrame);
    }

    [Fact]
    public void OddSize_IsCroppedToEven()
    {
        if (!CanRun) return;
        using var encoder = new SoftwareVp8Encoder(NullLogger.Instance);

        var encoded = encoder.EncodeFrame(Quadrants(321, 241, 1))!;

        Assert.Equal(320, BitConverter.ToUInt16(encoded.Data, 6) & 0x3FFF);
        Assert.Equal(240, BitConverter.ToUInt16(encoded.Data, 8) & 0x3FFF);
    }

    [Fact]
    public void BitrateChange_KeepsEncoding()
    {
        if (!CanRun) return;
        using var encoder = NewEncoder(640, 480);
        Assert.NotNull(encoder.EncodeFrame(Quadrants(640, 480, 1)));

        encoder.UpdateBitrate(500);
        encoder.UpdateBitrate(6000);
        encoder.UpdateFrameRate(15);

        var next = encoder.EncodeFrame(Quadrants(640, 480, 2));
        Assert.NotNull(next);
        Assert.Equal(6000, encoder.GetStatistics().CurrentBitrateKbps);
    }

    [Fact]
    public void CoreInterface_AcceptsBgraAndI420()
    {
        if (!CanRun) return;
        CoreIVideoEncoder encoder = NewEncoder(64, 64);
        try
        {
            var bgra = Quadrants(64, 64, 1).PixelData!;
            Assert.NotNull(encoder.EncodeFrame(bgra, 64, 64, UzakEkran.Agent.Core.Abstractions.VideoPixelFormat.BGRA));

            var i420 = new byte[I420Converter.GetI420Size(64, 64)];
            I420Converter.BgraToI420(bgra, 64, 64, 64 * 4, i420);
            Assert.NotNull(encoder.EncodeFrame(i420, 64, 64, UzakEkran.Agent.Core.Abstractions.VideoPixelFormat.YUV420P));

            Assert.Null(encoder.EncodeFrame(i420, 64, 64, UzakEkran.Agent.Core.Abstractions.VideoPixelFormat.NV12));
        }
        finally
        {
            encoder.Dispose();
        }
    }

    private static SoftwareVp8Encoder NewEncoder(int w, int h)
    {
        var encoder = new SoftwareVp8Encoder(NullLogger.Instance);
        Assert.True(encoder.Initialize(w, h, 30, 2000, 300), "libvpx could not be initialized");
        return encoder;
    }

    /// <summary>Red, green, blue and white quadrants with a dark border, like a simple desktop.</summary>
    internal static CapturedFrame Quadrants(int w, int h, long frameNumber)
    {
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var border = x < 8 || y < 8 || x >= w - 8 || y >= h - 8;
                var (r, g, b) = border ? (30, 30, 30)
                    : (x < w / 2, y < h / 2) switch
                    {
                        (true, true) => (220, 40, 40),
                        (false, true) => (40, 200, 60),
                        (true, false) => (40, 60, 220),
                        _ => (240, 240, 240),
                    };
                I420ConverterTests.SetPixel(bgra, w, x, y, r, g, b);
            }

        return new CapturedFrame
        {
            Width = w,
            Height = h,
            FrameNumber = frameNumber,
            Timestamp = DateTime.UtcNow,
            PixelData = bgra
        };
    }

    private static double MeanAbsoluteError(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }
}
