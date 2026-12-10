using System;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform video encoder abstraction.
/// Implementations: Windows (MediaFoundation), Linux (VA-API/NVENC), macOS (VideoToolbox).
/// </summary>
public interface IVideoEncoder : IDisposable
{
    /// <summary>
    /// Gets the codec name (h264, h265, vp8, vp9, av1).
    /// </summary>
    string CodecName { get; }

    /// <summary>
    /// Gets whether hardware acceleration is being used.
    /// </summary>
    bool IsHardwareAccelerated { get; }

    /// <summary>
    /// Gets the supported pixel formats for input.
    /// </summary>
    IReadOnlyList<VideoPixelFormat> SupportedInputFormats { get; }

    /// <summary>
    /// Gets the supported output codecs.
    /// </summary>
    IReadOnlyList<string> SupportedCodecs { get; }

    /// <summary>
    /// Initializes the encoder with the specified parameters.
    /// </summary>
    /// <param name="width">Frame width.</param>
    /// <param name="height">Frame height.</param>
    /// <param name="frameRate">Target frame rate.</param>
    /// <param name="bitrateKbps">Target bitrate in kbps.</param>
    /// <param name="keyframeInterval">Keyframe interval in frames.</param>
    /// <param name="inputFormat">Input pixel format.</param>
    /// <returns>True if initialization succeeded.</returns>
    bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat = VideoPixelFormat.NV12);

    /// <summary>
    /// Encodes a frame to the specified codec.
    /// </summary>
    /// <param name="frameData">Frame pixel data.</param>
    /// <param name="width">Frame width.</param>
    /// <param name="height">Frame height.</param>
    /// <param name="inputFormat">Input pixel format.</param>
    /// <param name="forceKeyframe">Whether to force a keyframe.</param>
    /// <returns>Encoded frame data, or null if encoding failed.</returns>
    EncodedFrame? EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe = false);

    /// <summary>
    /// Encodes a frame from a CapturedFrame.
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
    /// Requests a keyframe on the next encode.
    /// </summary>
    void RequestKeyframe();

    /// <summary>
    /// Resets the encoder state.
    /// </summary>
    void Reset();

    /// <summary>
    /// Gets encoder statistics.
    /// </summary>
    EncoderStatistics GetStatistics();

    /// <summary>
    /// Gets encoder capabilities.
    /// </summary>
    EncoderCapabilities GetCapabilities();
}

/// <summary>
/// Video pixel format enumeration.
/// </summary>
public enum VideoPixelFormat
{
    /// <summary>
    /// Unknown/unspecified format.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// NV12 (YUV 4:2:0 semi-planar).
    /// </summary>
    NV12 = 1,

    /// <summary>
    /// YUV420P (YUV 4:2:0 planar).
    /// </summary>
    YUV420P = 2,

    /// <summary>
    /// BGRA (32-bit).
    /// </summary>
    BGRA = 3,

    /// <summary>
    /// RGBA (32-bit).
    /// </summary>
    RGBA = 4,

    /// <summary>
    /// BGR24 (24-bit).
    /// </summary>
    BGR24 = 5,

    /// <summary>
    /// RGB24 (24-bit).
    /// </summary>
    RGB24 = 6,

    /// <summary>
    /// P010 (10-bit YUV 4:2:0 semi-planar).
    /// </summary>
    P010 = 7
}

/// <summary>
/// Represents an encoded video frame.
/// </summary>
public class EncodedFrame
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
    /// Gets or sets the frame duration in RTP timestamp units.
    /// </summary>
    public uint RtpDuration { get; set; }

    /// <summary>
    /// Gets or sets the NAL unit type (for H.264/H.265).
    /// </summary>
    public byte NalUnitType { get; set; }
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

    /// <summary>
    /// GPU memory usage in bytes (if hardware accelerated).
    /// </summary>
    public long GpuMemoryUsageBytes { get; set; }
}

/// <summary>
/// Encoder capabilities.
/// </summary>
public class EncoderCapabilities
{
    /// <summary>
    /// Maximum supported resolution width.
    /// </summary>
    public int MaxWidth { get; set; }

    /// <summary>
    /// Maximum supported resolution height.
    /// </summary>
    public int MaxHeight { get; set; }

    /// <summary>
    /// Maximum supported frame rate.
    /// </summary>
    public int MaxFrameRate { get; set; }

    /// <summary>
    /// Maximum supported bitrate in kbps.
    /// </summary>
    public int MaxBitrateKbps { get; set; }

    /// <summary>
    /// Supported rate control modes.
    /// </summary>
    public IReadOnlyList<RateControlMode> SupportedRateControlModes { get; set; } = Array.Empty<RateControlMode>();

    /// <summary>
    /// Supported profiles for the codec.
    /// </summary>
    public IReadOnlyList<string> SupportedProfiles { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Supported levels for the codec.
    /// </summary>
    public IReadOnlyList<string> SupportedLevels { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Whether B-frames are supported.
    /// </summary>
    public bool SupportsBFrames { get; set; }

    /// <summary>
    /// Whether temporal scalability (SVC) is supported.
    /// </summary>
    public bool SupportsTemporalScalability { get; set; }

    /// <summary>
    /// Whether spatial scalability is supported.
    /// </summary>
    public bool SupportsSpatialScalability { get; set; }
}

/// <summary>
/// Rate control mode enumeration.
/// </summary>
public enum RateControlMode
{
    /// <summary>
    /// Constant Bitrate.
    /// </summary>
    CBR = 0,

    /// <summary>
    /// Variable Bitrate.
    /// </summary>
    VBR = 1,

    /// <summary>
    /// Constant Quality (CQP).
    /// </summary>
    CQP = 2,

    /// <summary>
    /// Quality-defined Variable Bitrate.
    /// </summary>
    QVBR = 3
}