using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Concentus.Structs;
using Concentus.Enums;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Opus audio encoder using Concentus (pure C# Opus implementation).
/// Provides low-latency, high-quality audio encoding for real-time communication.
/// </summary>
public sealed class OpusAudioEncoder : IAudioEncoder, IDisposable
{
    private readonly ILogger<OpusAudioEncoder> _logger;
    private readonly object _lock = new();

    private OpusEncoder? _encoder;
    private bool _initialized = false;
    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _bitrateKbps = 64;
    private int _frameSizeMs = 20;
    private int _frameSize; // samples per channel per frame
    private int _complexity = 10;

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
    public IReadOnlyList<AudioSampleFormat> SupportedInputFormats => new[] { AudioSampleFormat.Float32, AudioSampleFormat.Int16 };

    public OpusAudioEncoder(ILogger<OpusAudioEncoder> logger)
    {
        _logger = logger;
    }

    public bool Initialize(int sampleRate, int channels, int bitrateKbps, int frameSizeMs = 20, int complexity = 10)
    {
        lock (_lock)
        {
            try
            {
                // Validate parameters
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

                if (frameSizeMs != 2_5 && frameSizeMs != 5 && frameSizeMs != 10 && frameSizeMs != 20 && frameSizeMs != 40 && frameSizeMs != 60)
                {
                    _logger.LogError("Invalid frame size: {FrameSize} ms. Must be 2.5, 5, 10, 20, 40, or 60 ms", frameSizeMs);
                    return false;
                }

                if (complexity < 0 || complexity > 10)
                {
                    _logger.LogError("Complexity out of range: {Complexity}. Range: 0-10", complexity);
                    return false;
                }

                // Create new encoder using static Create method
                _encoder = OpusEncoder.Create(sampleRate, channels, OpusApplication.OPUS_APPLICATION_VOIP);

                if (_encoder == null)
                {
                    _logger.LogError("Failed to create Opus encoder");
                    return false;
                }

                // Configure encoder via properties
                _encoder.Bitrate = bitrateKbps * 1000;
                _encoder.Complexity = complexity;
                _encoder.ForceChannels = channels == 1 ? 1 : 2; // 1 = mono, 2 = stereo
                _encoder.UseInbandFEC = true;
                _encoder.UseDTX = false;
                _encoder.UseVBR = true;
                _encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
                _encoder.LSBDepth = 16;
                _encoder.MaxBandwidth = OpusBandwidth.OPUS_BANDWIDTH_FULLBAND;

                // Configure encoder fields
                _sampleRate = sampleRate;
                _channels = channels;
                _bitrateKbps = bitrateKbps;
                _frameSizeMs = frameSizeMs;
                _frameSize = sampleRate * frameSizeMs / 1000;
                _complexity = complexity;

                // Verify frame size
                if (_frameSize != sampleRate * frameSizeMs / 1000)
                {
                    _logger.LogWarning("Frame size mismatch: expected {Expected}, got {Actual}", _frameSize, sampleRate * frameSizeMs / 1000);
                    _frameSize = sampleRate * frameSizeMs / 1000;
                }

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
                return false;
            }
        }
    }

    public EncodedAudioFrame? EncodeFrame(AudioFrame frame)
    {
        if (!_initialized || _encoder == null || frame.Samples == null)
            return null;

        if (frame.SampleCount != _frameSize || frame.Channels != _channels || frame.SampleRate != _sampleRate)
        {
            _logger.LogWarning("Frame parameters mismatch: expected {Expected}Hz {Channels}ch {FrameSize}samples, got {Rate}Hz {Ch}ch {Count}samples",
                _sampleRate, _channels, _frameSize, frame.SampleRate, frame.Channels, frame.SampleCount);
            return null;
        }

        lock (_lock)
        {
            if (!_initialized || _encoder == null)
                return null;

            try
            {
                _encodeTimer.Restart();

                // Allocate output buffer (max Opus packet size is ~1275 bytes per channel)
                int maxPacketSize = 4000;
                var outputBuffer = new byte[maxPacketSize];

                // Convert float samples to short (PCM 16-bit) for Concentus
                // Concentus expects 16-bit PCM input
                var pcmBuffer = new short[frame.Samples.Length];
                for (int i = 0; i < frame.Samples.Length; i++)
                {
                    float sample = frame.Samples[i];
                    sample = Math.Clamp(sample, -1.0f, 1.0f);
                    pcmBuffer[i] = (short)(sample * 32767f);
                }

                int encodedBytes = _encoder.Encode(pcmBuffer, 0, _frameSize, outputBuffer, 0, maxPacketSize);

                _encodeTimer.Stop();

                if (encodedBytes < 0)
                {
                    _encodeErrors++;
                    _logger.LogError("Opus encoding failed with code: {Error}", encodedBytes);
                    return null;
                }

                // Copy encoded data
                var encodedData = new byte[encodedBytes];
                Array.Copy(outputBuffer, encodedData, encodedBytes);

                _framesEncoded++;
                _totalBytesEncoded += encodedBytes;
                _totalEncodingTimeMs += _encodeTimer.Elapsed.TotalMilliseconds;

                return new EncodedAudioFrame
                {
                    Data = encodedData,
                    IsKeyFrame = false, // Opus doesn't really have keyframes in the same way
                    Timestamp = frame.Timestamp,
                    FrameNumber = frame.FrameNumber,
                    DurationMs = frame.DurationMs,
                    RtpTimestamp = 0, // Set by caller
                    RtpDuration = (uint)(_frameSize * 48000 / _sampleRate) // 48000 Hz RTP clock for Opus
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

    public EncodedAudioFrame? EncodeSamples(float[] samples, int sampleCount)
    {
        if (!_initialized || _encoder == null || samples == null)
            return null;

        if (sampleCount != _frameSize * _channels)
        {
            _logger.LogWarning("Sample count mismatch: expected {Expected}, got {Actual}", _frameSize * _channels, sampleCount);
            return null;
        }

        lock (_lock)
        {
            if (!_initialized || _encoder == null)
                return null;

            try
            {
                _encodeTimer.Restart();

                int maxPacketSize = 4000;
                var outputBuffer = new byte[maxPacketSize];

                // Convert float samples to short (PCM 16-bit) for Concentus
                var pcmBuffer = new short[_frameSize * _channels];
                for (int i = 0; i < _frameSize * _channels; i++)
                {
                    float sample = samples[i];
                    sample = Math.Clamp(sample, -1.0f, 1.0f);
                    pcmBuffer[i] = (short)(sample * 32767f);
                }

                int encodedBytes = _encoder.Encode(pcmBuffer, 0, _frameSize, outputBuffer, 0, maxPacketSize);

                _encodeTimer.Stop();

                if (encodedBytes < 0)
                {
                    _encodeErrors++;
                    _logger.LogError("Opus encoding failed with code: {Error}", encodedBytes);
                    return null;
                }

                var encodedData = new byte[encodedBytes];
                Array.Copy(outputBuffer, encodedData, encodedBytes);

                _framesEncoded++;
                _totalBytesEncoded += encodedBytes;
                _totalEncodingTimeMs += _encodeTimer.Elapsed.TotalMilliseconds;

                return new EncodedAudioFrame
                {
                    Data = encodedData,
                    IsKeyFrame = false,
                    Timestamp = DateTime.UtcNow,
                    FrameNumber = _framesEncoded,
                    DurationMs = _frameSizeMs,
                    RtpTimestamp = 0,
                    RtpDuration = (uint)(_frameSize * 48000 / _sampleRate)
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
        if (frameSizeMs != 2_5 && frameSizeMs != 5 && frameSizeMs != 10 && frameSizeMs != 20 && frameSizeMs != 40 && frameSizeMs != 60)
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
            MinFrameSizeMs = 2_5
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
            _encoder = null;
            _initialized = false;
            _logger.LogInformation("Opus encoder disposed");
        }
    }
}