using System;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Placeholder for an H.264 encoder on Windows MediaFoundation (NVENC/QSV/AMF through an MFT).
/// It is NOT implemented: <see cref="Initialize"/> returns false and no frames are produced, so
/// <see cref="VideoEncoderFactory"/> never hands it out and the agent uses <see cref="SoftwareVp8Encoder"/>.
/// </summary>
/// <remarks>
/// An earlier version returned made-up bytes that looked like H.264, so the browser received
/// undecodable video. Implementing this class means: MFStartup, creating the H.264 encoder MFT,
/// NV12 input / H.264 output media types, CODECAPI bitrate and GOP settings, and Annex B output,
/// then setting <see cref="IsAvailable"/> to true.
/// </remarks>
public sealed class MediaFoundationH264Encoder : IVideoEncoder
{
    private readonly ILogger _logger;

    /// <summary>False until a real MediaFoundation implementation exists.</summary>
    public static bool IsAvailable => false;

    public string CodecName => "h264";
    public bool IsHardwareAccelerated => false;

    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => Array.Empty<VideoPixelFormat>();
    public IReadOnlyList<string> SupportedCodecs => new[] { "h264" };

    public MediaFoundationH264Encoder(ILogger logger)
    {
        _logger = logger;
    }

    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval)
    {
        _logger.LogWarning("The MediaFoundation H.264 encoder is not implemented yet; use VP8");
        return false;
    }

    bool UzakEkran.Agent.Core.Abstractions.IVideoEncoder.Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat)
        => Initialize(width, height, frameRate, bitrateKbps, keyframeInterval);

    public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false) => null;

    EncodedFrame? UzakEkran.Agent.Core.Abstractions.IVideoEncoder.EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe)
        => null;

    public void UpdateBitrate(int bitrateKbps) { }

    public void UpdateFrameRate(int frameRate) { }

    public void RequestKeyframe() { }

    public void Reset() { }

    public EncoderStatistics GetStatistics() => new();

    public EncoderCapabilities GetCapabilities() => new()
    {
        SupportedRateControlModes = Array.Empty<RateControlMode>(),
        SupportedProfiles = Array.Empty<string>(),
        SupportedLevels = Array.Empty<string>()
    };

    public void Dispose() { }
}
