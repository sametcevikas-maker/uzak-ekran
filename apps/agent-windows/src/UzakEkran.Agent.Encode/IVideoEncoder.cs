using System;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Video encoder interface supporting hardware and software encoding.
/// </summary>
public interface IVideoEncoder : IDisposable
{
    /// <summary>
    /// Gets the codec name (h264, vp8, vp9, av1).
    /// </summary>
    string CodecName { get; }

    /// <summary>
    /// Gets whether hardware acceleration is being used.
    /// </summary>
    bool IsHardwareAccelerated { get; }

    /// <summary>
    /// Initializes the encoder with the specified parameters.
    /// </summary>
    /// <param name="width">Frame width.</param>
    /// <param name="height">Frame height.</param>
    /// <param name="frameRate">Target frame rate.</param>
    /// <param name="bitrateKbps">Target bitrate in kbps.</param>
    /// <param name="keyframeInterval">Keyframe interval in frames.</param>
    /// <returns>True if initialization succeeded.</returns>
    bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval);

    /// <summary>
    /// Encodes a frame to the specified codec.
    /// </summary>
    /// <param name="frame">The captured frame to encode.</param>
    /// <param name="forceKeyframe">Whether to force a keyframe.</param>
    /// <returns>Encoded frame data, or null if encoding failed.</returns>
    EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false);

    /// <summary>
    /// Updates the target bitrate (for adaptive bitrate).
    /// </summary>
    /// <param name="bitrateKbps">New target bitrate in kbps.</param>
    void UpdateBitrate(int bitrateKbps);

    /// <summary>
    /// Updates the target frame rate.
    /// </summary>
    /// <param name="frameRate">New target frame rate.</param>
    void UpdateFrameRate(int frameRate);

    /// <summary>
    /// Resets the encoder state.
    /// </summary>
    void Reset();

    /// <summary>
    /// Gets encoder statistics.
    /// </summary>
    EncoderStatistics GetStatistics();
}

/// <summary>
/// Represents an encoded video frame.
/// </summary>
public class EncodedFrame : IDisposable
{
    /// <summary>
    /// Gets or sets the encoded frame data.
    /// </summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Gets or sets whether this is a keyframe (I-frame).
    /// </summary>
    public bool IsKeyFrame { get; set; }

    /// <summary>
    /// Gets or sets the frame timestamp.
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Gets or sets the frame number.
    /// </summary>
    public long FrameNumber { get; set; }

    /// <summary>
    /// Gets or sets the presentation timestamp (in 90kHz clock for RTP).
    /// </summary>
    public uint RtpTimestamp { get; set; }

    /// <summary>
    /// Disposes the encoded frame resources.
    /// </summary>
    public void Dispose()
    {
        // Data will be GC'd
    }
}

/// <summary>
/// Encoder statistics for monitoring.
/// </summary>
public class EncoderStatistics
{
    /// <summary>
    /// Total frames encoded.
    /// </summary>
    public long FramesEncoded { get; set; }

    /// <summary>
    /// Total keyframes encoded.
    /// </summary>
    public long KeyFramesEncoded { get; set; }

    /// <summary>
    /// Average encode time in milliseconds.
    /// </summary>
    public double AverageEncodeTimeMs { get; set; }

    /// <summary>
    /// Current bitrate in kbps.
    /// </summary>
    public int CurrentBitrateKbps { get; set; }

    /// <summary>
    /// Current frame rate.
    /// </summary>
    public int CurrentFrameRate { get; set; }

    /// <summary>
    /// Total bytes encoded.
    /// </summary>
    public long TotalBytesEncoded { get; set; }

    /// <summary>
    /// Average frame size in bytes.
    /// </summary>
    public int AverageFrameSizeBytes { get; set; }

    /// <summary>
    /// Encoder utilization percentage (0-100).
    /// </summary>
    public double UtilizationPercent { get; set; }
}

/// <summary>
/// Video encoder factory for creating codec-specific encoders.
/// </summary>
public static class VideoEncoderFactory
{
    /// <summary>
    /// Creates a hardware-accelerated H.264 encoder using MediaFoundation.
    /// </summary>
    public static IVideoEncoder CreateH264HardwareEncoder(ILogger logger)
    {
        return new MediaFoundationH264Encoder(logger);
    }

    /// <summary>
    /// Creates a software VP8 encoder (fallback).
    /// </summary>
    public static IVideoEncoder CreateVp8SoftwareEncoder(ILogger logger)
    {
        return new SoftwareVp8Encoder(logger);
    }

    /// <summary>
    /// Creates the best available encoder for the given codec preference.
    /// </summary>
    public static IVideoEncoder CreateBestEncoder(string preferredCodec, bool preferHardware, ILogger logger)
    {
        if (preferHardware && (preferredCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) ||
                               preferredCodec.Equals("h.264", StringComparison.OrdinalIgnoreCase)))
        {
            var encoder = new MediaFoundationH264Encoder(logger);
            if (encoder.IsHardwareAccelerated)
            {
                return encoder;
            }
            logger.LogWarning("Hardware H.264 encoder not available, falling back to software");
        }

        // Fallback to software VP8
        return new SoftwareVp8Encoder(logger);
    }
}