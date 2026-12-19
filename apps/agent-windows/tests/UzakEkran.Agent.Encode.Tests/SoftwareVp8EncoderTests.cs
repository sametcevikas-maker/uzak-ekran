using Microsoft.Extensions.Logging.Abstractions;
using SIPSorceryMedia.Encoders.Codecs;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using Xunit;
using Xunit.Abstractions;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Encodes with the real libvpx (vpxmd.dll) and decodes the result again. libvpx ships for Windows
/// only, so on other systems these tests return without checking anything; CI runs them on Windows.
/// </summary>
public class SoftwareVp8EncoderTests
{
    private static bool CanRun => OperatingSystem.IsWindows();

    private readonly ITestOutputHelper _output;

    public SoftwareVp8EncoderTests(ITestOutputHelper output)
    {
        _output = output;
    }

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

    /// <summary>
    /// The adaptive bitrate controller only helps if the encoder obeys a new bitrate while
    /// it runs: frames must shrink after a cut and grow after a raise, without a keyframe.
    /// </summary>
    [Fact]
    public void BitrateChange_ActuallyChangesOutputSize()
    {
        if (!CanRun) return;

        const int w = 1280, h = 720;
        const int frames = 60;
        const int settle = 30; // rate control needs a moment after a change

        using var encoder = NewEncoder(w, h);
        encoder.UpdateBitrate(4000);
        var content = new BusyScreen(w, h);

        var high = EncodePart(encoder, content, frames, settle, out _);

        encoder.UpdateBitrate(500);
        var low = EncodePart(encoder, content, frames, settle, out var keyframesAfterCut);

        encoder.UpdateBitrate(4000);
        var highAgain = EncodePart(encoder, content, frames, settle, out _);

        _output.WriteLine($"4000 kbps: {high:F0} B/frame, 500 kbps: {low:F0} B/frame ({low / high:P0}), " +
                          $"4000 kbps again: {highAgain:F0} B/frame ({highAgain / low:F1}x); keyframes in the 10 frames after the cut: {keyframesAfterCut}");

        Assert.True(low <= high * 0.40, $"After the cut to 500 kbps frames are {low / high:P0} of the 4000 kbps size (want <= 40%).");
        Assert.True(highAgain >= low * 2.0, $"After the raise to 4000 kbps frames grew only {highAgain / low:F1}x (want >= 2x).");
        Assert.Equal(0, keyframesAfterCut);
    }

    /// <summary>
    /// Encodes <paramref name="count"/> frames and returns the average size of those after
    /// the first <paramref name="settle"/>; counts keyframes among the first ten.
    /// </summary>
    private static double EncodePart(SoftwareVp8Encoder encoder, BusyScreen content, int count, int settle, out int earlyKeyframes)
    {
        long bytes = 0;
        earlyKeyframes = 0;
        for (var i = 0; i < count; i++)
        {
            var encoded = encoder.EncodeFrame(content.Next());
            Assert.NotNull(encoded);
            if (i < 10 && encoded!.IsKeyFrame) earlyKeyframes++;
            if (i >= settle) bytes += encoded!.Data.Length;
        }
        return (double)bytes / (count - settle);
    }

    /// <summary>
    /// A still desktop-like picture with grain (±8) that changes in every frame: at a high
    /// bitrate the encoder spends bits on the grain, at a low one its coarsest quantizer
    /// drops it and the frames shrink to almost nothing.
    /// <para>
    /// What did not work on the Windows CI runner: strong grain (±16), or a picture that
    /// scrolls in every frame. Even at the coarsest quantizer (RcMaxQuantizer 56) those
    /// frames stay above the 500 kbps budget (motion data alone is ~4.6 KB a frame at
    /// 720p), the encoder runs into rate debt and keeps frames small for a long time after
    /// the bitrate is raised again: the test then measured the debt, not UpdateBitrate.
    /// The encoder takes frame times from the wall clock, so frames come faster than
    /// 30 fps here and the budget per frame is smaller than in real use.
    /// </para>
    /// </summary>
    private sealed class BusyScreen
    {
        private readonly int _w, _h;
        private readonly byte[] _grain;
        private readonly Random _random = new(12345);
        private long _frame;

        public BusyScreen(int w, int h)
        {
            _w = w;
            _h = h;
            _grain = new byte[w * h];
        }

        public CapturedFrame Next()
        {
            _frame++;
            _random.NextBytes(_grain);
            var bgra = new byte[_w * _h * 4];
            for (var y = 0; y < _h; y++)
            {
                for (var x = 0; x < _w; x++)
                {
                    var baseValue = ((x / 32 + y / 32) & 1) == 0 ? 70 : 180;
                    var ramp = (x & 255) / 4;
                    var grain = (_grain[y * _w + x] & 15) - 8;
                    var i = (y * _w + x) * 4;
                    bgra[i] = (byte)Math.Clamp(baseValue + grain, 0, 255);
                    bgra[i + 1] = (byte)Math.Clamp(baseValue + ramp + grain, 0, 255);
                    bgra[i + 2] = (byte)Math.Clamp(255 - baseValue + grain, 0, 255);
                    bgra[i + 3] = 255;
                }
            }
            return new CapturedFrame
            {
                Width = _w,
                Height = _h,
                FrameNumber = _frame,
                Timestamp = DateTime.UtcNow,
                PixelData = bgra
            };
        }
    }
}
