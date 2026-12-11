using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Audio encoder factory for creating codec-specific encoders.
/// </summary>
public static class AudioEncoderFactory
{
    /// <summary>
    /// Creates an Opus audio encoder.
    /// </summary>
    public static IAudioEncoder CreateOpusEncoder(ILogger logger)
    {
        return new OpusAudioEncoder((ILogger<OpusAudioEncoder>)logger);
    }

    /// <summary>
    /// Creates a PCM passthrough encoder (no compression).
    /// </summary>
    public static IAudioEncoder CreatePcmEncoder(ILogger logger)
    {
        return new PcmAudioEncoder((ILogger<PcmAudioEncoder>)logger);
    }

    /// <summary>
    /// Creates the best available encoder for the given codec preference.
    /// </summary>
    public static IAudioEncoder CreateBestEncoder(string preferredCodec, bool preferHardware, ILogger logger)
    {
        if (preferredCodec.Equals("opus", StringComparison.OrdinalIgnoreCase))
        {
            return new OpusAudioEncoder((ILogger<OpusAudioEncoder>)logger);
        }

        if (preferredCodec.Equals("pcm", StringComparison.OrdinalIgnoreCase) ||
            preferredCodec.Equals("raw", StringComparison.OrdinalIgnoreCase))
        {
            return new PcmAudioEncoder((ILogger<PcmAudioEncoder>)logger);
        }

        // Default to Opus for best quality/bitrate ratio
        logger.LogInformation("Unknown codec '{Codec}', defaulting to Opus", preferredCodec);
        return new OpusAudioEncoder((ILogger<OpusAudioEncoder>)logger);
    }
}

/// <summary>
/// PCM passthrough audio encoder (no compression).
/// Useful for debugging or when bandwidth is not a concern.
/// </summary>
public sealed class PcmAudioEncoder : IAudioEncoder, IDisposable
{
    private readonly ILogger<PcmAudioEncoder> _logger;
    private bool _initialized = false;
    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _bitrateKbps = 1536; // 48kHz * 16-bit * 2 channels = 1536 kbps
    private int _frameSizeMs = 20;
    private int _frameSize;

    // Statistics
    private long _framesEncoded = 0;
    private long _totalBytesEncoded = 0;
    private double _totalEncodingTimeMs = 0;
    private long _encodeErrors = 0;
    private readonly Stopwatch _encodeTimer = new();

    public string CodecName => "pcm";
    public bool IsHardwareAccelerated => false;
    public IReadOnlyList<int> SupportedSampleRates => new[] { 8000, 16000, 24000, 32000, 44100, 48000 };
    public IReadOnlyList<int> SupportedChannels => new[] { 1, 2, 4, 6, 8 };
    public IReadOnlyList<AudioSampleFormat> SupportedInputFormats => new[] { AudioSampleFormat.Float32, AudioSampleFormat.Int16, AudioSampleFormat.Int24, AudioSampleFormat.Int32 };

    public PcmAudioEncoder(ILogger<PcmAudioEncoder> logger)
    {
        _logger = logger;
    }

    public bool Initialize(int sampleRate, int channels, int bitrateKbps, int frameSizeMs = 20, int complexity = 10)
    {
        if (!SupportedSampleRates.Contains(sampleRate))
        {
            _logger.LogError("Unsupported sample rate: {SampleRate}", sampleRate);
            return false;
        }

        if (!SupportedChannels.Contains(channels))
        {
            _logger.LogError("Unsupported channel count: {Channels}", channels);
            return false;
        }

        _sampleRate = sampleRate;
        _channels = channels;
        _bitrateKbps = sampleRate * 16 * channels / 1000; // 16-bit PCM
        _frameSizeMs = frameSizeMs;
        _frameSize = sampleRate * frameSizeMs / 1000;
        _initialized = true;

        _framesEncoded = 0;
        _totalBytesEncoded = 0;
        _totalEncodingTimeMs = 0;
        _encodeErrors = 0;

        _logger.LogInformation("PCM encoder initialized: {SampleRate}Hz, {Channels}ch, {Bitrate}kbps, {FrameSize}ms",
            sampleRate, channels, _bitrateKbps, frameSizeMs);

        return true;
    }

