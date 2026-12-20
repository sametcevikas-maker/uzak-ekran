using System;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// Video encoder interface supporting hardware and software encoding.
/// Extends the cross-platform abstraction with Encode-specific types.
/// </summary>
public interface IVideoEncoder : UzakEkran.Agent.Core.Abstractions.IVideoEncoder
{
}

/// <summary>
/// An encoder that can stop working while the agent runs (e.g. a GPU encoder after a driver reset).
/// </summary>
public interface IVideoEncoderHealth
{
    /// <summary>True when the encoder gave up; new sessions must use another codec.</summary>
    bool Faulted { get; }
}

/// <summary>
/// An encoder that can have more than one encoded frame ready after a call (asynchronous
/// hardware encoders). The sender takes the rest with <see cref="TakePending"/> right after
/// sending the frame EncodeFrame returned, so frames do not pile up and add latency.
/// </summary>
public interface IVideoEncoderBacklog
{
    /// <summary>The next frame already encoded, or null.</summary>
    EncodedFrame? TakePending();
}

/// <summary>Settings for <see cref="VideoEncoderFactory.CreateEncoders"/>.</summary>
/// <param name="PreferredCodec">"h264" (default): H.264 when available and the browser takes it, VP8 otherwise; "vp8": VP8 only.</param>
/// <param name="EnableHardware">Use the GPU's H.264 encoder (Intel Quick Sync, AMD, NVIDIA).</param>
/// <param name="AllowSoftwareH264">Use Microsoft's software H.264 encoder when there is no GPU encoder.</param>
/// <param name="MaxEncodeHeight">Frames taller than this are scaled down (0 = never).</param>
/// <param name="ProbeTimeoutMs">How long the H.264 start-up check may take before H.264 is left out.</param>
public sealed record VideoEncoderOptions(
    string PreferredCodec = "h264",
    bool EnableHardware = true,
    bool AllowSoftwareH264 = false,
    int MaxEncodeHeight = 0,
    int ProbeTimeoutMs = 5000);

/// <summary>
/// The agent's video encoders: VP8 (libvpx, always there) and optionally H.264 (Media
/// Foundation, normally the GPU). The video source picks one per panel session with
/// <see cref="Select"/>, from what the browser's offer supports; bitrate and frame-rate changes
/// go to both, so a switch at the next session starts from the current target.
/// </summary>
public sealed class SelectableVideoEncoder : IVideoEncoder, IVideoEncoderBacklog
{
    private readonly ILogger _logger;
    private readonly IVideoEncoder _vp8;
    private readonly IVideoEncoder? _h264;
    private volatile bool _h264InitFailed;
    private volatile IVideoEncoder _active;

    public SelectableVideoEncoder(ILogger logger, IVideoEncoder vp8, IVideoEncoder? h264 = null)
    {
        _logger = logger;
        _vp8 = vp8;
        _h264 = h264;
        _active = vp8;
    }

    /// <summary>The VP8 encoder (the fallback).</summary>
    public IVideoEncoder Vp8 => _vp8;

    /// <summary>The H.264 encoder, or null when H.264 is not used on this PC.</summary>
    public IVideoEncoder? H264 => _h264;

    /// <summary>Codecs that can be offered to a new session, preferred first ("h264", "vp8").</summary>
    public IReadOnlyList<string> AvailableCodecs => H264Usable ? new[] { "h264", "vp8" } : new[] { "vp8" };

    private bool H264Usable => _h264 != null && !_h264InitFailed && _h264 is not IVideoEncoderHealth { Faulted: true };

    /// <summary>
    /// Makes <paramref name="codec"/> ("h264" or "vp8") the encoder for the following frames.
    /// Returns false (and keeps the current one) when that codec is not available.
    /// </summary>
    public bool Select(string codec)
    {
        IVideoEncoder? next = codec.ToLowerInvariant() switch
        {
            "h264" or "h.264" => H264Usable ? _h264 : null,
            "vp8" => _vp8,
            _ => null
        };
        if (next == null)
        {
            _logger.LogWarning("Video codec {Codec} is not available; staying with {Active}", codec, _active.CodecName);
            return false;
        }
        if (!ReferenceEquals(next, _active))
        {
            _active = next;
            next.RequestKeyframe();
            _logger.LogInformation("Video codec for the session: {Codec} (hardware: {Hardware})", next.CodecName, next.IsHardwareAccelerated);
        }
        return true;
    }

    public string CodecName => _active.CodecName;
    public bool IsHardwareAccelerated => _active.IsHardwareAccelerated;
    public IReadOnlyList<VideoPixelFormat> SupportedInputFormats => _active.SupportedInputFormats;
    public IReadOnlyList<string> SupportedCodecs => AvailableCodecs;

    /// <summary>Initializes both encoders; true when VP8 (the one that must always work) is ready.</summary>
    public bool Initialize(int width, int height, int frameRate, int bitrateKbps, int keyframeInterval, VideoPixelFormat inputFormat = VideoPixelFormat.BGRA)
    {
        var vp8Ready = _vp8.Initialize(width, height, frameRate, bitrateKbps, keyframeInterval, inputFormat);
        if (_h264 != null && !_h264.Initialize(width, height, frameRate, bitrateKbps, keyframeInterval, inputFormat))
        {
            _h264InitFailed = true;
            _logger.LogWarning("H.264 encoder could not start; sessions use VP8");
            if (ReferenceEquals(_active, _h264))
            {
                _active = _vp8;
            }
        }
        return vp8Ready;
    }

