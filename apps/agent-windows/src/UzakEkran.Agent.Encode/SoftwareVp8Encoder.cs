using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Software VP8 encoder using libvpx (fallback when hardware encoding unavailable).
/// This is a stub implementation - in production, use libvpx via P/Invoke or a managed wrapper.
/// </summary>
public sealed class SoftwareVp8Encoder : IVideoEncoder
{
    private readonly ILogger _logger;
    private bool _disposed;
    private bool _initialized;

    private int _width;
    private int _height;
    private int _frameRate;
    private int _bitrateKbps;
    private int _keyframeInterval;
    private long _frameCount;
    private long _keyFrameCount;
    private long _totalBytesEncoded;
    private double _totalEncodeTimeMs;
    private uint _rtpTimestamp;
    private readonly Stopwatch _encodeStopwatch = new();
    private byte[]? _previousFrameData;

    public string CodecName => "vp8";
    public bool IsHardwareAccelerated => false;

    public SoftwareVp8Encoder(ILogger logger)
    {
        _logger = logger;
    }

    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval)
    {
        try
        {
            _logger.LogInformation("Initializing Software VP8 encoder: {Width}x{Height} @ {Fps}fps, {Bitrate}kbps",
                width, height, frameRate, bitrateKbps);

            _width = width;
            _height = height;
            _frameRate = frameRate;
            _bitrateKbps = bitrateKbps;
            _keyframeInterval = keyframeInterval;
            _frameCount = 0;
            _keyFrameCount = 0;
            _totalBytesEncoded = 0;
            _totalEncodeTimeMs = 0;
            _rtpTimestamp = 0;

            // TODO: Initialize libvpx encoder context here
            // For now, just mark as initialized
            _initialized = true;

            _logger.LogInformation("Software VP8 encoder initialized (stub implementation)");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Software VP8 encoder");
            return false;
        }
    }

    public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
    {
        if (!_initialized || frame.PixelData == null)
            return null;

        try
        {
            _encodeStopwatch.Restart();

            // TODO: Actual VP8 encoding using libvpx
            // For now, generate dummy encoded data for testing
            var encodedData = GenerateDummyVp8Frame(frame, forceKeyframe);

            _encodeStopwatch.Stop();

            var isKeyFrame = forceKeyframe || (_frameCount > 0 && _frameCount % _keyframeInterval == 0);
            if (isKeyFrame) _keyFrameCount++;

            _frameCount++;
            _totalBytesEncoded += encodedData.Length;
            _totalEncodeTimeMs += _encodeStopwatch.Elapsed.TotalMilliseconds;
            _rtpTimestamp += (uint)(90000 / _frameRate);

            var encodedFrame = new EncodedFrame
            {
                Data = encodedData,
                IsKeyFrame = isKeyFrame,
                Timestamp = frame.Timestamp,
                FrameNumber = frame.FrameNumber,
                RtpTimestamp = _rtpTimestamp
            };

            return encodedFrame;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error encoding frame {FrameNumber}", frame.FrameNumber);
            return null;
        }
    }

    private byte[] GenerateDummyVp8Frame(CapturedFrame frame, bool forceKeyframe)
    {
        // Generate a minimal VP8 frame header for testing
        // Real implementation would use libvpx
        var headerSize = forceKeyframe ? 100 : 50; // Keyframe larger than P-frame
        var estimatedSize = (_width * _height * 3 / 8) * _bitrateKbps / 8000; // Rough estimate
        var frameSize = Math.Max(headerSize, estimatedSize);

        var data = new byte[frameSize];

        // VP8 frame header (simplified)
        data[0] = (byte)(forceKeyframe ? 0x00 : 0x01); // Frame type: 0=key, 1=inter
        data[1] = 0x9D; // VP8 signature
        data[2] = 0x01;
        data[3] = 0x2A;

        // Fill rest with pattern
        for (int i = 4; i < frameSize; i++)
        {
            data[i] = (byte)(frame.FrameNumber + i);
        }

        return data;
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        _bitrateKbps = bitrateKbps;
        _logger.LogDebug("Software VP8 bitrate updated to {Bitrate}kbps", bitrateKbps);
    }

    public void UpdateFrameRate(int frameRate)
    {
        _frameRate = frameRate;
        _logger.LogDebug("Software VP8 frame rate updated to {Fps}fps", frameRate);
    }

    public void Reset()
    {
        _frameCount = 0;
        _keyFrameCount = 0;
        _totalBytesEncoded = 0;
        _totalEncodeTimeMs = 0;
        _rtpTimestamp = 0;
        _previousFrameData = null;
        _logger.LogInformation("Software VP8 encoder reset");
    }

    public EncoderStatistics GetStatistics()
    {
        var avgEncodeTime = _frameCount > 0 ? _totalEncodeTimeMs / _frameCount : 0;
        var avgFrameSize = _frameCount > 0 ? (int)(_totalBytesEncoded / _frameCount) : 0;

        return new EncoderStatistics
        {
            FramesEncoded = _frameCount,
            KeyFramesEncoded = _keyFrameCount,
            AverageEncodeTimeMs = avgEncodeTime,
            CurrentBitrateKbps = _bitrateKbps,
            CurrentFrameRate = _frameRate,
            TotalBytesEncoded = _totalBytesEncoded,
            AverageFrameSizeBytes = avgFrameSize,
            UtilizationPercent = Math.Min(100, avgEncodeTime * _frameRate)
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _logger.LogInformation("Software VP8 encoder disposed");
    }

    // Core.Abstractions.IVideoEncoder additional members
    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[]
    {
        VideoPixelFormat.NV12,
        VideoPixelFormat.BGRA,
        VideoPixelFormat.YUV420P
    };

    public IReadOnlyList<string> SupportedCodecs => new[] { "vp8", "vp9" };

    bool UzakEkran.Agent.Core.Abstractions.IVideoEncoder.Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat)
    {
        return Initialize(width, height, frameRate, bitrateKbps, keyframeInterval);
    }

    EncodedFrame? UzakEkran.Agent.Core.Abstractions.IVideoEncoder.EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe)
    {
        var capturedFrame = new CapturedFrame
        {
            Width = width,
            Height = height,
            Timestamp = DateTime.UtcNow,
            FrameNumber = Interlocked.Increment(ref _frameCount),
            PixelData = frameData.ToArray()
        };
        return EncodeFrame(capturedFrame, forceKeyframe);
    }

    public void RequestKeyframe()
    {
        _frameCount = _keyframeInterval;
    }

    public EncoderCapabilities GetCapabilities()
    {
        return new EncoderCapabilities
        {
            MaxWidth = 4096,
            MaxHeight = 4096,
            MaxFrameRate = 60,
            MaxBitrateKbps = 50000,
            SupportedRateControlModes = new[] { RateControlMode.CBR, RateControlMode.VBR },
            SupportedProfiles = new[] { "vp8", "vp9" },
            SupportedLevels = new[] { "1.0", "2.0" },
            SupportsBFrames = false,
            SupportsTemporalScalability = true,
            SupportsSpatialScalability = false
        };
    }
}