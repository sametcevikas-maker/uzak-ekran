using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using vpxmd;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Real-time VP8 encoder on libvpx (vpxmd.dll from the SIPSorceryMedia.Encoders package).
/// Takes BGRA frames from the screen capturer, converts them to I420 and returns VP8 frames that
/// SIPSorcery packetizes into RTP for the browser.
/// </summary>
/// <remarks>
/// The libvpx context is created for the size of the frames it gets and is recreated (with a
/// keyframe) when that size changes. Odd dimensions are cropped by one pixel. All members are
/// thread-safe.
/// </remarks>
public sealed class SoftwareVp8Encoder : IVideoEncoder
{
    private const int DefaultFrameRate = 30;
    private const int DefaultBitrateKbps = 2000;
    private const int MinBitrateKbps = 100;
    private const int MaxBitrateKbps = 50000;

    private readonly ILogger _logger;
    private readonly object _sync = new();
    private readonly Func<long> _clockMs;
    private readonly Stopwatch _encodeStopwatch = new();

    private VpxCodecCtx? _context;
    private VpxCodecEncCfg? _config;
    private VpxImage? _image;
    private byte[] _i420 = Array.Empty<byte>();
    private int _encodeWidth;
    private int _encodeHeight;

    private bool _initialized;
    private bool _disposed;
    private bool _nativeFailureLogged;
    private volatile bool _keyframeRequested = true;

    private int _frameRate = DefaultFrameRate;
    private int _bitrateKbps = DefaultBitrateKbps;
    private int _keyframeInterval;
    private long _lastPts = -1;

    private long _frameCount;
    private long _keyFrameCount;
    private long _totalBytesEncoded;
    private double _totalEncodeTimeMs;
    private uint _rtpTimestamp;

    public string CodecName => "vp8";
    public bool IsHardwareAccelerated => false;

    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[]
    {
        VideoPixelFormat.BGRA,
        VideoPixelFormat.YUV420P
    };

    public IReadOnlyList<string> SupportedCodecs => new[] { "vp8" };

    /// <summary>Width the libvpx context is currently configured for (0 before the first frame).</summary>
    public int EncodeWidth { get { lock (_sync) return _encodeWidth; } }

    /// <summary>Height the libvpx context is currently configured for (0 before the first frame).</summary>
    public int EncodeHeight { get { lock (_sync) return _encodeHeight; } }

    /// <summary>
    /// Frames taller than this are scaled down before encoding (0 = encode at the screen's
    /// own size). See <see cref="VideoScaling"/>.
    /// </summary>
    public int MaxEncodeHeight { get; set; }

    private byte[]? _scaled;

    public SoftwareVp8Encoder(ILogger logger) : this(logger, null)
    {
    }

    /// <summary>
    /// <paramref name="clockMs"/> gives the time of each frame in milliseconds (default: the wall
    /// clock). libvpx divides the bitrate over frames by these times, so a test that checks frame
    /// sizes needs even ones whatever the load on the machine.
    /// </summary>
    internal SoftwareVp8Encoder(ILogger logger, Func<long>? clockMs)
    {
        _logger = logger;
        if (clockMs == null)
        {
            var clock = Stopwatch.StartNew();
            clockMs = () => clock.ElapsedMilliseconds;
        }
        _clockMs = clockMs;
    }