    public EncodedFrame? EncodeFrame(ReadOnlySpan<byte> frameData, int width, int height, VideoPixelFormat inputFormat, bool forceKeyframe = false)
        => _active.EncodeFrame(frameData, width, height, inputFormat, forceKeyframe);

    public EncodedFrame? EncodeFrame(CapturedFrame frame, bool forceKeyframe = false)
        => _active.EncodeFrame(frame, forceKeyframe);

    public EncodedFrame? TakePending() => (_active as IVideoEncoderBacklog)?.TakePending();

    public void UpdateBitrate(int bitrateKbps)
    {
        _vp8.UpdateBitrate(bitrateKbps);
        _h264?.UpdateBitrate(bitrateKbps);
    }

    public void UpdateFrameRate(int frameRate)
    {
        _vp8.UpdateFrameRate(frameRate);
        _h264?.UpdateFrameRate(frameRate);
    }

    public void RequestKeyframe() => _active.RequestKeyframe();

    public void Reset()
    {
        _vp8.Reset();
        _h264?.Reset();
    }

    public EncoderStatistics GetStatistics() => _active.GetStatistics();

    public EncoderCapabilities GetCapabilities() => _active.GetCapabilities();

    public void Dispose()
    {
        _vp8.Dispose();
        _h264?.Dispose();
    }
}

/// <summary>
/// Video encoder factory for creating codec-specific encoders.
/// </summary>
public static class VideoEncoderFactory
{
    /// <summary>Creates the Media Foundation H.264 encoder on the GPU (not probed; see <see cref="CreateEncoders"/>).</summary>
    public static IVideoEncoder CreateH264HardwareEncoder(ILogger logger)
    {
        return new MediaFoundationH264Encoder(logger);
    }

    /// <summary>
    /// Creates the libvpx VP8 encoder.
    /// </summary>
    public static IVideoEncoder CreateVp8SoftwareEncoder(ILogger logger)
    {
        return new SoftwareVp8Encoder(logger);
    }

    /// <summary>
    /// Creates the agent's encoders: VP8 always, and H.264 when <paramref name="options"/> ask for it
    /// and a start-up check (<see cref="MediaFoundationH264Encoder.Probe"/>) shows a working encoder.
    /// </summary>
    public static SelectableVideoEncoder CreateEncoders(VideoEncoderOptions options, ILogger logger)
    {
        var vp8 = new SoftwareVp8Encoder(logger) { MaxEncodeHeight = options.MaxEncodeHeight };
        var h264 = TryCreateH264(options, logger);
        return new SelectableVideoEncoder(logger, vp8, h264);
    }

    /// <summary>
    /// The best encoder for the given preference: H.264 on the GPU when asked for and working,
    /// VP8 otherwise (a <see cref="SelectableVideoEncoder"/> with H.264 selected, or plain VP8).
    /// </summary>
    public static IVideoEncoder CreateBestEncoder(string preferredCodec, bool preferHardware, ILogger logger)
    {
        var encoders = CreateEncoders(new VideoEncoderOptions(preferredCodec, preferHardware), logger);
        if (encoders.H264 == null)
        {
            return encoders.Vp8;
        }
        encoders.Select("h264");
        return encoders;
    }

    private static MediaFoundationH264Encoder? TryCreateH264(VideoEncoderOptions options, ILogger logger)
    {
        var codec = options.PreferredCodec.Trim().ToLowerInvariant();
        if (codec is not ("h264" or "h.264" or "auto" or ""))
        {
            logger.LogInformation("Video codec {Codec} configured; H.264 is not offered", options.PreferredCodec);
            return null;
        }

        H264EncoderSource source;
        if (options.EnableHardware && options.AllowSoftwareH264) source = H264EncoderSource.HardwareOrSoftware;
        else if (options.EnableHardware) source = H264EncoderSource.HardwareOnly;
        else if (options.AllowSoftwareH264) source = H264EncoderSource.SoftwareOnly;
        else
        {
            logger.LogInformation("Hardware video encoding is off; using VP8");
            return null;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var encoder = new MediaFoundationH264Encoder(logger, source) { MaxEncodeHeight = options.MaxEncodeHeight };
        var ok = false;
        var description = "start-up check did not finish";
        // A broken driver can hang inside the MFT; never let that stop the agent from starting.
        var probe = new Thread(() =>
        {
            try
            {
                ok = encoder.Probe(out description);
            }
            catch (Exception ex)
            {
                description = ex.Message;
            }
        })
        { IsBackground = true, Name = "H.264 probe" };
        probe.SetApartmentState(ApartmentState.MTA);
        probe.Start();
        if (!probe.Join(Math.Max(100, options.ProbeTimeoutMs)))
        {
            logger.LogWarning("H.264 encoder check did not finish in {Timeout} ms; using VP8", options.ProbeTimeoutMs);
            return null;
        }

        if (!ok)
        {
            logger.LogInformation("No usable H.264 encoder ({Reason}); using VP8", description);
            encoder.Dispose();
            return null;
        }

        logger.LogInformation("H.264 encoder found: {Description}; offered to browsers that take H.264, VP8 otherwise", description);
        return encoder;
    }
}
