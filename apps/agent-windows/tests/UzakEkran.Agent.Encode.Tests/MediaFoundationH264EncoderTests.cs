using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Encode.MediaFoundation;
using Xunit;
using Xunit.Abstractions;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Encodes with a real Media Foundation H.264 encoder and decodes the result with Microsoft's
/// H.264 decoder. The software encoder tests run wherever Windows has Media Foundation (CI);
/// the hardware test runs only on a PC with a GPU encoder (it is reported as skipped elsewhere).
/// Set UZEK_H264_BENCH=1 to also print timings.
/// </summary>
public sealed class MediaFoundationH264EncoderTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly bool _mfStarted;
    private long _clock;

    public MediaFoundationH264EncoderTests(ITestOutputHelper output)
    {
        _output = output;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                _mfStarted = MfNative.MFStartup(MfNative.MF_VERSION, MfNative.MFSTARTUP_LITE) >= 0;
            }
            catch (DllNotFoundException)
            {
                _mfStarted = false;
            }
        }
    }

    public void Dispose()
    {
        if (_mfStarted) MfNative.MFShutdown();
    }

    private void SkipUnlessEncoder(bool hardware)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Media Foundation is Windows only");
        Skip.IfNot(_mfStarted, "Media Foundation is not installed on this Windows");
        var candidates = H264EncoderCatalog.Enumerate(hardware, out var error);
        foreach (var (activate, name) in candidates)
        {
            _output.WriteLine($"{(hardware ? "hardware" : "software")} H.264 encoder: {name}");
            MfNative.Release(activate);
        }
        Skip.If(candidates.Count == 0, $"no {(hardware ? "hardware" : "software")} H.264 encoder MFT here {error}");
    }

    private MediaFoundationH264Encoder NewEncoder(H264EncoderSource source, int width, int height, int bitrateKbps = 2000, int fps = 30)
    {
        var encoder = new MediaFoundationH264Encoder(NullLogger.Instance, source)
        {
            // Frame times as if captured at the frame rate, however fast the test feeds them.
            ClockHns = () => _clock
        };
        Assert.True(encoder.Initialize(width, height, fps, bitrateKbps, fps * 10));
        return encoder;
    }

    private CapturedFrame Picture(int width, int height, int index, int fps = 30)
    {
        var pixels = new byte[width * height * 4];
        MediaFoundationH264Encoder.TestPicture(pixels, width, height, index);
        _clock = index * 10_000_000L / fps;
        return new CapturedFrame { Width = width, Height = height, FrameNumber = index, Timestamp = DateTime.UtcNow, PixelData = pixels };
    }

    private static H264Bitstream.SpsInfo SpsOf(byte[] accessUnit)
    {
        foreach (var (offset, length) in H264Bitstream.SplitAnnexB(accessUnit))
        {
            if (H264Bitstream.NalType(accessUnit[offset]) == H264Bitstream.NalSps &&
                H264Bitstream.TryParseSps(accessUnit.AsSpan(offset, length), out var sps))
            {
                return sps;
            }
        }
        throw new Xunit.Sdk.XunitException("access unit has no SPS: NAL types " + string.Join(",", H264Bitstream.NalTypes(accessUnit)));
    }

    /// <summary>PSNR of the decoded luma against the luma of the source picture, in dB.</summary>
    private static double LumaPsnr(CapturedFrame source, byte[] decodedNv12, int stride, int width, int height)
    {
        var i420 = new byte[I420Converter.GetI420Size(width, height)];
        I420Converter.BgraToI420(source.PixelData!, width, height, source.Width * 4, i420);
        double sum = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var d = i420[y * width + x] - decodedNv12[y * stride + x];
                sum += d * d;
            }
        }
        var mse = sum / (width * height);
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    /// <summary>The BGRA picture as the GPU conversion delivers it: NV12, with the monitor's size.</summary>
    private static CapturedFrame AsNv12(CapturedFrame bgra)
    {
        var nv12 = new byte[bgra.Width * bgra.Height * 3 / 2];
        I420Converter.BgraToNv12(bgra.PixelData!, bgra.Width, bgra.Height, bgra.Width * 4, nv12);
        return new CapturedFrame
        {
            Width = bgra.Width,
            Height = bgra.Height,
            SourceWidth = bgra.Width * 3 / 2,
            SourceHeight = bgra.Height * 3 / 2,
            PixelFormat = VideoPixelFormat.NV12,
            FrameNumber = bgra.FrameNumber,
            Timestamp = bgra.Timestamp,
            PixelData = nv12,
        };
    }

    private void RoundTrip(H264EncoderSource source, int width, int height, bool nv12Input = false)
    {
        using var encoder = NewEncoder(source, width, height);
        using var decoder = MfH264Decoder.Create(out var decoderError);
        Assert.True(decoder != null, decoderError);

        var encoded = new List<EncodedFrame>();
        var pictures = new List<byte[]>();
        CapturedFrame? last = null;
        var timer = Stopwatch.StartNew();
        for (var i = 0; i < 30; i++)
        {
            last = Picture(width, height, i);
            var frame = encoder.EncodeFrame(nv12Input ? AsNv12(last) : last);
            if (frame == null) continue;
            encoded.Add(frame);
            pictures.AddRange(decoder!.Decode(frame.Data));
        }
        var encodeMs = timer.Elapsed.TotalMilliseconds / 30;
        pictures.AddRange(decoder!.Flush());

        _output.WriteLine($"{encoder.EncoderName} (hardware {encoder.IsHardwareAccelerated}): {encoded.Count} access units, " +
                          $"{encoded.Sum(f => f.Data.Length) / Math.Max(1, encoded.Count)} B average, {encodeMs:F1} ms per frame incl. decode; " +
                          $"decoded {pictures.Count} at {decoder.Width}x{decoder.Height} stride {decoder.Stride}");

        Assert.True(encoded.Count >= 25, $"only {encoded.Count} of 30 frames came out");
        var first = encoded[0];
        Assert.True(first.IsKeyFrame, "the stream must start with a keyframe");
        var types = H264Bitstream.NalTypes(first.Data);
        Assert.Equal(H264Bitstream.NalSps, types[0]);
        Assert.Contains(H264Bitstream.NalPps, types);
        Assert.Contains(H264Bitstream.NalIdr, types);
        Assert.DoesNotContain(H264Bitstream.NalAud, encoded.SelectMany(f => H264Bitstream.NalTypes(f.Data)));

        var sps = SpsOf(first.Data);
        Assert.Equal(width, sps.Width);
        Assert.Equal(height, sps.Height);
        Assert.Equal(66, sps.ProfileIdc); // baseline: every browser decodes it

        Assert.Equal(encoded.Count, pictures.Count);
        Assert.Equal(width, decoder.Width);
        var psnr = LumaPsnr(last!, pictures[^1], decoder.Stride, width, height);
        _output.WriteLine($"last frame luma PSNR {psnr:F1} dB");
        Assert.True(psnr > 30, $"decoded picture differs from the source: PSNR {psnr:F1} dB");
    }

    [SkippableFact]
    public void SoftwareEncoder_RoundTripsThroughTheDecoder()
    {
        SkipUnlessEncoder(hardware: false);
        RoundTrip(H264EncoderSource.SoftwareOnly, 640, 480);
    }

    [SkippableFact]
    public void SoftwareEncoder_TakesNv12FramesFromTheGpuConversion()
    {
        // The frame is encoded at its own size (it was scaled on the GPU), not at SourceWidth.
        SkipUnlessEncoder(hardware: false);
        RoundTrip(H264EncoderSource.SoftwareOnly, 640, 480, nv12Input: true);
    }

    [SkippableFact]
    public void HardwareEncoder_TakesNv12FramesFromTheGpuConversion()
    {
        SkipUnlessEncoder(hardware: true);
        RoundTrip(H264EncoderSource.HardwareOnly, 1280, 720, nv12Input: true);
    }

    [SkippableFact]
    public void HardwareEncoder_RoundTripsThroughTheDecoder()
    {
        SkipUnlessEncoder(hardware: true);
        RoundTrip(H264EncoderSource.HardwareOnly, 1280, 720);
    }

    [SkippableFact]
    public void Probe_FindsTheSoftwareEncoder()
    {
        SkipUnlessEncoder(hardware: false);
        using var encoder = new MediaFoundationH264Encoder(NullLogger.Instance, H264EncoderSource.SoftwareOnly);

        Assert.True(encoder.Probe(out var description), description);
        _output.WriteLine(description);
        Assert.Contains("640x360", description);
        Assert.False(encoder.IsHardwareAccelerated);
    }

    [SkippableFact]
    public void ForcedKeyframe_IsAnIdrWithParameterSets()
    {
        SkipUnlessEncoder(hardware: false);
        using var encoder = NewEncoder(H264EncoderSource.SoftwareOnly, 320, 240);

        var frames = new List<EncodedFrame>();
        for (var i = 0; i < 16; i++)
        {
            var frame = encoder.EncodeFrame(Picture(320, 240, i), forceKeyframe: i == 8);
            if (frame != null) frames.Add(frame);
        }

        var keyframes = frames.Where(f => f.IsKeyFrame).ToList();
        Assert.Equal(2, keyframes.Count);
        foreach (var keyframe in keyframes)
        {
            var types = H264Bitstream.NalTypes(keyframe.Data);
            Assert.Equal(new[] { H264Bitstream.NalSps, H264Bitstream.NalPps }, types.Take(2));
            Assert.Contains(H264Bitstream.NalIdr, types);
        }
        Assert.All(frames.Where(f => !f.IsKeyFrame), f => Assert.DoesNotContain(H264Bitstream.NalIdr, H264Bitstream.NalTypes(f.Data)));
    }

    [SkippableFact]
    public void SizeChange_RestartsWithAKeyframeOfTheNewSize()
    {
        SkipUnlessEncoder(hardware: false);
        using var encoder = NewEncoder(H264EncoderSource.SoftwareOnly, 320, 240);

        for (var i = 0; i < 3; i++) encoder.EncodeFrame(Picture(320, 240, i));
        EncodedFrame? resized = null;
        for (var i = 3; i < 8 && resized == null; i++) resized = encoder.EncodeFrame(Picture(640, 480, i));

        Assert.NotNull(resized);
        Assert.True(resized!.IsKeyFrame);
        var sps = SpsOf(resized.Data);
        Assert.Equal((640, 480), (sps.Width, sps.Height));
        Assert.Equal(640, encoder.EncodeWidth);
    }

    [SkippableFact]
    public void MaxEncodeHeight_ScalesTheScreenDown()
    {
        SkipUnlessEncoder(hardware: false);
        using var encoder = NewEncoder(H264EncoderSource.SoftwareOnly, 1280, 720);
        encoder.MaxEncodeHeight = 360;

        EncodedFrame? first = null;
        for (var i = 0; i < 5 && first == null; i++) first = encoder.EncodeFrame(Picture(1280, 720, i));

        Assert.NotNull(first);
        var sps = SpsOf(first!.Data);
        Assert.Equal((640, 360), (sps.Width, sps.Height));
    }

    [SkippableFact]
    public void BitrateChange_ChangesTheOutputSize()
    {
        SkipUnlessEncoder(hardware: false);
        const int width = 640, height = 360, fps = 30;
        using var encoder = NewEncoder(H264EncoderSource.SoftwareOnly, width, height, bitrateKbps: 4000, fps: fps);
        var random = new Random(3);
        var pixels = new byte[width * height * 4];

        double AverageSize(int from, int count)
        {
            long bytes = 0;
            var frames = 0;
            for (var i = from; i < from + count; i++)
            {
                // Noise: an encoder cannot compress it below its bitrate, so the size follows the target.
                random.NextBytes(pixels);
                _clock = i * 10_000_000L / fps;
                var frame = encoder.EncodeFrame(new CapturedFrame { Width = width, Height = height, FrameNumber = i, Timestamp = DateTime.UtcNow, PixelData = pixels });
                if (frame == null || frame.IsKeyFrame) continue;
                if (i >= from + count / 2)
                {
                    bytes += frame.Data.Length;
                    frames++;
                }
            }
            return frames == 0 ? 0 : (double)bytes / frames;
        }

        var high = AverageSize(0, 60);
        encoder.UpdateBitrate(500);
        var low = AverageSize(60, 60);
        encoder.UpdateBitrate(4000);
        var highAgain = AverageSize(120, 60);
        _output.WriteLine($"P-frame bytes: 4000 kbps {high:F0}, 500 kbps {low:F0}, 4000 kbps again {highAgain:F0} (target at 30 fps: {4000_000 / 8 / fps} / {500_000 / 8 / fps})");

        Assert.True(low < high * 0.5, $"500 kbps frames ({low:F0} B) are not much smaller than 4000 kbps frames ({high:F0} B)");
        Assert.True(highAgain > low * 2, $"frames did not grow again after the bitrate went back up ({low:F0} -> {highAgain:F0} B)");
    }

    [Fact]
    public void WithoutMediaFoundationEncoders_FactoryGivesVp8Only()
    {
        // VP8 only when asked for, or when hardware encoding is off and software H.264 not allowed.
        using var vp8Only = VideoEncoderFactory.CreateEncoders(new VideoEncoderOptions(PreferredCodec: "vp8"), NullLogger.Instance);
        using var noHardware = VideoEncoderFactory.CreateEncoders(new VideoEncoderOptions(EnableHardware: false), NullLogger.Instance);

        Assert.Null(vp8Only.H264);
        Assert.Equal(new[] { "vp8" }, vp8Only.AvailableCodecs);
        Assert.Null(noHardware.H264);
        Assert.Equal("vp8", noHardware.CodecName);
    }

    [SkippableFact]
    public void Factory_OffersSoftwareH264_WhenAllowed()
    {
        SkipUnlessEncoder(hardware: false);
        using var encoders = VideoEncoderFactory.CreateEncoders(
            new VideoEncoderOptions(EnableHardware: false, AllowSoftwareH264: true), NullLogger.Instance);

        Assert.NotNull(encoders.H264);
        Assert.Equal(new[] { "h264", "vp8" }, encoders.AvailableCodecs);
        Assert.True(encoders.Select("h264"));
        Assert.Equal("h264", encoders.CodecName);
    }
}
