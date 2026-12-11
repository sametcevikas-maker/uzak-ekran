using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Audio capture configuration.
/// </summary>
public class AudioConfig
{
    /// <summary>
    /// Enable audio capture and forwarding.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Audio input device ID (null = default).
    /// </summary>
    public string? DeviceId { get; set; }

    /// <summary>
    /// Sample rate in Hz.
    /// </summary>
    public int SampleRate { get; set; } = 48000;

    /// <summary>
    /// Number of channels (1 = mono, 2 = stereo).
    /// </summary>
    public int Channels { get; set; } = 2;

    /// <summary>
    /// Enable echo cancellation.
    /// </summary>
    public bool EnableEchoCancellation { get; set; } = true;

    /// <summary>
    /// Enable noise suppression.
    /// </summary>
    public bool EnableNoiseSuppression { get; set; } = true;

    /// <summary>
    /// Enable automatic gain control.
    /// </summary>
    public bool EnableAutoGainControl { get; set; } = true;

    /// <summary>
    /// Target bitrate for encoding in kbps.
    /// </summary>
    public int TargetBitrateKbps { get; set; } = 64;

    /// <summary>
    /// Preferred codec (opus, aac, pcm).
    /// </summary>
    public string PreferredCodec { get; set; } = "opus";

    /// <summary>
    /// Enable hardware encoding if available.
    /// </summary>
    public bool EnableHardwareEncoding { get; set; } = false;

    /// <summary>
    /// Frame size in milliseconds (typically 20ms for Opus).
    /// </summary>
    public int FrameSizeMs { get; set; } = 20;

    /// <summary>
    /// Opus complexity (0-10, higher = better quality but more CPU).
    /// </summary>
    public int OpusComplexity { get; set; } = 10;

    /// <summary>
    /// Enable Opus forward error correction.
    /// </summary>
    public bool OpusFec { get; set; } = true;

    /// <summary>
    /// Enable Opus discontinuous transmission.
    /// </summary>
    public bool OpusDtx { get; set; } = false;

    /// <summary>
    /// Audio input mode.
    /// </summary>
    public AudioInputMode InputMode { get; set; } = AudioInputMode.SystemLoopback;
}

/// <summary>
/// Audio input mode.
/// </summary>
public enum AudioInputMode
{
    /// <summary>
    /// Capture system audio output (what user hears).
    /// </summary>
    SystemLoopback = 0,

    /// <summary>
    /// Capture microphone input.
    /// </summary>
    Microphone = 1,

    /// <summary>
    /// Capture both system audio and microphone (mixed).
    /// </summary>
    Mixed = 2,

    /// <summary>
    /// Capture from virtual audio cable.
    /// </summary>
    VirtualCable = 3
}

/// <summary>
/// Represents an audio frame with PCM samples.
/// </summary>
public class AudioFrame : IDisposable
{
    /// <summary>
    /// Gets or sets the audio samples in interleaved float format (-1.0 to 1.0).
    /// </summary>
    public float[]? Samples { get; set; }

    /// <summary>
    /// Gets or sets the number of samples per channel.
    /// </summary>
    public int SampleCount { get; set; }

    /// <summary>
    /// Gets or sets the sample rate in Hz.
    /// </summary>
    public int SampleRate { get; set; }

    /// <summary>
    /// Gets or sets the number of channels.
    /// </summary>
    public int Channels { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when this frame was captured.
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Gets or sets the frame number.
    /// </summary>
    public long FrameNumber { get; set; }

    /// <summary>
    /// Gets or sets the duration of this frame in milliseconds.
    /// </summary>
    public double DurationMs { get; set; }

    /// <summary>
    /// Gets or sets the input level (0.0 - 1.0).
    /// </summary>
    public float InputLevel { get; set; }

    /// <summary>
    /// Disposes the frame resources.
    /// </summary>
    public void Dispose()
    {
        Samples = null;
    }
}

/// <summary>
/// Represents an encoded audio frame.
/// </summary>
public class EncodedAudioFrame
{
    /// <summary>
    /// Gets or sets the encoded audio data.
    /// </summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();

    /// <summary>
    /// Gets or sets whether this frame is a keyframe (silk/dtx restart for Opus).
    /// </summary>
    public bool IsKeyFrame { get; set; }

    /// <summary>
    /// Gets or sets the timestamp when this frame was encoded.
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Gets or sets the frame number.
    /// </summary>
    public long FrameNumber { get; set; }

    /// <summary>
    /// Gets or sets the duration of this frame in milliseconds.
    /// </summary>
    public double DurationMs { get; set; }

    /// <summary>
    /// Gets or sets the RTP timestamp (90 kHz clock for Opus).
    /// </summary>
    public uint RtpTimestamp { get; set; }

    /// <summary>
    /// Gets or sets the RTP duration.
    /// </summary>
    public uint RtpDuration { get; set; }
}

/// <summary>
/// Audio device configuration.
/// </summary>
public class AudioDeviceConfig
{
    /// <summary>
    /// Device ID.
    /// </summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>
    /// Device name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Device type.
    /// </summary>
    public AudioDeviceType Type { get; set; }

    /// <summary>
    /// Sample rate to use with this device.
    /// </summary>
    public int SampleRate { get; set; } = 48000;

    /// <summary>
    /// Number of channels.
    /// </summary>
    public int Channels { get; set; } = 2;

    /// <summary>
    /// Whether this device is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Audio statistics for monitoring.
/// </summary>
public class AudioStatistics
{
    /// <summary>
    /// Capture statistics.
    /// </summary>
    public AudioCaptureStatistics Capture { get; set; } = new();

    /// <summary>
    /// Encoding statistics.
    /// </summary>
    public AudioEncoderStatistics Encoding { get; set; } = new();

    /// <summary>
    /// Network statistics (packets sent, lost, jitter).
    /// </summary>
    public AudioNetworkStatistics Network { get; set; } = new();
}

/// <summary>
/// Audio network statistics.
/// </summary>
public class AudioNetworkStatistics
{
    /// <summary>
    /// Packets sent.
    /// </summary>
    public long PacketsSent { get; set; }

    /// <summary>
    /// Packets lost.
    /// </summary>
    public long PacketsLost { get; set; }

    /// <summary>
    /// Packets retransmitted.
    /// </summary>
    public long PacketsRetransmitted { get; set; }

    /// <summary>
    /// Current jitter in milliseconds.
    /// </summary>
    public double JitterMs { get; set; }

    /// <summary>
    /// Round-trip time in milliseconds.
    /// </summary>
    public double RttMs { get; set; }

    /// <summary>
    /// Current bitrate in kbps.
    /// </summary>
    public int CurrentBitrateKbps { get; set; }
}