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
/// Video encoder factory for creating codec-specific encoders.
/// </summary>
public static class VideoEncoderFactory
{
    /// <summary>
    /// Creates the MediaFoundation H.264 encoder. It is not implemented yet and produces no frames;
    /// use <see cref="CreateBestEncoder"/> to get a working encoder.
    /// </summary>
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
    /// Creates the best working encoder for the given preference. Today that is always VP8:
    /// H.264 is only chosen once <see cref="MediaFoundationH264Encoder.IsAvailable"/> is true.
    /// </summary>
    public static IVideoEncoder CreateBestEncoder(string preferredCodec, bool preferHardware, ILogger logger)
    {
        var wantsH264 = preferredCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) ||
                        preferredCodec.Equals("h.264", StringComparison.OrdinalIgnoreCase);

        if (wantsH264 && preferHardware && MediaFoundationH264Encoder.IsAvailable)
        {
            return new MediaFoundationH264Encoder(logger);
        }

        if (!preferredCodec.Equals("vp8", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogInformation("Video codec {Codec} is not available; using VP8 (libvpx)", preferredCodec);
        }

        return new SoftwareVp8Encoder(logger);
    }
}
