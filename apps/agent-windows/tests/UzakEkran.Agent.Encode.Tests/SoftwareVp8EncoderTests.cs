using Microsoft.Extensions.Logging.Abstractions;
using SIPSorceryMedia.Encoders.Codecs;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using Xunit;
using Xunit.Abstractions;
using CoreIVideoEncoder = UzakEkran.Agent.Core.Abstractions.IVideoEncoder;
using System.Diagnostics;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Encodes with the real libvpx (vpxmd.dll) and decodes the result again. libvpx ships for Windows
/// only, so on other systems these tests return without checking anything; CI runs them on Windows.
/// </summary>
public class SoftwareVp8EncoderTests
{
    private static bool CanRun => OperatingSystem.IsWindows();

    public SoftwareVp8EncoderTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private ITestOutputHelper? _output;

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
    /// Verifies that UpdateBitrate actually changes the output bitrate.
    /// This is critical for ABR (BitrateController) to work correctly.
    /// </summary>
    [Fact]
    public void BitrateChange_ActuallyChangesOutputSize()
    {
        if (!CanRun) return;

        const int w = 1280, h = 720;
        const int fps = 30;
        const int framesPart1 = 90;
        const int framesPart2 = 90;
        const int settleFrames = 30; // frames to skip after bitrate change

        using var encoder = NewEncoder(w, h);
        var stopwatch = new Stopwatch();

        // Part 1: Encode at 4000 kbps with synthetic changing content
        long totalBytesPart1 = 0;
        int keyFramesPart1 = 0;

        for (int i = 0; i < framesPart1; i++)
        {
            var frame = SyntheticChangingFrame(w, h, i + 1);
            var encoded = encoder.EncodeFrame(frame);
            Assert.NotNull(encoded);
            totalBytesPart1 += encoded!.Data.Length;
            if (encoded.IsKeyFrame) keyFramesPart1++;
        }

        var avgBytesPart1 = (double)totalBytesPart1 / framesPart1;
        var actualKbpsPart1 = avgBytesPart1 * fps * 8 / 1000.0;

        // Part 2: Reduce bitrate to 500 kbps
        encoder.UpdateBitrate(500);
        Assert.Equal(500, encoder.GetStatistics().CurrentBitrateKbps);

        long totalBytesPart2 = 0;
        int keyFramesPart2 = 0;
        int keyFramesAfterChange = 0;

        for (int i = 0; i < framesPart2; i++)
        {
            var frame = SyntheticChangingFrame(w, h, framesPart1 + i + 1);
            var encoded = encoder.EncodeFrame(frame);
            Assert.NotNull(encoded);
            if (i >= settleFrames)
            {
                totalBytesPart2 += encoded!.Data.Length;
            }
            if (encoded.IsKeyFrame)
            {
                keyFramesPart2++;
                if (i < 10) keyFramesAfterChange++; // first 10 frames after change
            }
        }

        var avgBytesPart2 = (double)totalBytesPart2 / (framesPart2 - settleFrames);
        var actualKbpsPart2 = avgBytesPart2 * fps * 8 / 1000.0;

        // Output measurements
        _output?.WriteLine($"=== BitrateChange_ActuallyChangesOutputSize ===");
        _output?.WriteLine($"Part 1 (4000 kbps target): {framesPart1} frames, avg {avgBytesPart1:F0} bytes/frame = {actualKbpsPart1:F0} kbps, keyframes: {keyFramesPart1}");
        _output?.WriteLine($"Part 2 (500 kbps target): {framesPart2 - settleFrames} measured frames, avg {avgBytesPart2:F0} bytes/frame = {actualKbpsPart2:F0} kbps, keyframes: {keyFramesPart2}");
        _output?.WriteLine($"Ratio Part2/Part1: {(avgBytesPart2 / avgBytesPart1) * 100:F1}%");
        _output?.WriteLine($"Keyframes in first 10 frames after change: {keyFramesAfterChange}");

        // Assertions
        // 1. Second part should be ≤ 40% of first part (significant reduction)
        Assert.True(avgBytesPart2 <= avgBytesPart1 * 0.40,
            $"Bitrate reduction failed: Part2 avg {avgBytesPart2:F0} bytes > 40% of Part1 {avgBytesPart1:F0} bytes (ratio: {(avgBytesPart2 / avgBytesPart1) * 100:F1}%)");

        // 2. UpdateBitrate should NOT force keyframe: no keyframe in first 10 frames after change
        Assert.Equal(0, keyFramesAfterChange);

        // 3. Reverse test: 500 -> 4000 kbps, output should grow significantly
        encoder.UpdateBitrate(4000);
        Assert.Equal(4000, encoder.GetStatistics().CurrentBitrateKbps);

        long totalBytesPart3 = 0;
        for (int i = 0; i < framesPart2; i++)
        {
            var frame = SyntheticChangingFrame(w, h, framesPart1 + framesPart2 + i + 1);
            var encoded = encoder.EncodeFrame(frame);
            Assert.NotNull(encoded);
            if (i >= settleFrames)
            {
                totalBytesPart3 += encoded!.Data.Length;
            }
        }

        var avgBytesPart3 = (double)totalBytesPart3 / (framesPart2 - settleFrames);
        _output?.WriteLine($"Part 3 (4000 kbps again): {framesPart2 - settleFrames} measured frames, avg {avgBytesPart3:F0} bytes/frame");
        _output?.WriteLine($"Ratio Part3/Part2: {avgBytesPart3 / avgBytesPart2:F1}x");

        // Part 3 should be at least 2x Part 2
        Assert.True(avgBytesPart3 >= avgBytesPart2 * 2.0,
            $"Bitrate increase failed: Part3 avg {avgBytesPart3:F0} bytes < 2x Part2 {avgBytesPart2:F0} bytes (ratio: {avgBytesPart3 / avgBytesPart2:F1}x)");
    }

    /// <summary>
    /// Generates a frame with synthetic content that changes every frame and is hard to compress.
    /// Uses a fixed seed per frame so it's deterministic but produces different content each frame.
    /// </summary>
    private static CapturedFrame SyntheticChangingFrame(int w, int h, long frameNumber)
    {
        var bgra = new byte[w * h * 4];
        var rand = new Random((int)(frameNumber ^ 0x9E3779B9)); // Knuth's hash for good distribution

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                // Generate per-pixel noise that changes every frame
                // Use 16x16 blocks with random colors per block per frame
                var blockX = x / 16;
                var blockY = y / 16;
                var blockSeed = (int)((frameNumber << 16) ^ (blockX << 8) ^ blockY ^ 0xC6A4A793);
                var blockRand = new Random(blockSeed);

                // 50% chance of random color, 50% gray (simulates screen content with some static areas)
                var (r, g, b) = blockRand.Next(2) == 0
                    ? (blockRand.Next(256), blockRand.Next(256), blockRand.Next(256))
                    : (128, 128, 128);

                // Dark border
                if (x < 8 || y < 8 || x >= w - 8 || y >= h - 8)
                {
                    r = 30; g = 30; b = 30;
                }

                var idx = (y * w + x) * 4;
                bgra[idx] = (byte)b;
                bgra[idx + 1] = (byte)g;
                bgra[idx + 2] = (byte)r;
                bgra[idx + 3] = 255;
            }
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
}