    public EncodedAudioFrame? EncodeFrame(AudioFrame frame)
    {
        if (!_initialized || frame.Samples == null)
            return null;

        if (frame.SampleCount != _frameSize || frame.Channels != _channels || frame.SampleRate != _sampleRate)
        {
            _logger.LogWarning("Frame parameters mismatch");
            return null;
        }

        _encodeTimer.Restart();

        try
        {
            // Convert float to 16-bit PCM
            var pcmData = new byte[frame.Samples.Length * 2];
            for (int i = 0; i < frame.Samples.Length; i++)
            {
                float sample = Math.Clamp(frame.Samples[i], -1.0f, 1.0f);
                short pcm = (short)(sample * 32767f);
                pcmData[i * 2] = (byte)(pcm & 0xFF);
                pcmData[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
            }

            _encodeTimer.Stop();

            _framesEncoded++;
            _totalBytesEncoded += pcmData.Length;
            _totalEncodingTimeMs += _encodeTimer.Elapsed.TotalMilliseconds;

            return new EncodedAudioFrame
            {
                Data = pcmData,
                IsKeyFrame = true, // Every PCM frame is a "keyframe"
                Timestamp = frame.Timestamp,
                FrameNumber = frame.FrameNumber,
                DurationMs = frame.DurationMs,
                RtpTimestamp = 0,
                RtpDuration = (uint)(_frameSize * _sampleRate / _sampleRate)
            };
        }
        catch (Exception ex)
        {
            _encodeErrors++;
            _logger.LogError(ex, "Exception during PCM encoding");
            return null;
        }
    }

    public EncodedAudioFrame? EncodeSamples(float[] samples, int sampleCount)
    {
        if (!_initialized || samples == null)
            return null;

        if (sampleCount != _frameSize * _channels)
        {
            _logger.LogWarning("Sample count mismatch");
            return null;
        }

        _encodeTimer.Restart();

        try
        {
            var pcmData = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                float sample = Math.Clamp(samples[i], -1.0f, 1.0f);
                short pcm = (short)(sample * 32767f);
                pcmData[i * 2] = (byte)(pcm & 0xFF);
                pcmData[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
            }

            _encodeTimer.Stop();

            _framesEncoded++;
            _totalBytesEncoded += pcmData.Length;
            _totalEncodingTimeMs += _encodeTimer.Elapsed.TotalMilliseconds;

            return new EncodedAudioFrame
            {
                Data = pcmData,
                IsKeyFrame = true,
                Timestamp = DateTime.UtcNow,
                FrameNumber = _framesEncoded,
                DurationMs = _frameSizeMs,
                RtpTimestamp = 0,
                RtpDuration = (uint)_frameSize
            };
        }
        catch (Exception ex)
        {
            _encodeErrors++;
            _logger.LogError(ex, "Exception during PCM encoding");
            return null;
        }
    }

    public void Reset()
    {
        // PCM encoder has no state to reset
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        // PCM bitrate is fixed by sample rate and channels
        _logger.LogDebug("PCM encoder bitrate is fixed at {Bitrate} kbps", _bitrateKbps);
    }

    public void UpdateFrameSize(int frameSizeMs)
    {
        _frameSizeMs = frameSizeMs;
        _frameSize = _sampleRate * frameSizeMs / 1000;
        _logger.LogDebug("PCM frame size updated to {FrameSize} ms", frameSizeMs);
    }

    public void RequestKeyframe()
    {
        // Every frame is a keyframe in PCM
    }

    public AudioEncoderCapabilities GetCapabilities()
    {
        return new AudioEncoderCapabilities
        {
            MinBitrateKbps = 64,
            MaxBitrateKbps = 6144,
            SupportsVbr = false,
            SupportsCbr = true,
            SupportsFec = false,
            SupportsDtx = false,
            SupportsInbandFec = false,
            MaxFrameSizeMs = 100,
            MinFrameSizeMs = 5
        };
    }

    public AudioEncoderStatistics GetStatistics()
    {
        double avgBitrate = _framesEncoded > 0
            ? (_totalBytesEncoded * 8.0 / 1000.0) / (_framesEncoded * _frameSizeMs / 1000.0)
            : 0;

        return new AudioEncoderStatistics
        {
            FramesEncoded = _framesEncoded,
            TotalBytesEncoded = _totalBytesEncoded,
            AverageBitrateKbps = avgBitrate,
            AverageEncodingLatencyMs = _framesEncoded > 0 ? _totalEncodingTimeMs / _framesEncoded : 0,
            EncodeErrors = _encodeErrors,
            CurrentBitrateKbps = _bitrateKbps
        };
    }

    public void Dispose()
    {
        _initialized = false;
        _logger.LogInformation("PCM encoder disposed");
    }
}