    /// <summary>
    /// Stores the encoding parameters and creates the libvpx context for the given size.
    /// Returns false if libvpx cannot be loaded or rejects the configuration.
    /// </summary>
    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval)
    {
        lock (_sync)
        {
            ThrowIfDisposed();

            _frameRate = Math.Clamp(frameRate, 1, 120);
            _bitrateKbps = Math.Clamp(bitrateKbps, MinBitrateKbps, MaxBitrateKbps);
            _keyframeInterval = Math.Max(0, keyframeInterval);
            _initialized = true;
            _keyframeRequested = true;

            _logger.LogInformation("VP8 (libvpx) encoder: {Width}x{Height} @ {Fps}fps, {Bitrate}kbps, keyframe every {Interval} frames",
                width, height, _frameRate, _bitrateKbps, _keyframeInterval == 0 ? "auto" : _keyframeInterval);

            var (encodeWidth, encodeHeight) = VideoScaling.Fit(width, height, MaxEncodeHeight);
            return EnsureContext(encodeWidth, encodeHeight);
        }
    }

    public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
    {
        var pixels = frame.PixelData;
        if (pixels == null || frame.Width < 2 || frame.Height < 2)
        {
            return null;
        }

        if (pixels.LongLength < frame.RequiredBytes)
        {
            _logger.LogWarning("Captured frame buffer is too small: {Actual} < {Required} bytes",
                pixels.LongLength, frame.RequiredBytes);
            return null;
        }

        lock (_sync)
        {
            ThrowIfDisposed();

            if (frame.PixelFormat == VideoPixelFormat.NV12)
            {
                // Scaled and converted on the GPU: only the chroma planes are split for libvpx.
                if ((frame.Width & 1) != 0 || (frame.Height & 1) != 0 || !PrepareForSize(frame.Width, frame.Height))
                {
                    return null;
                }
                I420Converter.Nv12ToI420(pixels, frame.Width, frame.Height, _i420);
                return EncodeI420Locked(forceKeyframe, frame.Timestamp, frame.FrameNumber);
            }

            var (width, height) = VideoScaling.Fit(frame.Width, frame.Height, MaxEncodeHeight);
            if (!PrepareForSize(width, height))
            {
                return null;
            }

            if (width < (frame.Width & ~1) || height < (frame.Height & ~1))
            {
                var scaledSize = width * height * 4;
                if (_scaled == null || _scaled.Length != scaledSize)
                {
                    _scaled = new byte[scaledSize];
                }
                VideoScaling.DownscaleBgra(pixels, frame.Width, frame.Height, frame.Width * 4, _scaled, width, height);
                I420Converter.BgraToI420(_scaled, width, height, width * 4, _i420);
            }
            else
            {
                // Odd sizes are cropped: convert width x height out of the original rows.
                I420Converter.BgraToI420(pixels, width, height, frame.Width * 4, _i420);
            }
            return EncodeI420Locked(forceKeyframe, frame.Timestamp, frame.FrameNumber);
        }
    }

    EncodedFrame? UzakEkran.Agent.Core.Abstractions.IVideoEncoder.EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe)
    {
        switch (inputFormat)
        {
            case VideoPixelFormat.BGRA:
                return EncodeFrame(new CapturedFrame
                {
                    Width = width,
                    Height = height,
                    Timestamp = DateTime.UtcNow,
                    FrameNumber = Interlocked.Read(ref _frameCount) + 1,
                    PixelData = frameData.ToArray()
                }, forceKeyframe);

            case VideoPixelFormat.YUV420P:
                if ((width & 1) != 0 || (height & 1) != 0 || width < 2 || height < 2)
                {
                    _logger.LogWarning("I420 input must have even dimensions, got {Width}x{Height}", width, height);
                    return null;
                }
                if (frameData.Length < I420Converter.GetI420Size(width, height))
                {
                    _logger.LogWarning("I420 input buffer is too small for {Width}x{Height}", width, height);
                    return null;
                }
                lock (_sync)
                {
                    ThrowIfDisposed();
                    if (!PrepareForSize(width, height))
                    {
                        return null;
                    }
                    frameData[..I420Converter.GetI420Size(width, height)].CopyTo(_i420);
                    return EncodeI420Locked(forceKeyframe, DateTime.UtcNow, Interlocked.Read(ref _frameCount) + 1);
                }

            default:
                _logger.LogWarning("VP8 encoder does not accept {Format} input", inputFormat);
                return null;
        }
    }

    bool UzakEkran.Agent.Core.Abstractions.IVideoEncoder.Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat)
    {
        return Initialize(width, height, frameRate, bitrateKbps, keyframeInterval);
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        lock (_sync)
        {
            if (_disposed) return;

            var clamped = Math.Clamp(bitrateKbps, MinBitrateKbps, MaxBitrateKbps);
            if (clamped == _bitrateKbps) return;
            _bitrateKbps = clamped;

            if (_context != null && _config != null)
            {
                _config.RcTargetBitrate = (uint)clamped;
                var result = vpx_encoder.VpxCodecEncConfigSet(_context, _config);
                if (result != VpxCodecErrT.VPX_CODEC_OK)
                {
                    _logger.LogWarning("VP8 bitrate change to {Bitrate}kbps failed: {Error}", clamped, VpxNative.Describe(result));
                    return;
                }
            }

            _logger.LogDebug("VP8 bitrate set to {Bitrate}kbps", clamped);
        }
    }

    public void UpdateFrameRate(int frameRate)
    {
        lock (_sync)
        {
            _frameRate = Math.Clamp(frameRate, 1, 120);
        }
    }

    public void RequestKeyframe()
    {
        _keyframeRequested = true;
    }

    /// <summary>
    /// Releases the libvpx context; the next frame creates a new one and starts with a keyframe.
    /// Statistics are cleared, encoding parameters are kept.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            DestroyContext();
            _frameCount = 0;
            _keyFrameCount = 0;
            _totalBytesEncoded = 0;
            _totalEncodeTimeMs = 0;
            _rtpTimestamp = 0;
            _lastPts = -1;
            _keyframeRequested = true;
        }
    }

    public EncoderStatistics GetStatistics()
    {
        lock (_sync)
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
                UtilizationPercent = Math.Min(100, avgEncodeTime * _frameRate / 10.0)
            };
        }
    }

    public EncoderCapabilities GetCapabilities()
    {
        return new EncoderCapabilities
        {
            MaxWidth = 16383,
            MaxHeight = 16383,
            MaxFrameRate = 120,
            MaxBitrateKbps = MaxBitrateKbps,
            SupportedRateControlModes = new[] { RateControlMode.CBR },
            SupportedProfiles = new[] { "vp8" },
            SupportedLevels = Array.Empty<string>(),
            SupportsBFrames = false,
            SupportsTemporalScalability = false,
            SupportsSpatialScalability = false
        };
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            DestroyContext();
        }
    }

    /// <summary>
    /// Makes sure a context for width x height exists, creating it lazily (also when Initialize
    /// was never called) or recreating it after a resolution change.
    /// </summary>
    private bool PrepareForSize(int width, int height)
    {
        if (!_initialized)
        {
            _initialized = true;
            _logger.LogInformation("VP8 encoder used without Initialize; using {Fps}fps, {Bitrate}kbps", _frameRate, _bitrateKbps);
        }

        if (_context != null && width == _encodeWidth && height == _encodeHeight)
        {
            return true;
        }

        if (_context != null)
        {
            _logger.LogInformation("Screen size changed {OldWidth}x{OldHeight} -> {Width}x{Height}; restarting VP8 encoder",
                _encodeWidth, _encodeHeight, width, height);
        }

        return EnsureContext(width, height);
    }

    private bool EnsureContext(int width, int height)
    {
        if (_context != null && width == _encodeWidth && height == _encodeHeight)
        {
            return true;
        }

        DestroyContext();

        if (width < 2 || height < 2)
        {
            _logger.LogWarning("VP8 encoder cannot encode {Width}x{Height}", width, height);
            return false;
        }

        VpxCodecCtx? context = null;
        VpxCodecEncCfg? config = null;
        try
        {
            config = new VpxCodecEncCfg();
            var iface = vp8cx.VpxCodecVp8Cx();
            var result = vpx_encoder.VpxCodecEncConfigDefault(iface, config, 0);
            if (result != VpxCodecErrT.VPX_CODEC_OK)
            {
                _logger.LogError("libvpx refused the default VP8 configuration: {Error}", VpxNative.Describe(result));
                config.Dispose();
                return false;
            }

            var threads = ThreadsFor(width, height);
            config.GW = (uint)width;
            config.GH = (uint)height;
            using (var timebase = new VpxRational { Num = 1, Den = 1000 })
            {
                config.GTimebase = timebase; // pts in milliseconds
            }
            config.GThreads = (uint)threads;
            config.GPass = VpxEncPass.VPX_RC_ONE_PASS;
            config.GLagInFrames = 0;
            config.GErrorResilient = VpxNative.ErrorResilientDefault;
            config.RcEndUsage = VpxRcMode.VPX_CBR;
            config.RcTargetBitrate = (uint)_bitrateKbps;
            config.RcMinQuantizer = 2;
            config.RcMaxQuantizer = 56;
            config.RcUndershootPct = 100;
            config.RcOvershootPct = 15;
            config.RcBufInitialSz = 500;
            config.RcBufOptimalSz = 600;
            config.RcBufSz = 1000;
            config.RcDropframeThresh = 0;
            config.RcResizeAllowed = 0;
            config.KfMode = VpxKfMode.VPX_KF_AUTO;
            config.KfMinDist = 0;
            config.KfMaxDist = _keyframeInterval > 0 ? (uint)_keyframeInterval : 3000u;

            context = new VpxCodecCtx();
            result = vpx_encoder.VpxCodecEncInitVer(context, iface, config, 0, VpxNative.EncoderAbiVersion);
            if (result != VpxCodecErrT.VPX_CODEC_OK)
            {
                _logger.LogError("libvpx could not start the VP8 encoder for {Width}x{Height}: {Error}",
                    width, height, VpxNative.Describe(result));
                context.Dispose();
                config.Dispose();
                return false;
            }

            // Real-time screen content, the way WebRTC configures libvpx for screen sharing.
            var cpuUsed = (long)width * height >= 1920 * 1080 ? -8 : -6;
            SetControl(context, Vp8eEncControlId.VP8E_SET_CPUUSED, cpuUsed);
            SetControl(context, Vp8eEncControlId.VP8E_SET_SCREEN_CONTENT_MODE, 1);
            SetControl(context, Vp8eEncControlId.VP8E_SET_STATIC_THRESHOLD, 1);
            SetControl(context, Vp8eEncControlId.VP8E_SET_NOISE_SENSITIVITY, 0);
            SetControl(context, Vp8eEncControlId.VP8E_SET_MAX_INTRA_BITRATE_PCT, Math.Max(300, 600 / 2 * _frameRate / 10));

            _context = context;
            _config = config;
            _image = new VpxImage();
            _i420 = new byte[I420Converter.GetI420Size(width, height)];
            _encodeWidth = width;
            _encodeHeight = height;
            _keyframeRequested = true;

            _logger.LogInformation("VP8 encoder ready: {Width}x{Height}, {Threads} threads, cpu-used {CpuUsed}, {Bitrate}kbps CBR",
                width, height, threads, cpuUsed, _bitrateKbps);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (!_nativeFailureLogged)
            {
                _nativeFailureLogged = true;
                _logger.LogError(ex, "libvpx (vpxmd.dll) could not be loaded; no video can be sent");
            }
            context?.Dispose();
            config?.Dispose();
            return false;
        }
    }

    private unsafe EncodedFrame? EncodeI420Locked(bool forceKeyframe, DateTime timestamp, long frameNumber)
    {
        var context = _context!;
        var image = _image!;

        var keyframe = forceKeyframe || _keyframeRequested;
        _keyframeRequested = false;

        var duration = (uint)Math.Max(1, 1000 / _frameRate);
        var pts = Math.Max(_clockMs(), _lastPts + 1);
        _lastPts = pts;

        _encodeStopwatch.Restart();

        byte[]? output = null;
        var outputIsKey = false;
        fixed (byte* planes = _i420)
        {
            VpxImage.VpxImgWrap(image, VpxImgFmt.VPX_IMG_FMT_I420, (uint)_encodeWidth, (uint)_encodeHeight, 1, planes);

            var result = vpx_encoder.VpxCodecEncode(context, image, pts, duration,
                keyframe ? VpxNative.FlagForceKeyFrame : 0, VpxNative.DeadlineRealtime);
            if (result != VpxCodecErrT.VPX_CODEC_OK)
            {
                _logger.LogWarning("VP8 encode failed on frame {FrameNumber}: {Error}", frameNumber, VpxNative.Describe(result));
                _keyframeRequested = true;
                return null;
            }

            var iterator = IntPtr.Zero;
            while (VpxNative.TryGetFramePacket(context, ref iterator, out var packet, out var isKey))
            {
                // With lag 0 there is one frame packet per input frame.
                output = packet;
                outputIsKey = isKey;
            }
        }

        _encodeStopwatch.Stop();

        if (output == null || output.Length == 0)
        {
            // Rate control dropped the frame; nothing to send.
            if (keyframe) _keyframeRequested = true;
            return null;
        }

        _frameCount++;
        if (outputIsKey) _keyFrameCount++;
        _totalBytesEncoded += output.Length;
        _totalEncodeTimeMs += _encodeStopwatch.Elapsed.TotalMilliseconds;
        _rtpTimestamp += (uint)Math.Max(1, 90000 / _frameRate);

        return new EncodedFrame
        {
            Data = output,
            IsKeyFrame = outputIsKey,
            Timestamp = timestamp,
            FrameNumber = frameNumber,
            RtpTimestamp = _rtpTimestamp,
            RtpDuration = (uint)Math.Max(1, 90000 / _frameRate)
        };
    }

    private void SetControl(VpxCodecCtx context, Vp8eEncControlId control, int value)
    {
        try
        {
            var result = VpxNative.Control(context, control, value);
            if (result != VpxCodecErrT.VPX_CODEC_OK)
            {
                _logger.LogDebug("libvpx ignored {Control}={Value}: {Error}", control, value, VpxNative.Describe(result));
            }
        }
        catch (EntryPointNotFoundException ex)
        {
            _logger.LogDebug(ex, "libvpx has no control entry point; keeping default for {Control}", control);
        }
    }

    private static int ThreadsFor(int width, int height)
    {
        var cores = Environment.ProcessorCount;
        var pixels = (long)width * height;
        int threads;
        if (pixels >= 1920L * 1080) threads = cores / 2;
        else if (pixels >= 1280L * 720) threads = Math.Min(cores / 2, 4);
        else if (pixels >= 640L * 480) threads = Math.Min(cores / 2, 2);
        else threads = 1;
        return Math.Clamp(threads, 1, 8);
    }

    private void DestroyContext()
    {
        if (_context != null)
        {
            try
            {
                vpx_codec.VpxCodecDestroy(_context);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error releasing the VP8 encoder");
            }
            _context.Dispose();
            _context = null;
        }

        _config?.Dispose();
        _config = null;
        _image?.Dispose();
        _image = null;
        _encodeWidth = 0;
        _encodeHeight = 0;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
