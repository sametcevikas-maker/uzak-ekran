using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode.MediaFoundation;

namespace UzakEkran.Agent.Encode;

/// <summary>Which Media Foundation H.264 encoders <see cref="MediaFoundationH264Encoder"/> may use.</summary>
public enum H264EncoderSource
{
    /// <summary>Only the GPU's encoder (Intel Quick Sync, AMD AMF, NVIDIA NVENC).</summary>
    HardwareOnly,
    /// <summary>The GPU's encoder, or Microsoft's software encoder when there is none.</summary>
    HardwareOrSoftware,
    /// <summary>Only Microsoft's software encoder (tests, comparisons).</summary>
    SoftwareOnly
}

/// <summary>
/// Real-time H.264 encoder on a Windows Media Foundation encoder MFT, normally the GPU's
/// (Intel Quick Sync on the field PCs). Takes BGRA frames from the screen capturer, converts
/// them to NV12 and returns Annex B access units that SIPSorcery packetizes for the browser
/// (RFC 6184, packetization-mode=1).
/// </summary>
/// <remarks>
/// <para>
/// The MFT is created for the size of the frames it gets and recreated (with a keyframe) when
/// that size changes. Every keyframe carries SPS and PPS. All members are thread-safe.
/// </para>
/// <para>
/// When the MFT keeps failing (driver reset, GPU removed) the encoder marks itself
/// <see cref="Faulted"/>; the agent then offers VP8 to the next panel session.
/// </para>
/// </remarks>
public sealed class MediaFoundationH264Encoder : IVideoEncoderBacklog, IVideoEncoder, IVideoEncoderHealth
{
    private const int MinBitrateKbps = 100;
    private const int MaxBitrateKbps = 50000;
    private const int MaxSessionFailures = 3;
    private const int MaxQueuedFrames = 3;
    private const int FirstOutputWaitMs = 1000;

    private readonly ILogger _logger;
    private readonly H264EncoderSource _source;
    private readonly object _sync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly H264Bitstream.ParameterSetCache _parameterSets = new();
    private readonly Queue<(byte[] Data, bool IsKey)> _queue = new();
    private readonly List<byte[]> _outputs = new();

    private H264MftSession? _session;
    private bool _sessionHasOutput;
    private byte[]? _scaled;
    private bool _mfStarted;
    private bool _mfUnavailable;
    private bool _disposed;
    private volatile bool _faulted;
    private volatile bool _keyframeRequested = true;
    private int _sessionFailures;
    private bool _lastHardware;
    private string? _loggedEncoderName;

    private int _frameRate = 30;
    private int _bitrateKbps = 2000;
    private int _gopFrames = 300;

    private long _frameCount;
    private long _keyFrameCount;
    private long _busyCount;
    private long _totalBytesEncoded;
    private double _totalEncodeTimeMs;

    // Per-phase timings, logged every TimingLogIntervalMs while frames flow (field diagnosis:
    // on a Celeron the CPU-side scaling and NV12 conversion, not the GPU, set the frame rate).
    private const long TimingLogIntervalMs = 10_000;
    private readonly Stopwatch _timingClock = Stopwatch.StartNew();
    private long _timingStartMs;
    private int _timingCalls, _timingOutputs, _timingBusy;
    private double _timingScaleMs, _timingInputWaitMs, _timingConvertMs, _timingSubmitMs, _timingOutputMs, _timingOutputMaxMs;
    private uint _rtpTimestamp;

    public MediaFoundationH264Encoder(ILogger logger, H264EncoderSource source = H264EncoderSource.HardwareOnly)
    {
        _logger = logger;
        _source = source;
    }

    public string CodecName => "h264";

    /// <summary>True when the MFT in use (or the one the probe found) is the GPU's.</summary>
    public bool IsHardwareAccelerated
    {
        get { lock (_sync) return _session?.IsHardware ?? _lastHardware; }
    }

    /// <summary>Friendly name of the MFT in use or found by <see cref="Probe"/>, e.g. "Intel® Quick Sync Video H.264 Encoder MFT".</summary>
    public string? EncoderName { get; private set; }

    /// <inheritdoc />
    public bool Faulted => _faulted;

