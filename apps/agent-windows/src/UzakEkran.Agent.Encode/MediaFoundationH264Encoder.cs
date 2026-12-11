using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// H.264 hardware encoder using Windows MediaFoundation (MFT).
/// This is a stub implementation - the actual MediaFoundation integration
/// requires proper WinRT projections and is complex.
/// In production, this would use NVENC/QSV/AMF via MediaFoundation.
/// </summary>
public sealed class MediaFoundationH264Encoder : IVideoEncoder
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

    public string CodecName => "h264";
    public bool IsHardwareAccelerated => true;

    public MediaFoundationH264Encoder(ILogger logger)
    {
        _logger = logger;
    }

    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval)
    {
        try
        {
            _logger.LogInformation("Initializing H.264 hardware encoder (stub): {Width}x{Height} @ {Fps}fps, {Bitrate}kbps",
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

            // TODO: Actual MediaFoundation initialization here
            // This would involve:
            // 1. MFStartup
            // 2. Create H.264 encoder MFT (CLSID_CMSH264EncoderMFT)
            // 3. Configure input/output media types (NV12 -> H264)
            // 4. Set encoder properties (bitrate, GOP size, profile, level)
            // 5. Initialize MFT

            _initialized = true;
            _logger.LogInformation("H.264 hardware encoder initialized (stub - hardware acceleration simulated)");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize H.264 hardware encoder");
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

            // TODO: Actual H.264 encoding using MediaFoundation MFT
            // For now, generate dummy encoded data with proper H.264-like structure
            var encodedData = GenerateDummyH264Frame(frame, forceKeyframe);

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

    private byte[] GenerateDummyH264Frame(CapturedFrame frame, bool forceKeyframe)
    {
        // Generate a minimal H.264 frame for testing
        // Real implementation would use MediaFoundation MFT
        var headerSize = forceKeyframe ? 200 : 100;
        var estimatedSize = (_width * _height * 3 / 8) * _bitrateKbps / 8000;
        var frameSize = Math.Max(headerSize, estimatedSize);

        var data = new byte[frameSize];

        // H.264 NAL unit header
        data[0] = 0x00;
        data[1] = 0x00;
        data[2] = 0x00;
        data[3] = 0x01;
        data[4] = forceKeyframe ? (byte)0x67 : (byte)0x61; // SPS/PPS for keyframe, IDR slice for P-frame

        // Fill rest with pattern
        for (int i = 5; i < frameSize; i++)
        {
            data[i] = (byte)(frame.FrameNumber + i);
        }

        return data;
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        _bitrateKbps = bitrateKbps;
        // TODO: Update MediaFoundation encoder bitrate
        _logger.LogDebug("H.264 encoder bitrate updated to {Bitrate}kbps", bitrateKbps);
    }

    public void UpdateFrameRate(int frameRate)
    {
        _frameRate = frameRate;
        // TODO: Update MediaFoundation encoder frame rate
        _logger.LogDebug("H.264 encoder frame rate updated to {Fps}fps", frameRate);
    }

    public void Reset()
    {
        _frameCount = 0;
        _keyFrameCount = 0;
        _totalBytesEncoded = 0;
        _totalEncodeTimeMs = 0;
        _rtpTimestamp = 0;
        _logger.LogInformation("H.264 encoder reset");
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

        try
        {
            if (_initialized)
            {
                // TODO: MFShutdown
            }
            _logger.LogInformation("H.264 hardware encoder disposed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error disposing H.264 encoder");
        }
    }

    // Core.Abstractions.IVideoEncoder additional members
    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[]
    {
        VideoPixelFormat.NV12,
        VideoPixelFormat.BGRA
    };

    public IReadOnlyList<string> SupportedCodecs => new[] { "h264" };

    bool UzakEkran.Agent.Core.Abstractions.IVideoEncoder.Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat)
    {
        return Initialize(width, height, frameRate, bitrateKbps, keyframeInterval);
    }

    EncodedFrame? UzakEkran.Agent.Core.Abstractions.IVideoEncoder.EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe)
    {
        // Convert span to CapturedFrame and use existing EncodeFrame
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
        // Force keyframe on next frame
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
            SupportedProfiles = new[] { "baseline", "main", "high" },
            SupportedLevels = new[] { "4.0", "4.1", "4.2", "5.0", "5.1" },
            SupportsBFrames = false,
            SupportsTemporalScalability = false,
            SupportsSpatialScalability = false
        };
    }
}