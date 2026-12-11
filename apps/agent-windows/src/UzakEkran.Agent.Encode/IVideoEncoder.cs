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
    /// Creates a hardware-accelerated H.264 encoder using MediaFoundation.
    /// </summary>
    public static IVideoEncoder CreateH264HardwareEncoder(ILogger logger)
    {
        return new MediaFoundationH264Encoder(logger);
    }

    /// <summary>
    /// Creates a software VP8 encoder (fallback).
    /// </summary>
    public static IVideoEncoder CreateVp8SoftwareEncoder(ILogger logger)
    {
        return new SoftwareVp8Encoder(logger);
    }

    /// <summary>
    /// Creates the best available encoder for the given codec preference.
    /// </summary>
    public static IVideoEncoder CreateBestEncoder(string preferredCodec, bool preferHardware, ILogger logger)
    {
        if (preferHardware && (preferredCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) ||
                               preferredCodec.Equals("h.264", StringComparison.OrdinalIgnoreCase)))
        {
            var encoder = new MediaFoundationH264Encoder(logger);
            if (encoder.IsHardwareAccelerated)
            {
                return encoder;
            }
            logger.LogWarning("Hardware H.264 encoder not available, falling back to software");
        }

        // Fallback to software VP8
        return new SoftwareVp8Encoder(logger);
    }
}