    /// <summary>
    /// Frames taller than this are scaled down before encoding (0 = encode at the screen's own
    /// size). Must match the size the agent maps remote mouse positions from.
    /// </summary>
    public int MaxEncodeHeight { get; set; }

    /// <summary>Width the MFT is configured for (0 before the first frame).</summary>
    public int EncodeWidth { get { lock (_sync) return _session?.Settings.Width ?? 0; } }

    /// <summary>Height the MFT is configured for (0 before the first frame).</summary>
    public int EncodeHeight { get { lock (_sync) return _session?.Settings.Height ?? 0; } }

    /// <summary>Frames dropped because the encoder did not ask for input in time.</summary>
    public long BusyFrames { get { lock (_sync) return _busyCount; } }

    /// <summary>Presentation time source in 100 ns units; tests replace it to feed frames faster than real time.</summary>
    internal Func<long>? ClockHns { get; set; }

    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => new[] { VideoPixelFormat.BGRA };
    public IReadOnlyList<string> SupportedCodecs => new[] { "h264" };

    /// <summary>
    /// Checks that an encoder MFT exists and really produces H.264: encodes a few frames of a
    /// test picture at 640x360 and looks for an IDR frame with its SPS. Takes up to a second.
    /// </summary>
    /// <param name="description">Which encoder answered and what it produced, or why none did.</param>
    public bool Probe(out string description)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!EnsureStarted(out description))
            {
                return false;
            }

            const int width = 640, height = 360;
            var session = CreateSession(new H264MftSettings(width, height, 30, 1000, 300), out description);
            if (session == null)
            {
                return false;
            }

            try
            {
                var picture = new byte[width * height * 4];
                var outputs = new List<byte[]>();
                var cache = new H264Bitstream.ParameterSetCache();
                for (var i = 0; i < 10; i++)
                {
                    TestPicture(picture, width, height, i);
                    var status = session.Encode(picture, width * 4, i * 333_333L, keyframe: i == 0, FirstOutputWaitMs, outputs);
                    if (status == H264EncodeStatus.Failed)
                    {
                        description = $"{session.Name}: encoding the test picture failed";
                        return false;
                    }

                    foreach (var output in outputs)
                    {
                        var header = session.GetSequenceHeader();
                        if (header != null) cache.Learn(header);
                        var prepared = cache.Prepare(output, out var isKey);
                        if (isKey && prepared != null && cache.Sps != null &&
                            H264Bitstream.TryParseSps(cache.Sps, out var sps))
                        {
                            EncoderName = session.Name;
                            _lastHardware = session.IsHardware;
                            description = $"{session.Name} ({(session.IsHardware ? "hardware" : "software")}" +
                                          $"{(session.IsAsync ? ", async" : string.Empty)}): {sps.Width}x{sps.Height}, profile-level-id {sps.ProfileLevelId}";
                            return true;
                        }
                    }
                    outputs.Clear();
                }

                description = $"{session.Name}: no keyframe with SPS after 10 frames";
                return false;
            }
            finally
            {
                session.Dispose();
            }
        }
    }

    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _frameRate = Math.Clamp(frameRate, 1, 120);
            _bitrateKbps = Math.Clamp(bitrateKbps, MinBitrateKbps, MaxBitrateKbps);
            _gopFrames = keyframeInterval > 0 ? keyframeInterval : _frameRate * 10;
            _keyframeRequested = true;

            if (!EnsureStarted(out var reason))
            {
                _logger.LogWarning("H.264 encoder unavailable: {Reason}", reason);
                return false;
            }

            _logger.LogInformation("H.264 encoder ({Encoder}): {Fps}fps, {Bitrate}kbps, keyframe every {Interval} frames; the MFT starts with the first frame",
                EncoderName ?? _source.ToString(), _frameRate, _bitrateKbps, _gopFrames);
            return !_faulted;
        }
    }

    bool UzakEkran.Agent.Core.Abstractions.IVideoEncoder.Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat)
        => Initialize(width, height, frameRate, bitrateKbps, keyframeInterval);

    public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
    {
        var pixels = frame.PixelData;
        if (pixels == null || frame.Width < 16 || frame.Height < 16)
        {
            return null;
        }
        if (pixels.LongLength < frame.RequiredBytes)
        {
            _logger.LogWarning("Captured frame buffer is too small: {Actual} < {Required} bytes",
                pixels.LongLength, frame.RequiredBytes);
            return null;
        }
        var nv12Input = frame.PixelFormat == VideoPixelFormat.NV12;
        if (nv12Input && ((frame.Width & 1) != 0 || (frame.Height & 1) != 0))
        {
            _logger.LogWarning("NV12 frame has odd dimensions {Width}x{Height}", frame.Width, frame.Height);
            return null;
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_faulted || !EnsureStarted(out _))
            {
                return null;
            }

            // An NV12 frame was already scaled on the GPU (to the same MaxVideoHeight); it is
            // encoded at its own size.
            var (width, height) = nv12Input
                ? (frame.Width, frame.Height)
                : VideoScaling.Fit(frame.Width, frame.Height, MaxEncodeHeight);
            if (!PrepareSession(width, height))
            {
                return null;
            }

            ReadOnlySpan<byte> source = pixels;
            var stride = frame.Width * 4;
            var scaleStart = Stopwatch.GetTimestamp();
            if (!nv12Input && (width < (frame.Width & ~1) || height < (frame.Height & ~1)))
            {
                var scaledSize = width * height * 4;
                if (_scaled == null || _scaled.Length != scaledSize)
                {
                    _scaled = new byte[scaledSize];
                }
                VideoScaling.DownscaleBgra(pixels, frame.Width, frame.Height, stride, _scaled, width, height);
                source = _scaled;
                stride = width * 4;
            }

            var scaleMs = Stopwatch.GetElapsedTime(scaleStart).TotalMilliseconds;
            var keyframe = forceKeyframe || _keyframeRequested;
            var session = _session!;
            _outputs.Clear();
            var started = Stopwatch.GetTimestamp();
            var waitMs = _sessionHasOutput ? Math.Clamp(2000 / _frameRate, 30, 150) : FirstOutputWaitMs;
            var status = session.Encode(source, stride, NowHns(), keyframe, waitMs, _outputs, nv12Input);
            var encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            RecordTimings(session, scaleMs, status, _outputs.Count);

            switch (status)
            {
                case H264EncodeStatus.Failed:
                    SessionFailed("encoding failed");
                    return null;
                case H264EncodeStatus.Busy:
                    // The frame was dropped; a requested keyframe is still owed.
                    _busyCount++;
                    if (keyframe) _keyframeRequested = true;
                    break;
                default:
                    _keyframeRequested = false;
                    break;
            }

            foreach (var output in _outputs)
            {
                if (_parameterSets.Sps == null)
                {
                    var header = session.GetSequenceHeader();
                    if (header != null) _parameterSets.Learn(header);
                }
                var prepared = _parameterSets.Prepare(output, out var isKey);
                if (prepared != null)
                {
                    _queue.Enqueue((prepared, isKey));
                }
            }

            if (_queue.Count > MaxQueuedFrames)
            {
                // The encoder fell behind; dropping frames breaks the reference chain, so start over with a keyframe.
                _logger.LogWarning("H.264 encoder {Name} is {Count} frames behind; dropping them and asking for a keyframe",
                    session.Name, _queue.Count);
                _queue.Clear();
                _keyframeRequested = true;
                return null;
            }

            if (_queue.Count == 0)
            {
                return null;
            }

            _sessionHasOutput = true;
            _sessionFailures = 0;
            _totalEncodeTimeMs += encodeMs;
            return DequeueLocked(frame.Timestamp, frame.FrameNumber);
        }
    }

    /// <summary>
    /// An access unit that came out of the encoder after the one the last
    /// <see cref="EncodeFrame(CapturedFrame, bool)"/> returned (an asynchronous encoder that
    /// answered late hands over two at once). The caller sends these right away: left in the
    /// queue, every later frame would be one frame (70-80 ms at 12 fps) late for good.
    /// </summary>
    public EncodedFrame? TakePending()
    {
        lock (_sync)
        {
            if (_disposed || _queue.Count == 0) return null;
            return DequeueLocked(DateTime.UtcNow, Interlocked.Read(ref _frameCount) + 1);
        }
    }

    private EncodedFrame DequeueLocked(DateTime timestamp, long frameNumber)
    {
        var (data, isKeyFrame) = _queue.Dequeue();
        _frameCount++;
        if (isKeyFrame) _keyFrameCount++;
        _totalBytesEncoded += data.Length;
        _rtpTimestamp += (uint)Math.Max(1, 90000 / _frameRate);

        return new EncodedFrame
        {
            Data = data,
            IsKeyFrame = isKeyFrame,
            Timestamp = timestamp,
            FrameNumber = frameNumber,
            RtpTimestamp = _rtpTimestamp,
            RtpDuration = (uint)Math.Max(1, 90000 / _frameRate)
        };
    }

    private void RecordTimings(H264MftSession session, double scaleMs, H264EncodeStatus status, int outputs)
    {
        var now = _timingClock.ElapsedMilliseconds;
        if (_timingCalls == 0)
        {
            _timingStartMs = now;
        }
        var t = session.LastTimings;
        _timingCalls++;
        _timingOutputs += outputs;
        if (status == H264EncodeStatus.Busy) _timingBusy++;
        _timingScaleMs += scaleMs;
        _timingInputWaitMs += t.InputWaitMs;
        _timingConvertMs += t.ConvertMs;
        _timingSubmitMs += t.SubmitMs;
        _timingOutputMs += t.OutputMs;
        _timingOutputMaxMs = Math.Max(_timingOutputMaxMs, t.OutputMs);

        var elapsed = now - _timingStartMs;
        if (elapsed < TimingLogIntervalMs)
        {
            return;
        }

        double Avg(double total) => total / _timingCalls;
        _logger.LogInformation(
            "H.264 {Seconds:0}s: {Calls} frames in, {Outputs} out, {Busy} busy; avg ms: scale {Scale:0.0}, wait for input {InputWait:0.0}, NV12 {Convert:0.0}, submit {Submit:0.0}, wait for output {Output:0.0} (max {OutputMax:0})",
            elapsed / 1000.0, _timingCalls, _timingOutputs, _timingBusy,
            Avg(_timingScaleMs), Avg(_timingInputWaitMs), Avg(_timingConvertMs), Avg(_timingSubmitMs), Avg(_timingOutputMs), _timingOutputMaxMs);
        _timingCalls = _timingOutputs = _timingBusy = 0;
        _timingScaleMs = _timingInputWaitMs = _timingConvertMs = _timingSubmitMs = _timingOutputMs = _timingOutputMaxMs = 0;
    }

    EncodedFrame? UzakEkran.Agent.Core.Abstractions.IVideoEncoder.EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe)
    {
        if (inputFormat != VideoPixelFormat.BGRA)
        {
            _logger.LogWarning("H.264 encoder does not accept {Format} input", inputFormat);
            return null;
        }
        return EncodeFrame(new CapturedFrame
        {
            Width = width,
            Height = height,
            Timestamp = DateTime.UtcNow,
            FrameNumber = Interlocked.Read(ref _frameCount) + 1,
            PixelData = frameData.ToArray()
        }, forceKeyframe);
    }

    public void UpdateBitrate(int bitrateKbps)
    {
        lock (_sync)
        {
            if (_disposed) return;
            var clamped = Math.Clamp(bitrateKbps, MinBitrateKbps, MaxBitrateKbps);
            if (clamped == _bitrateKbps) return;
            _bitrateKbps = clamped;
            _session?.SetBitrate(clamped);
            _logger.LogDebug("H.264 bitrate set to {Bitrate}kbps", clamped);
        }
    }

    public void UpdateFrameRate(int frameRate)
    {
        lock (_sync)
        {
            // Used for the next MFT; the frame times tell the running one the real rate.
            _frameRate = Math.Clamp(frameRate, 1, 120);
        }
    }

    public void RequestKeyframe()
    {
        _keyframeRequested = true;
    }

    /// <summary>
    /// Releases the MFT; the next frame creates a new one and starts with a keyframe. Statistics
    /// are cleared, encoding parameters are kept. A <see cref="Faulted"/> encoder gets another chance.
    /// </summary>
    public void Reset()
    {
        lock (_sync)
        {
            DisposeSession();
            _queue.Clear();
            _frameCount = 0;
            _keyFrameCount = 0;
            _busyCount = 0;
            _totalBytesEncoded = 0;
            _totalEncodeTimeMs = 0;
            _rtpTimestamp = 0;
            _sessionFailures = 0;
            _faulted = false;
            _keyframeRequested = true;
        }
    }

    public EncoderStatistics GetStatistics()
    {
        lock (_sync)
        {
            var avgEncodeTime = _frameCount > 0 ? _totalEncodeTimeMs / _frameCount : 0;
            return new EncoderStatistics
            {
                FramesEncoded = _frameCount,
                KeyFramesEncoded = _keyFrameCount,
                AverageEncodeTimeMs = avgEncodeTime,
                CurrentBitrateKbps = _bitrateKbps,
                CurrentFrameRate = _frameRate,
                TotalBytesEncoded = _totalBytesEncoded,
                AverageFrameSizeBytes = _frameCount > 0 ? (int)(_totalBytesEncoded / _frameCount) : 0,
                UtilizationPercent = Math.Min(100, avgEncodeTime * _frameRate / 10.0)
            };
        }
    }

    public EncoderCapabilities GetCapabilities() => new()
    {
        MaxWidth = 4096,
        MaxHeight = 4096,
        MaxFrameRate = 120,
        MaxBitrateKbps = MaxBitrateKbps,
        SupportedRateControlModes = new[] { RateControlMode.CBR },
        SupportedProfiles = new[] { "baseline" },
        SupportedLevels = Array.Empty<string>(),
        SupportsBFrames = false,
        SupportsTemporalScalability = false,
        SupportsSpatialScalability = false
    };

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeSession();
            if (_mfStarted)
            {
                try
                {
                    MfNative.MFShutdown();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "MFShutdown failed");
                }
                _mfStarted = false;
            }
        }
    }

    private long NowHns() => ClockHns?.Invoke() ?? _clock.Elapsed.Ticks;

    private bool EnsureStarted(out string reason)
    {
        reason = string.Empty;
        if (_mfStarted) return true;
        if (_mfUnavailable)
        {
            reason = "Media Foundation is not available";
            return false;
        }

        try
        {
            var hr = MfNative.MFStartup(MfNative.MF_VERSION, MfNative.MFSTARTUP_LITE);
            if (MfNative.Failed(hr))
            {
                _mfUnavailable = true;
                _faulted = true;
                reason = $"MFStartup failed: {MfNative.Describe(hr)}";
                return false;
            }
            _mfStarted = true;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows N editions without the Media Feature Pack, Server without Media Foundation.
            _mfUnavailable = true;
            _faulted = true;
            reason = $"Media Foundation is not installed ({ex.Message})";
            return false;
        }
    }

    private bool PrepareSession(int width, int height)
    {
        if (_session != null && _session.Settings.Width == width && _session.Settings.Height == height)
        {
            return true;
        }

        if (_session != null)
        {
            _logger.LogInformation("Screen size changed {OldWidth}x{OldHeight} -> {Width}x{Height}; restarting the H.264 encoder",
                _session.Settings.Width, _session.Settings.Height, width, height);
            DisposeSession();
        }

        var session = CreateSession(new H264MftSettings(width, height, _frameRate, _bitrateKbps, _gopFrames), out var error);
        if (session == null)
        {
            SessionFailed(error);
            return false;
        }

        _session = session;
        _sessionHasOutput = false;
        _keyframeRequested = true;
        _lastHardware = session.IsHardware;
        EncoderName = session.Name;
        if (_loggedEncoderName != session.Name)
        {
            _loggedEncoderName = session.Name;
            _logger.LogInformation("H.264 encoder ready: {Name} ({Kind}{Async}), {Width}x{Height} @ {Fps}fps, {Bitrate}kbps CBR, profile {Profile}",
                session.Name, session.IsHardware ? "hardware" : "software", session.IsAsync ? ", async" : string.Empty,
                width, height, _frameRate, _bitrateKbps, session.Profile);
        }
        else
        {
            _logger.LogInformation("H.264 encoder restarted for {Width}x{Height}", width, height);
        }
        return true;
    }

    /// <summary>Tries the encoder MFTs in order (GPU first) and returns the first that accepts the settings.</summary>
    private H264MftSession? CreateSession(H264MftSettings settings, out string error)
    {
        var errors = new List<string>();
        foreach (var hardware in _source switch
                 {
                     H264EncoderSource.HardwareOnly => new[] { true },
                     H264EncoderSource.SoftwareOnly => new[] { false },
                     _ => new[] { true, false }
                 })
        {
            var candidates = H264EncoderCatalog.Enumerate(hardware, out var enumError);
            if (enumError != null)
            {
                errors.Add(enumError);
            }
            for (var i = 0; i < candidates.Count; i++)
            {
                var (activate, name) = candidates[i];
                var session = H264MftSession.Create(_logger, activate, name, hardware, settings, out var sessionError);
                if (session != null)
                {
                    for (var j = i + 1; j < candidates.Count; j++)
                    {
                        MfNative.Release(candidates[j].Activate);
                    }
                    error = string.Empty;
                    return session;
                }
                errors.Add($"{name}: {sessionError}");
            }
        }

        error = errors.Count > 0
            ? string.Join("; ", errors)
            : _source == H264EncoderSource.HardwareOnly ? "no hardware H.264 encoder" : "no H.264 encoder";
        return null;
    }

    private void SessionFailed(string reason)
    {
        DisposeSession();
        _queue.Clear();
        _keyframeRequested = true;
        _sessionFailures++;
        if (_sessionFailures >= MaxSessionFailures)
        {
            _faulted = true;
            _logger.LogError("H.264 encoder failed {Count} times in a row ({Reason}); giving up, the next panel session gets VP8",
                _sessionFailures, reason);
        }
        else
        {
            _logger.LogWarning("H.264 encoder failed ({Reason}); restarting it", reason);
        }
    }

    private void DisposeSession()
    {
        if (_session == null) return;
        try
        {
            _session.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error releasing the H.264 encoder");
        }
        _session = null;
        _sessionHasOutput = false;
    }

    /// <summary>A gray picture with a moving white square and a gradient band (enough detail for an encoder).</summary>
    internal static void TestPicture(byte[] bgra, int width, int height, int frame)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                var inSquare = x >= frame * 8 % (width - 64) && x < frame * 8 % (width - 64) + 64 && y >= height / 3 && y < height / 3 + 64;
                byte value = inSquare ? (byte)235 : y < 32 ? (byte)(x * 255 / width) : (byte)96;
                bgra[i] = value;
                bgra[i + 1] = inSquare ? value : (byte)(value / 2 + 40);
                bgra[i + 2] = value;
                bgra[i + 3] = 255;
            }
        }
    }
}

