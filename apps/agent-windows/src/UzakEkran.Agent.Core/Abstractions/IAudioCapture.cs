using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Cross-platform audio capture abstraction.
/// Implementations: Windows (WASAPI/VB-Cable), Linux (PipeWire/PulseAudio), macOS (CoreAudio).
/// </summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>
    /// Event raised when audio samples are captured.
    /// </summary>
    event Action<AudioFrame>? FrameCaptured;

    /// <summary>
    /// Gets whether the capturer is currently capturing.
    /// </summary>
    bool IsCapturing { get; }

    /// <summary>
    /// Gets the current sample rate in Hz.
    /// </summary>
    int SampleRate { get; }

    /// <summary>
    /// Gets the current number of channels.
    /// </summary>
    int Channels { get; }

    /// <summary>
    /// Gets the list of available audio input devices.
    /// </summary>
    IReadOnlyList<AudioDeviceInfo> AvailableDevices { get; }

    /// <summary>
    /// Gets or sets the device ID to capture from.
    /// </summary>
    string? DeviceId { get; set; }

    /// <summary>
    /// Gets or sets whether to enable echo cancellation.
    /// </summary>
    bool EnableEchoCancellation { get; set; }

    /// <summary>
    /// Gets or sets whether to enable noise suppression.
    /// </summary>
    bool EnableNoiseSuppression { get; set; }

    /// <summary>
    /// Gets or sets whether to enable automatic gain control.
    /// </summary>
    bool EnableAutoGainControl { get; set; }

    /// <summary>
    /// Starts audio capture.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if capture started successfully.</returns>
    Task<bool> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops audio capture.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Gets capture statistics.
    /// </summary>
    AudioCaptureStatistics GetStatistics();
}

/// <summary>
/// Information about an audio device.
/// </summary>
public class AudioDeviceInfo
{
    /// <summary>
    /// Unique identifier for the device.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Device display name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Device type (input/output).
    /// </summary>
    public AudioDeviceType Type { get; set; }

    /// <summary>
    /// Whether this is the default device.
    /// </summary>
    public bool IsDefault { get; set; }

    /// <summary>
    /// Maximum supported sample rate.
    /// </summary>
    public int MaxSampleRate { get; set; }

    /// <summary>
    /// Maximum supported channels.
    /// </summary>
    public int MaxChannels { get; set; }

    /// <summary>
    /// Supported sample formats.
    /// </summary>
    public List<AudioSampleFormat> SupportedFormats { get; set; } = new();
}

/// <summary>
/// Audio device type.
/// </summary>
public enum AudioDeviceType
{
    /// <summary>
    /// Input device (microphone, line-in, virtual audio cable).
    /// </summary>
    Input = 0,

    /// <summary>
    /// Output device (speakers, headphones, virtual audio cable).
    /// </summary>
    Output = 1,

    /// <summary>
    /// Virtual audio device for system audio capture (loopback).
    /// </summary>
    Loopback = 2
}

/// <summary>
/// Audio sample format.
/// </summary>
public enum AudioSampleFormat
{
    /// <summary>
    /// 16-bit signed integer (PCM).
    /// </summary>
    Int16 = 0,

    /// <summary>
    /// 24-bit signed integer (PCM).
    /// </summary>
    Int24 = 1,

    /// <summary>
    /// 32-bit signed integer (PCM).
    /// </summary>
    Int32 = 2,

    /// <summary>
    /// 32-bit floating point (PCM).
    /// </summary>
    Float32 = 3
}

/// <summary>
/// Audio capture statistics for monitoring.
/// </summary>
public class AudioCaptureStatistics
{
    /// <summary>
    /// Total frames captured.
    /// </summary>
    public long FramesCaptured { get; set; }

    /// <summary>
    /// Frames dropped due to buffer overrun.
    /// </summary>
    public long FramesDropped { get; set; }

    /// <summary>
    /// Average capture latency in milliseconds.
    /// </summary>
    public double AverageCaptureLatencyMs { get; set; }

    /// <summary>
    /// Current input level (0.0 - 1.0).
    /// </summary>
    public float CurrentInputLevel { get; set; }

    /// <summary>
    /// Peak input level (0.0 - 1.0).
    /// </summary>
    public float PeakInputLevel { get; set; }

    /// <summary>
    /// Buffer underrun count.
    /// </summary>
    public long BufferUnderruns { get; set; }

    /// <summary>
    /// CPU usage percentage for capture.
    /// </summary>
    public double CpuUsagePercent { get; set; }
}