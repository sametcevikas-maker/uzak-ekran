using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Concentus;
using Concentus.Enums;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Opus audio encoder using Concentus 2.x (managed Opus; a native libopus is used when the
/// platform has one). Encodes the remote PC's sound for the WebRTC audio track.
///
/// Set up for what a remote desktop plays (music, video, notifications) rather than for
/// speech: application AUDIO, signal type left to the encoder. One 20 ms stereo frame at
/// 64 kbps costs about 0.2 ms of one core, so the complexity setting hardly matters for CPU.
/// </summary>
public sealed class OpusAudioEncoder : IAudioEncoder, IDisposable
{
    private static readonly int[] ValidFrameSizesMs = { 5, 10, 20, 40, 60 };

    /// <summary>Largest Opus packet (RFC 6716, 3.4): 1275 bytes per frame.</summary>
    private const int MaxPacketBytes = 1275;

    private readonly ILogger<OpusAudioEncoder> _logger;
    private readonly object _lock = new();

    private IOpusEncoder? _encoder;
    private bool _initialized = false;
    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _bitrateKbps = 64;
    private int _frameSizeMs = 20;
    private int _frameSize; // samples per channel per frame
    private int _complexity = 5;
    private readonly byte[] _packet = new byte[MaxPacketBytes];

    // Statistics
    private long _framesEncoded = 0;
    private long _totalBytesEncoded = 0;
    private double _totalEncodingTimeMs = 0;
    private long _encodeErrors = 0;
    private readonly Stopwatch _encodeTimer = new();

    public string CodecName => "opus";
    public bool IsHardwareAccelerated => false;
    public IReadOnlyList<int> SupportedSampleRates => new[] { 8000, 12000, 16000, 24000, 48000 };
    public IReadOnlyList<int> SupportedChannels => new[] { 1, 2 };
    public IReadOnlyList<AudioSampleFormat> SupportedInputFormats => new[] { AudioSampleFormat.Float32 };

    /// <summary>Samples per channel in one frame, as <see cref="Initialize"/> set it.</summary>
    public int FrameSize => _frameSize;

    public OpusAudioEncoder(ILogger<OpusAudioEncoder> logger)
    {
        _logger = logger;
    }

    public bool Initialize(int sampleRate, int channels, int bitrateKbps, int frameSizeMs = 20, int complexity = 5)
    {
        lock (_lock)
        {
            try
            {
                if (!SupportedSampleRates.Contains(sampleRate))
                {
                    _logger.LogError("Unsupported sample rate: {SampleRate}. Supported: {Rates}",
                        sampleRate, string.Join(", ", SupportedSampleRates));
                    return false;
                }

                if (!SupportedChannels.Contains(channels))
                {
                    _logger.LogError("Unsupported channel count: {Channels}. Supported: {Ch}",
                        channels, string.Join(", ", SupportedChannels));
                    return false;
                }

                if (bitrateKbps < 6 || bitrateKbps > 510)
                {
                    _logger.LogError("Bitrate out of range: {Bitrate} kbps. Range: 6-510 kbps", bitrateKbps);
                    return false;
                }

                if (Array.IndexOf(ValidFrameSizesMs, frameSizeMs) < 0)
                {
                    _logger.LogError("Invalid frame size: {FrameSize} ms. Must be 5, 10, 20, 40 or 60 ms", frameSizeMs);
                    return false;
                }

                if (complexity < 0 || complexity > 10)
                {
                    _logger.LogError("Complexity out of range: {Complexity}. Range: 0-10", complexity);
                    return false;
                }

                (_encoder as IDisposable)?.Dispose();
                _encoder = OpusCodecFactory.CreateEncoder(sampleRate, channels, OpusApplication.OPUS_APPLICATION_AUDIO);
                _encoder.Bitrate = bitrateKbps * 1000;
                _encoder.Complexity = complexity;
                _encoder.UseVBR = true;
                _encoder.UseInbandFEC = true;
                _encoder.UseDTX = false;
                _encoder.MaxBandwidth = OpusBandwidth.OPUS_BANDWIDTH_FULLBAND;

                _sampleRate = sampleRate;
                _channels = channels;
                _bitrateKbps = bitrateKbps;
                _frameSizeMs = frameSizeMs;
                _frameSize = sampleRate * frameSizeMs / 1000;
                _complexity = complexity;

                _initialized = true;
                _framesEncoded = 0;
                _totalBytesEncoded = 0;
                _totalEncodingTimeMs = 0;
                _encodeErrors = 0;

                _logger.LogInformation("Opus encoder initialized: {SampleRate}Hz, {Channels}ch, {Bitrate}kbps, {FrameSize}ms, complexity={Complexity}",
                    sampleRate, channels, bitrateKbps, frameSizeMs, complexity);

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception during Opus encoder initialization");
                _initialized = false;
                return false;
            }
        }
    }

    public EncodedAudioFrame? EncodeFrame(AudioFrame frame)
    {
        if (frame.Samples == null)
            return null;

        if (frame.SampleCount != _frameSize || frame.Channels != _channels || frame.SampleRate != _sampleRate)
        {
            _logger.LogWarning("Frame parameters mismatch: expected {Expected}Hz {Channels}ch {FrameSize}samples, got {Rate}Hz {Ch}ch {Count}samples",
                _sampleRate, _channels, _frameSize, frame.SampleRate, frame.Channels, frame.SampleCount);
            return null;
        }

        var encoded = Encode(frame.Samples);
        if (encoded != null)
        {
            encoded.Timestamp = frame.Timestamp;
            encoded.FrameNumber = frame.FrameNumber;
            encoded.DurationMs = frame.DurationMs;
        }
        return encoded;
    }

    /// <summary>
    /// Encodes one frame of interleaved samples. <paramref name="sampleCount"/> counts all
    /// channels: <see cref="FrameSize"/> × channels.
    /// </summary>
    public EncodedAudioFrame? EncodeSamples(float[] samples, int sampleCount)
    {
        if (samples == null)
            return null;

        if (sampleCount != _frameSize * _channels || samples.Length < sampleCount)
        {
            _logger.LogWarning("Sample count mismatch: expected {Expected}, got {Actual}", _frameSize * _channels, sampleCount);
            return null;
        }

        return Encode(samples);
    }

    private EncodedAudioFrame? Encode(float[] samples)
    {
        lock (_lock)
        {
            if (!_initialized || _encoder == null)
                return null;

            try
            {
                _encodeTimer.Restart();
                int encodedBytes = _encoder.Encode(samples.AsSpan(0, _frameSize * _channels), _frameSize, _packet, _packet.Length);
                _encodeTimer.Stop();

                if (encodedBytes < 0)
                {
                    _encodeErrors++;
                    _logger.LogError("Opus encoding failed with code: {Error}", encodedBytes);
                    return null;
                }

                _framesEncoded++;
                _totalBytesEncoded += encodedBytes;
                _totalEncodingTimeMs += _encodeTimer.Elapsed.TotalMilliseconds;

                return new EncodedAudioFrame
                {
                    Data = _packet.AsSpan(0, encodedBytes).ToArray(),
                    IsKeyFrame = false, // Opus has no keyframes
                    Timestamp = DateTime.UtcNow,
                    FrameNumber = _framesEncoded,
                    DurationMs = _frameSizeMs,
                    RtpTimestamp = 0, // set by the sender
                    RtpDuration = (uint)(_frameSize * 48000 / _sampleRate) // Opus RTP clock is always 48 kHz
                };
            }
            catch (Exception ex)
            {
                _encodeErrors++;
                _logger.LogError(ex, "Exception during Opus encoding");
                return null;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            if (_encoder != null)
            {
                _encoder.ResetState();
                _logger.LogDebug("Opus encoder state reset");
            }
        }
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        if (bitrateKbps < 6 || bitrateKbps > 510)
        {
            _logger.LogWarning("Bitrate out of range: {Bitrate} kbps", bitrateKbps);
            return;
        }

        lock (_lock)
        {
            if (_encoder != null && _initialized)
            {
                _encoder.Bitrate = bitrateKbps * 1000;
                _bitrateKbps = bitrateKbps;
                _logger.LogDebug("Opus bitrate updated to {Bitrate} kbps", bitrateKbps);
            }
        }
    }

    public void UpdateFrameSize(int frameSizeMs)
    {
        if (Array.IndexOf(ValidFrameSizesMs, frameSizeMs) < 0)
        {
            _logger.LogWarning("Invalid frame size: {FrameSize} ms", frameSizeMs);
            return;
        }

        lock (_lock)
        {
            if (_encoder != null && _initialized)
            {
                _frameSizeMs = frameSizeMs;
                _frameSize = _sampleRate * frameSizeMs / 1000;
                _logger.LogDebug("Opus frame size updated to {FrameSize} ms ({Samples} samples)", frameSizeMs, _frameSize);
            }
        }
    }

    public void RequestKeyframe()
    {
        // Opus doesn't have traditional keyframes, but we can reset the encoder state
        // which effectively forces a new stream start
        Reset();
    }

    public AudioEncoderCapabilities GetCapabilities()
    {
        return new AudioEncoderCapabilities
        {
            MinBitrateKbps = 6,
            MaxBitrateKbps = 510,
            SupportsVbr = true,
            SupportsCbr = true,
            SupportsFec = true,
            SupportsDtx = true,
            SupportsInbandFec = true,
            MaxFrameSizeMs = 60,
            MinFrameSizeMs = 5
        };
    }

    public AudioEncoderStatistics GetStatistics()
    {
        lock (_lock)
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
    }

    public void Dispose()
    {
        lock (_lock)
        {
            (_encoder as IDisposable)?.Dispose();
            _encoder = null;
            _initialized = false;
            _logger.LogInformation("Opus encoder disposed");
        }
    }
}