/// <summary>Finds the H.264 encoder MFTs on this PC.</summary>
internal static unsafe class H264EncoderCatalog
{
    /// <summary>
    /// The encoder MFTs with H.264 output, best first (MFTEnumEx sort order); the caller owns
    /// the returned IMFActivate references.
    /// </summary>
    public static List<(IntPtr Activate, string Name)> Enumerate(bool hardware, out string? error)
    {
        error = null;
        var result = new List<(IntPtr, string)>();
        var output = new MfNative.RegisterTypeInfo { MajorType = MfNative.MFMediaType_Video, Subtype = MfNative.MFVideoFormat_H264 };
        var flags = hardware
            ? MfNative.MFT_ENUM_FLAG_HARDWARE | MfNative.MFT_ENUM_FLAG_SORTANDFILTER
            : MfNative.MFT_ENUM_FLAG_SYNCMFT | MfNative.MFT_ENUM_FLAG_LOCALMFT | MfNative.MFT_ENUM_FLAG_SORTANDFILTER;

        IntPtr array = IntPtr.Zero;
        uint count = 0;
        int hr;
        try
        {
            hr = MfNative.MFTEnumEx(MfNative.MFT_CATEGORY_VIDEO_ENCODER, flags, null, &output, &array, &count);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            error = $"Media Foundation is not installed ({ex.Message})";
            return result;
        }
        if (MfNative.Failed(hr))
        {
            error = $"MFTEnumEx({(hardware ? "hardware" : "software")}) {MfNative.Describe(hr)}";
            return result;
        }

        try
        {
            var activates = (IntPtr*)array;
            for (var i = 0; i < count; i++)
            {
                var name = MfNative.GetString(activates[i], MfNative.MFT_FRIENDLY_NAME_Attribute)
                           ?? (hardware ? "hardware H.264 encoder" : "software H.264 encoder");
                result.Add((activates[i], name));
            }
        }
        finally
        {
            if (array != IntPtr.Zero)
            {
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem(array);
            }
        }
        return result;
    }
}
