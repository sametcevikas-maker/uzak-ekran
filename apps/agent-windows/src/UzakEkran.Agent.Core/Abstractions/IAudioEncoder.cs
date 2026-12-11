using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform audio encoder abstraction.
/// Implementations: Opus (libopus), AAC (MediaFoundation/FDK-AAC), PCM passthrough.
/// </summary>
public interface IAudioEncoder : IDisposable
{
    /// <summary>
    /// Gets the encoder codec name (e.g., "opus", "aac", "pcm").
    /// </summary>
    string CodecName { get; }

    /// <summary>
    /// Gets whether this encoder uses hardware acceleration.
    /// </summary>
    bool IsHardwareAccelerated { get; }

    /// <summary>
    /// Gets the supported input sample rates.
    /// </summary>
    IReadOnlyList<int> SupportedSampleRates { get; }

    /// <summary>
    /// Gets the supported channel counts.
    /// </summary>
    IReadOnlyList<int> SupportedChannels { get; }

    /// <summary>
    /// Gets the supported input sample formats.
    /// </summary>
    IReadOnlyList<AudioSampleFormat> SupportedInputFormats { get; }

    /// <summary>
    /// Gets the encoder capabilities.
    /// </summary>
    AudioEncoderCapabilities GetCapabilities();

    /// <summary>
    /// Initializes the encoder with the specified parameters.
    /// </summary>
    /// <param name="sampleRate">Input sample rate in Hz.</param>
    /// <param name="channels">Number of input channels.</param>
    /// <param name="bitrateKbps">Target bitrate in kbps.</param>
    /// <param name="frameSizeMs">Frame size in milliseconds (typically 20ms for Opus).</param>
    /// <param name="complexity">Encoding complexity (0-10 for Opus).</param>
    /// <returns>True if initialization succeeded.</returns>
    bool Initialize(int sampleRate, int channels, int bitrateKbps, int frameSizeMs = 20, int complexity = 10);

    /// <summary>
    /// Encodes an audio frame.
    /// </summary>
    /// <param name="frame">Input audio frame.</param>
    /// <returns>Encoded audio frame, or null if encoding failed.</returns>
    EncodedAudioFrame? EncodeFrame(AudioFrame frame);

    /// <summary>
    /// Encodes audio samples directly from a float array.
    /// </summary>
    /// <param name="samples">Interleaved float samples (-1.0 to 1.0).</param>
    /// <param name="sampleCount">Number of samples per channel.</param>
    /// <returns>Encoded audio frame, or null if encoding failed.</returns>
    EncodedAudioFrame? EncodeSamples(float[] samples, int sampleCount);

    /// <summary>
    /// Resets the encoder state (useful after errors or stream restart).
    /// </summary>
    void Reset();

    /// <summary>
    /// Updates the target bitrate.
    /// </summary>
    void UpdateBitrate(int bitrateKbps);

    /// <summary>
    /// Updates the frame size.
    /// </summary>
    void UpdateFrameSize(int frameSizeMs);

    /// <summary>
    /// Requests a keyframe (not typically used for audio, but may be used for stream restart).
    /// </summary>
    void RequestKeyframe();

    /// <summary>
    /// Gets encoder statistics.
    /// </summary>
    AudioEncoderStatistics GetStatistics();
}

/// <summary>
/// Audio encoder capabilities.
/// </summary>
public class AudioEncoderCapabilities
{
    /// <summary>
    /// Minimum supported bitrate in kbps.
    /// </summary>
    public int MinBitrateKbps { get; set; } = 6;

    /// <summary>
    /// Maximum supported bitrate in kbps.
    /// </summary>
    public int MaxBitrateKbps { get; set; } = 510;

    /// <summary>
    /// Supports variable bitrate (VBR).
    /// </summary>
    public bool SupportsVbr { get; set; } = true;

    /// <summary>
    /// Supports constant bitrate (CBR).
    /// </summary>
    public bool SupportsCbr { get; set; } = true;

    /// <summary>
    /// Supports forward error correction (FEC).
    /// </summary>
    public bool SupportsFec { get; set; }

    /// <summary>
    /// Supports discontinuous transmission (DTX).
    /// </summary>
    public bool SupportsDtx { get; set; }

    /// <summary>
    /// Supports in-band forward error correction.
    /// </summary>
    public bool SupportsInbandFec { get; set; }

    /// <summary>
    /// Maximum frame size in milliseconds.
    /// </summary>
    public int MaxFrameSizeMs { get; set; } = 60;

    /// <summary>
    /// Minimum frame size in milliseconds.
    /// </summary>
    public int MinFrameSizeMs { get; set; } = 2_5;
}

/// <summary>
/// Audio encoder statistics.
/// </summary>
public class AudioEncoderStatistics
{
    /// <summary>
    /// Total frames encoded.
    /// </summary>
    public long FramesEncoded { get; set; }

    /// <summary>
    /// Total bytes encoded.
    /// </summary>
    public long TotalBytesEncoded { get; set; }

    /// <summary>
    /// Average bitrate in kbps.
    /// </summary>
    public double AverageBitrateKbps { get; set; }

    /// <summary>
    /// Average encoding latency in milliseconds.
    /// </summary>
    public double AverageEncodingLatencyMs { get; set; }

    /// <summary>
    /// Frames that failed to encode.
    /// </summary>
    public long EncodeErrors { get; set; }

    /// <summary>
    /// Current bitrate in kbps.
    /// </summary>
    public int CurrentBitrateKbps { get; set; }
}