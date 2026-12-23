using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class CapturerVideoSourceTests
{
    [Fact]
    public void OffersOnlyTheEncodersCodec()
    {
        using var source = new CapturerVideoSource(new FakeCapturer(), NullLogger.Instance, new FakeEncoder());

        var formats = source.GetVideoSourceFormats();

        Assert.Single(formats);
        Assert.Equal(VideoCodecsEnum.VP8, formats[0].Codec);
    }

    [Fact]
    public async Task NothingIsEncoded_UntilAPeerIsConnected()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);

        capturer.Raise(Frame(1));
        await Task.Delay(200);
        Assert.Empty(encoder.Calls);
        Assert.Empty(samples);

        source.SetPeerConnected(true);
        capturer.Raise(Frame(2));

        // The source may first send the frame it held from before the connection (see
        // StillScreen_NewPeerGetsTheLastFrame), so frame 1 or 2 can come first.
        await WaitUntil(() => encoder.Calls.Any(c => c.FrameNumber == 2));
        Assert.True(encoder.Calls.First().ForceKeyframe, "a new peer must start with a keyframe");
        Assert.Contains(encoder.Calls.First().FrameNumber, new long[] { 1, 2 });
    }

    [Fact]
    public async Task StillScreen_NewPeerGetsTheLastFrame()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);

        // The desktop changed once before anyone connected, then stayed still.
        capturer.Raise(Frame(7));
        source.SetPeerConnected(true);

        await WaitUntil(() => samples.Count >= 1);
        Assert.Equal(7, encoder.Calls.First().FrameNumber);
        Assert.True(encoder.Calls.First().ForceKeyframe);
    }

    [Fact]
    public async Task StillScreen_ANewSessionStartsFromTheSeededFrame()
    {
        // Each session gets a new source; the capturer sends nothing while the screen is
        // still, so the frame captured before the session must be handed over.
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);

        source.Seed(Frame(9));
        source.SetPeerConnected(true);

        await WaitUntil(() => samples.Count >= 1);
        Assert.Equal(9, encoder.Calls.First().FrameNumber);
        Assert.True(encoder.Calls.First().ForceKeyframe);
    }

    [Fact]
    public async Task FrameHeldBackByTheRateLimit_IsSentLater()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder, fps: 5); // 200 ms between frames
        var samples = Collect(source);
        source.SetPeerConnected(true);

        capturer.Raise(Frame(1));
        await WaitUntil(() => encoder.Calls.Count >= 1);
        capturer.Raise(Frame(2)); // too soon, held back

        await WaitUntil(() => encoder.Calls.Any(c => c.FrameNumber == 2));
        Assert.Equal(2, encoder.Calls.Count);
    }

    [Fact]
    public async Task KeyframeRequest_OnStillScreen_IsServedFromTheLastFrame()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);
        source.SetPeerConnected(true);
        capturer.Raise(Frame(1));
        await WaitUntil(() => encoder.Calls.Count >= 1);

        source.ForceKeyFrame(); // e.g. RTCP PLI

        await WaitUntil(() => encoder.Calls.Count >= 2);
        Assert.True(encoder.Calls.ElementAt(1).ForceKeyframe);
        Assert.Equal(1, encoder.Calls.ElementAt(1).FrameNumber);
    }

    [Theory]
    [InlineData(0, 10000)]      // no keyframe measured yet
    [InlineData(15, 10000)]     // hardware H.264 keeps the 10 s refresh
    [InlineData(120, 12000)]
    [InlineData(170, 15000)]    // Celeron J4125 with software VP8 in the field: capped
    [InlineData(7000, 15000)]
    public void KeyframeRefresh_StretchesWithKeyframeCost(double keyframeEncodeMs, long expectedMs)
    {
        Assert.Equal(expectedMs, CapturerVideoSource.KeyframeRefreshInterval(keyframeEncodeMs));
    }

    [Fact]
    public void CaptureConfig_FrameRateSettingSetsTargetFps()
    {
        // appsettings.json has always written "FrameRate"; it was never bound (capture ran at 60).
        Assert.Equal(30, new UzakEkran.Agent.Core.Models.CaptureConfig().TargetFps);
        var config = new UzakEkran.Agent.Core.Models.CaptureConfig { FrameRate = 15 };
        Assert.Equal(15, config.TargetFps);
        config.FrameRate = 0;
        Assert.Equal(15, config.TargetFps);
    }

    [Fact]
    public async Task StillScreen_GetsAKeyframeEveryFewSeconds()
    {
        // Safety net in case a keyframe request (PLI/FIR) is lost: one every KeyframeRefreshMs.
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        source.SetPeerConnected(true);
        capturer.Raise(Frame(1));
        await WaitUntil(() => encoder.Calls.Count >= 1);
        Assert.True(encoder.Calls.First().ForceKeyframe);

        // Idle refreshes (every second) are delta frames until the keyframe interval passes.
        await WaitUntil(() => encoder.Calls.Skip(1).Any(c => c.ForceKeyframe),
            timeoutMs: (int)CapturerVideoSource.KeyframeRefreshMs + 3000);
        var calls = encoder.Calls.ToArray();
        var refresh = Array.FindIndex(calls, 1, c => c.ForceKeyframe);
        Assert.True(refresh >= 2, $"expected delta refreshes before the periodic keyframe, got it at call {refresh}");
    }

    [Fact]
    public async Task SampleDuration_IsTimeSincePreviousSample()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);
        source.SetPeerConnected(true);

        capturer.Raise(Frame(1));
        await WaitUntil(() => samples.Count >= 1);
        await Task.Delay(300);
        capturer.Raise(Frame(2));
        await WaitUntil(() => samples.Count >= 2);

        var list = samples.ToList();
        Assert.Equal(0u, list[0].Duration);
        // ~300 ms in 90 kHz units; allow for timer and scheduling jitter.
        Assert.InRange(list[1].Duration, 250u * 90, 1500u * 90);
    }

    [Fact]
    public async Task PeerGone_StopsEncoding()
    {
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder();
        using var source = await StartedSource(capturer, encoder);
        source.SetPeerConnected(true);
        capturer.Raise(Frame(1));
        await WaitUntil(() => encoder.Calls.Count >= 1);

        source.SetPeerConnected(false);
        var before = encoder.Calls.Count;
        capturer.Raise(Frame(2));
        await Task.Delay(1300);

        Assert.Equal(before, encoder.Calls.Count);
    }

    [Fact]
    public async Task TheCapturerKnowsWhetherSomeoneIsWatching()
    {
        var capturer = new FakeCapturer();
        var source = await StartedSource(capturer, new FakeEncoder());
        Assert.False(capturer.Watched);

        source.SetPeerConnected(true);
        Assert.True(capturer.Watched);
        source.SetPeerConnected(false);
        Assert.False(capturer.Watched);

        source.SetPeerConnected(true);
        source.Dispose(); // the session ended without another state change
        Assert.False(capturer.Watched);
    }

    [Fact]
    public async Task SlowEncoder_DoesNotHoldUpTheCaptureLoop()
    {
        // Field (Celeron J4125): the capture loop ran the encoder for every frame, so capture
        // time and encode time added up and the picture stayed at 8-12 fps.
        var capturer = new FakeCapturer();
        var encoder = new FakeEncoder { DelayMs = 300 };
        using var source = await StartedSource(capturer, encoder);
        var samples = Collect(source);
        source.SetPeerConnected(true);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        capturer.Raise(Frame(1));
        await WaitUntil(() => encoder.Started >= 1);
        capturer.Raise(Frame(2)); // the encoder is busy with frame 1
        capturer.Raise(Frame(3));
        var raiseMs = watch.ElapsedMilliseconds;

        Assert.True(raiseMs < 250, $"handing frames to the video source took {raiseMs} ms; it must not wait for the encoder");
        // Frame 2 was replaced by 3 before the encoder was free: only the newest is encoded.
        await WaitUntil(() => encoder.Calls.Any(c => c.FrameNumber == 3));
        Assert.DoesNotContain(encoder.Calls, c => c.FrameNumber == 2);
        await WaitUntil(() => samples.Count >= 2);
    }

    [Fact]
    public async Task FramesTheEncoderHadWaiting_GoOutRightAway()
    {
        // An asynchronous hardware encoder that answered late has two frames at once. The
        // second must go out now: kept for the next call, every later frame (and the mouse
        // on it) would reach the screen a frame late.
        var capturer = new FakeCapturer();
        var encoder = new BacklogEncoder();
        using var source = await StartedSource(capturer, encoder, fps: 5);
        var samples = Collect(source);
        source.SetPeerConnected(true);

        capturer.Raise(Frame(1));
        await WaitUntil(() => samples.Count >= 2);

        Assert.Single(encoder.Calls);
        var sent = samples.ToArray();
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, sent[0].Sample);
        Assert.Equal(new byte[] { 9 }, sent[1].Sample);
        Assert.True(sent[1].Duration > 0, "the second frame needs its own RTP timestamp");
        Assert.Null(encoder.TakePending());
    }

    [Fact]
    public void DirtyRegionTracking_IsOffByDefault()
    {
        // Nothing reads CapturedFrame.DirtyRegions; computing them cost the capture loop a full
        // 1080p comparison and an 8 MB copy per frame.
        Assert.False(new UzakEkran.Agent.Core.Models.CaptureConfig().DirtyRegionTracking);
    }

    [Fact]
    public void KeyframeRequest_IsRecognizedFromRtcp()
    {
        var pli = new RTCPCompoundPacket(new RTCPFeedback(1, 2, PSFBFeedbackTypesEnum.PLI).GetBytes());
        var fir = new RTCPCompoundPacket(new RTCPFeedback(1, 2, PSFBFeedbackTypesEnum.FIR).GetBytes());
        var nack = new RTCPCompoundPacket(new RTCPFeedback(1, 2, RTCPFeedbackTypesEnum.NACK, 10, 0).GetBytes());

        Assert.True(WebRtcClient.IsKeyframeRequest(pli));
        Assert.True(WebRtcClient.IsKeyframeRequest(fir));
        Assert.False(WebRtcClient.IsKeyframeRequest(nack));
        Assert.False(WebRtcClient.IsKeyframeRequest(null));
    }

    private static async Task<CapturerVideoSource> StartedSource(FakeCapturer capturer, FakeEncoder encoder, int fps = 30)
    {
        var source = new CapturerVideoSource(capturer, NullLogger.Instance, encoder);
        source.SetFrameRate(fps, 2000);
        await source.InitialiseVideoSourceDevice();
        await source.StartVideo();
        return source;
    }

    private static ConcurrentQueue<(uint Duration, byte[] Sample)> Collect(CapturerVideoSource source)
    {
        var samples = new ConcurrentQueue<(uint, byte[])>();
        source.OnVideoSourceEncodedSample += (duration, sample) => samples.Enqueue((duration, sample));
        return samples;
    }

    private static CapturedFrame Frame(long number) => new()
    {
        Width = 64,
        Height = 48,
        FrameNumber = number,
        Timestamp = DateTime.UtcNow,
        PixelData = new byte[64 * 48 * 4]
    };

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition was not met in time");
            await Task.Delay(10);
        }
    }

    private sealed class FakeCapturer : ICapturer
    {
        public event Action<CapturedFrame>? FrameCaptured;
        public bool IsCapturing => true;
        public bool Watched { get; set; }
        public void Raise(CapturedFrame frame) => FrameCaptured?.Invoke(frame);
        public Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    private class FakeEncoder : IVideoEncoder
    {
        public ConcurrentQueue<(long FrameNumber, bool ForceKeyframe)> Calls { get; } = new();
        public int DelayMs { get; init; }
        private int _started;
        public int Started => Volatile.Read(ref _started);
        public string CodecName => "vp8";
        public bool IsHardwareAccelerated => false;
        public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[] { VideoPixelFormat.BGRA };
        public IReadOnlyList<string> SupportedCodecs => new[] { "vp8" };
        public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat = VideoPixelFormat.NV12) => true;
        public EncodedFrame? EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe = false) => null;

        public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
        {
            Interlocked.Increment(ref _started);
            if (DelayMs > 0) Thread.Sleep(DelayMs);
            Calls.Enqueue((frame.FrameNumber, forceKeyframe));
            return new EncodedFrame { Data = new byte[] { (byte)(forceKeyframe ? 0 : 1), 1, 2, 3 }, IsKeyFrame = forceKeyframe, FrameNumber = frame.FrameNumber };
        }

        public void UpdateBitrate(int bitrateKbps) { }
        public void UpdateFrameRate(int frameRate) { }
        public void RequestKeyframe() { }
        public void Reset() { }
        public EncoderStatistics GetStatistics() => new();
        public EncoderCapabilities GetCapabilities() => new();
        public void Dispose() { }
    }

    private sealed class BacklogEncoder : FakeEncoder, IVideoEncoderBacklog
    {
        private int _pending = 1;

        public EncodedFrame? TakePending()
            => Interlocked.Exchange(ref _pending, 0) == 1 ? new EncodedFrame { Data = new byte[] { 9 } } : null;
    }
}
