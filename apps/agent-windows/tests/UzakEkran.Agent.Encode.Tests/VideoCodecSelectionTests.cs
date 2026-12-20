using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;
using UzakEkran.Agent.Network;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

/// <summary>
/// Which codec a panel session gets: H.264 when the agent has a working encoder and the browser's
/// offer takes packetization-mode=1, VP8 otherwise; checked against real SIPSorcery negotiation.
/// </summary>
public class VideoCodecSelectionTests
{
    /// <summary>A Chrome offer as the panel makes it (recvonly video, audio, data channel).</summary>
    private static string ChromeOffer() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "chrome-offer.sdp"))
            .Replace("\r\n", "\n").Replace("\n", "\r\n");

    /// <summary>The same offer without H.264 (e.g. Firefox before it downloaded OpenH264).</summary>
    private static string OfferWithoutH264()
    {
        var lines = ChromeOffer().Split("\r\n").ToList();
        var h264Pts = lines.Where(l => l.StartsWith("a=rtpmap:") && l.Contains(" H264/"))
            .Select(l => l["a=rtpmap:".Length..l.IndexOf(' ')]).ToHashSet();
        lines.RemoveAll(l => h264Pts.Any(pt => l.StartsWith($"a=rtpmap:{pt} ") || l.StartsWith($"a=fmtp:{pt} ") || l.StartsWith($"a=rtcp-fb:{pt} ")));
        return string.Join("\r\n", lines);
    }

    /// <summary>H.264 only with packetization-mode=0 (single NAL units), which the agent cannot send.</summary>
    private static string OfferWithMode0Only() =>
        string.Join("\r\n", ChromeOffer().Split("\r\n").Select(l => l.Replace("packetization-mode=1", "packetization-mode=0")));

    [Fact]
    public void OfferedCodecs_FromChromeOffer()
    {
        var codecs = VideoCodecNegotiation.OfferedVideoCodecs(ChromeOffer());

        Assert.Contains("vp8", codecs);
        Assert.Contains("h264", codecs);
        Assert.Contains("av1", codecs);
        Assert.DoesNotContain("opus", codecs); // audio section is not video
    }

    [Theory]
    [InlineData("chrome", "h264")]
    [InlineData("no-h264", "vp8")]
    [InlineData("mode0", "vp8")]
    [InlineData("none", "vp8")]
    public void Choose_PrefersH264_OnlyWhenTheBrowserCanReceiveIt(string offer, string expected)
    {
        var sdp = offer switch
        {
            "chrome" => ChromeOffer(),
            "no-h264" => OfferWithoutH264(),
            "mode0" => OfferWithMode0Only(),
            _ => null
        };

        Assert.Equal(expected, VideoCodecNegotiation.Choose(new[] { "h264", "vp8" }, sdp));
        Assert.Equal("vp8", VideoCodecNegotiation.Choose(new[] { "vp8" }, sdp));
    }

    [Theory]
    [InlineData(true, VideoCodecsEnum.H264)]
    [InlineData(false, VideoCodecsEnum.VP8)]
    public void NarrowedTrack_MakesSipsorceryAnswerAndSendTheChosenCodec(bool browserHasH264, VideoCodecsEnum expected)
    {
        // What WebRtcClient does: the track offers H.264 and VP8, then is narrowed to the codec
        // chosen from the offer. Without narrowing SIPSorcery follows the offer's order (VP8 first).
        var vp8 = new FakeEncoder("vp8");
        var h264 = new FakeEncoder("h264");
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, vp8, h264);
        using var source = new CapturerVideoSource(new FakeCapturer(), NullLogger.Instance, encoders);
        var sdp = browserHasH264 ? ChromeOffer() : OfferWithoutH264();

        using var pc = new RTCPeerConnection(new RTCConfiguration());
        var track = new MediaStreamTrack(source.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly);
        pc.addTrack(track);
        var negotiated = new List<VideoFormat>();
        pc.OnVideoFormatsNegotiated += formats => negotiated.AddRange(formats);

        var format = source.SelectFormatForOffer(sdp);
        track.Capabilities.Clear();
        track.Capabilities.Add(new SDPAudioVideoMediaFormat(format));
        Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp }));
        var answer = pc.createAnswer(new RTCAnswerOptions());

        var videoCodecs = answer.sdp.Split("\r\n")
            .SkipWhile(l => !l.StartsWith("m=video"))
            .TakeWhile((l, i) => i == 0 || !l.StartsWith("m="))
            .Where(l => l.StartsWith("a=rtpmap:"))
            .Select(l => l.Split(' ')[1].Split('/')[0])
            .Distinct()
            .ToList();
        Assert.Equal(new[] { expected == VideoCodecsEnum.H264 ? "H264" : "VP8" }, videoCodecs);
        Assert.Equal(expected, pc.VideoStream!.GetSendingFormat().ToVideoFormat().Codec);
        Assert.Equal(expected, source.ActiveCodec);
        if (expected == VideoCodecsEnum.H264)
        {
            // Only packetization-mode=1 entries are answered.
            Assert.DoesNotContain("packetization-mode=0", answer.sdp);
        }
    }

    [Fact]
    public async Task SelectedCodec_GetsTheFrames()
    {
        var vp8 = new FakeEncoder("vp8");
        var h264 = new FakeEncoder("h264");
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, vp8, h264);
        var capturer = new FakeCapturer();
        using var source = new CapturerVideoSource(capturer, NullLogger.Instance, encoders);
        await source.InitialiseVideoSourceDevice();
        await source.StartVideo();

        Assert.Equal(new[] { VideoCodecsEnum.H264, VideoCodecsEnum.VP8 }, source.GetVideoSourceFormats().Select(f => f.Codec));
        Assert.Equal(VideoCodecsEnum.H264, source.SelectFormatForOffer(ChromeOffer()).Codec);
        source.SetPeerConnected(true);
        capturer.Raise(Frame(1));
        await WaitUntil(() => h264.Calls.Count >= 1);
        Assert.Empty(vp8.Calls);

        // The next session's browser has no H.264.
        Assert.Equal(VideoCodecsEnum.VP8, source.SelectFormatForOffer(OfferWithoutH264()).Codec);
        Assert.Equal("vp8", encoders.CodecName);
        capturer.Raise(Frame(2));
        await WaitUntil(() => vp8.Calls.Count >= 1);
    }

    [Fact]
    public void FaultedH264_IsNoLongerOffered()
    {
        var h264 = new FakeEncoder("h264");
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, new FakeEncoder("vp8"), h264);
        using var source = new CapturerVideoSource(new FakeCapturer(), NullLogger.Instance, encoders);

        h264.Faulted = true;

        Assert.Equal(new[] { "vp8" }, encoders.AvailableCodecs);
        Assert.Equal(VideoCodecsEnum.VP8, source.SelectFormatForOffer(ChromeOffer()).Codec);
        Assert.False(encoders.Select("h264"));
    }

    [Fact]
    public async Task H264ThatCannotStart_LeavesVp8()
    {
        var h264 = new FakeEncoder("h264") { InitializeResult = false };
        var vp8 = new FakeEncoder("vp8");
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, vp8, h264);
        using var source = new CapturerVideoSource(new FakeCapturer(), NullLogger.Instance, encoders);

        await source.InitialiseVideoSourceDevice();

        Assert.Equal(new[] { "vp8" }, encoders.AvailableCodecs);
        Assert.Equal(VideoCodecsEnum.VP8, source.SelectFormatForOffer(ChromeOffer()).Codec);
    }

    [Fact]
    public void BitrateAndFrameRate_GoToBothEncoders()
    {
        var vp8 = new FakeEncoder("vp8");
        var h264 = new FakeEncoder("h264");
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, vp8, h264);

        encoders.UpdateBitrate(1234);
        encoders.UpdateFrameRate(12);

        Assert.Equal(1234, vp8.Bitrate);
        Assert.Equal(1234, h264.Bitrate);
        Assert.Equal(12, vp8.FrameRate);
        Assert.Equal(12, h264.FrameRate);
    }

    [Fact]
    public void Vp8Only_WithoutAnH264Encoder()
    {
        using var encoders = new SelectableVideoEncoder(NullLogger.Instance, new FakeEncoder("vp8"));
        using var source = new CapturerVideoSource(new FakeCapturer(), NullLogger.Instance, encoders);

        Assert.Equal(new[] { VideoCodecsEnum.VP8 }, source.GetVideoSourceFormats().Select(f => f.Codec));
        Assert.Equal(VideoCodecsEnum.VP8, source.SelectFormatForOffer(ChromeOffer()).Codec);
    }

    [Fact]
    public void KeyframeDetection_FollowsTheCodec()
    {
        var idr = new byte[] { 0, 0, 0, 1, 0x67, 0x42, 0, 0x1f, 0, 0, 0, 1, 0x68, 0xce, 0, 0, 1, 0x65, 0x88 };
        var p = new byte[] { 0, 0, 0, 1, 0x41, 0x9a };

        Assert.True(WebRtcClient.IsKeyFrame(VideoCodecsEnum.H264, idr));
        Assert.False(WebRtcClient.IsKeyFrame(VideoCodecsEnum.H264, p));
        Assert.True(WebRtcClient.IsKeyFrame(VideoCodecsEnum.VP8, new byte[] { 0x10, 0x02 }));
        Assert.False(WebRtcClient.IsKeyFrame(VideoCodecsEnum.VP8, new byte[] { 0x11, 0x02 }));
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
        public void Raise(CapturedFrame frame) => FrameCaptured?.Invoke(frame);
        public Task<bool> StartAsync(IntPtr windowHandle = default, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class FakeEncoder : IVideoEncoder, IVideoEncoderHealth
    {
        public FakeEncoder(string codec) => CodecName = codec;

        public ConcurrentQueue<(long FrameNumber, bool ForceKeyframe)> Calls { get; } = new();
        public bool InitializeResult { get; init; } = true;
        public bool Faulted { get; set; }
        public int Bitrate { get; private set; }
        public int FrameRate { get; private set; }
        public string CodecName { get; }
        public bool IsHardwareAccelerated => CodecName == "h264";
        public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[] { VideoPixelFormat.BGRA };
        public IReadOnlyList<string> SupportedCodecs => new[] { CodecName };
        public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat = VideoPixelFormat.NV12) => InitializeResult;
        public EncodedFrame? EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe = false) => null;

        public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
        {
            Calls.Enqueue((frame.FrameNumber, forceKeyframe));
            return new EncodedFrame { Data = new byte[] { 0, 0, 0, 1, 0x65, 1 }, IsKeyFrame = forceKeyframe, FrameNumber = frame.FrameNumber };
        }

        public void UpdateBitrate(int bitrateKbps) => Bitrate = bitrateKbps;
        public void UpdateFrameRate(int frameRate) => FrameRate = frameRate;
        public void RequestKeyframe() { }
        public void Reset() { }
        public EncoderStatistics GetStatistics() => new();
        public EncoderCapabilities GetCapabilities() => new();
        public void Dispose() { }
    }
}
