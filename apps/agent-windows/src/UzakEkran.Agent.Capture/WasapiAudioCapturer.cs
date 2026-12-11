using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Windows Audio Session API (WASAPI) loopback audio capturer.
/// Captures system audio output (what the user hears) for remote desktop audio forwarding.
/// </summary>
public sealed class WasapiAudioCapturer : IAudioCapture, IDisposable
{
    private readonly ILogger<WasapiAudioCapturer> _logger;
    private readonly AudioConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();

    private WasapiLoopbackCapture? _capture;
    private WaveFormat? _waveFormat;
    private long _frameNumber = 0;
    private DateTime _lastFrameTime = DateTime.UtcNow;
    private float _currentLevel = 0f;
    private float _peakLevel = 0f;
    private long _framesCaptured = 0;
    private long _framesDropped = 0;
    private long _bufferUnderruns = 0;

    public event Action<AudioFrame>? FrameCaptured;

    public bool IsCapturing { get; private set; }
    public int SampleRate => _waveFormat?.SampleRate ?? _config.SampleRate;
    public int Channels => _waveFormat?.Channels ?? _config.Channels;

    public IReadOnlyList<AudioDeviceInfo> AvailableDevices
    {
        get
        {
            var devices = new List<AudioDeviceInfo>();
            var enumerator = new MMDeviceEnumerator();

            try
            {
                // Get loopback devices (render devices that support loopback)
                var renderDevices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
                foreach (var device in renderDevices)
                {
                    devices.Add(new AudioDeviceInfo
                    {
                        Id = device.ID,
                        Name = device.FriendlyName,
                        Type = AudioDeviceType.Loopback,
                        IsDefault = device.ID == enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID,
                        MaxSampleRate = 48000,
                        MaxChannels = 2,
                        SupportedFormats = new List<AudioSampleFormat> { AudioSampleFormat.Float32, AudioSampleFormat.Int16 }
                    });
                }

                // Also get capture devices (microphones)
                var captureDevices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                foreach (var device in captureDevices)
                {
                    devices.Add(new AudioDeviceInfo
                    {
                        Id = device.ID,
                        Name = device.FriendlyName,
                        Type = AudioDeviceType.Input,
                        IsDefault = device.ID == enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia).ID,
                        MaxSampleRate = 48000,
                        MaxChannels = 2,
                        SupportedFormats = new List<AudioSampleFormat> { AudioSampleFormat.Float32, AudioSampleFormat.Int16 }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to enumerate audio devices");
            }
            finally
            {
                enumerator.Dispose();
            }

            return devices;
        }
    }

    public string? DeviceId { get; set; }
    public bool EnableEchoCancellation { get; set; } = true;
    public bool EnableNoiseSuppression { get; set; } = true;
    public bool EnableAutoGainControl { get; set; } = true;

    public WasapiAudioCapturer(
        ILogger<WasapiAudioCapturer> logger,
        IOptions<AudioConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (IsCapturing)
            {
                _logger.LogWarning("Audio capture already started");
                return true;
            }

            try
            {
                _logger.LogInformation("Starting WASAPI audio capture...");

                // Determine capture device
                MMDevice? device = null;
                var enumerator = new MMDeviceEnumerator();

                try
                {
                    if (!string.IsNullOrEmpty(_config.DeviceId) || !string.IsNullOrEmpty(DeviceId))
                    {
                        var deviceId = DeviceId ?? _config.DeviceId;
                        device = enumerator.GetDevice(deviceId);
                    }
                    else if (_config.InputMode == AudioInputMode.Microphone)
                    {
                        device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    }
                    else
                    {
                        // Default to loopback capture of default render device
                        device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    }

                    if (device == null)
                    {
                        _logger.LogError("No audio device found for capture");
                        return false;
                    }

                    _logger.LogInformation("Using audio device: {Name} ({Id})", device.FriendlyName, device.ID);
                }
                finally
                {
                    enumerator.Dispose();
                }

                // Create WASAPI loopback capture
                _capture = new WasapiLoopbackCapture(device)
                {
                    ShareMode = AudioClientShareMode.Shared
                    // Note: NAudio WASAPI loopback uses device's native format
                    // Latency and SampleRate are not directly settable in this version
                };

                _waveFormat = _capture.WaveFormat;
                _logger.LogInformation("Audio format: {SampleRate}Hz, {Channels}ch, {Encoding}", _waveFormat.SampleRate, _waveFormat.Channels, _waveFormat.Encoding);

                // Set up data available handler
                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;

                // Start capture
                _capture.StartRecording();
                IsCapturing = true;
                _frameNumber = 0;
                _lastFrameTime = DateTime.UtcNow;
                _currentLevel = 0f;
                _peakLevel = 0f;
                _framesCaptured = 0;
                _framesDropped = 0;
                _bufferUnderruns = 0;

                _logger.LogInformation("WASAPI audio capture started successfully");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start audio capture");
                IsCapturing = false;
                return false;
            }
        }
    }

    public async Task StopAsync()
    {
        lock (_lock)
        {
            if (!IsCapturing)
                return;

            _logger.LogInformation("Stopping WASAPI audio capture...");

            try
            {
                _capture?.StopRecording();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error stopping audio capture");
            }

            IsCapturing = false;
            _logger.LogInformation("WASAPI audio capture stopped");
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!IsCapturing || e.BytesRecorded == 0)
            return;

        try
        {
            // Convert bytes to float samples
            var samples = ConvertBytesToFloat(e.Buffer, e.BytesRecorded, _waveFormat!);
            if (samples == null || samples.Length == 0)
            {
                Interlocked.Increment(ref _framesDropped);
                return;
            }

            // Calculate input level
            float level = CalculateRmsLevel(samples);
            Interlocked.Exchange(ref _currentLevel, level);
            float peak = Interlocked.CompareExchange(ref _peakLevel, level, _peakLevel);
            if (level > peak)
            {
                Interlocked.Exchange(ref _peakLevel, level);
            }

            // Create audio frame
            var frame = new AudioFrame
            {
                Samples = samples,
                SampleCount = samples.Length / _waveFormat!.Channels,
                SampleRate = _waveFormat.SampleRate,
                Channels = _waveFormat.Channels,
                Timestamp = DateTime.UtcNow,
                FrameNumber = Interlocked.Increment(ref _frameNumber),
                DurationMs = (samples.Length / (float)_waveFormat.Channels) / _waveFormat.SampleRate * 1000,
                InputLevel = level
            };

            Interlocked.Increment(ref _framesCaptured);
            FrameCaptured?.Invoke(frame);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing audio data");
            Interlocked.Increment(ref _framesDropped);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
        {
            _logger.LogError(e.Exception, "Audio recording stopped with error");
            Interlocked.Increment(ref _bufferUnderruns);
        }

        _logger.LogInformation("Audio recording stopped");
        IsCapturing = false;
    }

    private float[]? ConvertBytesToFloat(byte[] buffer, int bytesRecorded, WaveFormat waveFormat)
    {
        if (waveFormat.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            // Already float32
            int sampleCount = bytesRecorded / 4;
            var samples = new float[sampleCount];
            Buffer.BlockCopy(buffer, 0, samples, 0, bytesRecorded);
            return samples;
        }
        else if (waveFormat.Encoding == WaveFormatEncoding.Pcm)
        {
            // Convert PCM to float
            int bitsPerSample = waveFormat.BitsPerSample;
            int sampleCount = bytesRecorded / (bitsPerSample / 8);
            var samples = new float[sampleCount];

            if (bitsPerSample == 16)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    short pcm = BitConverter.ToInt16(buffer, i * 2);
                    samples[i] = pcm / 32768f;
                }
            }
            else if (bitsPerSample == 24)
            {
                // 24-bit packed
                for (int i = 0; i < sampleCount; i++)
                {
                    int pcm = buffer[i * 3] | (buffer[i * 3 + 1] << 8) | (buffer[i * 3 + 2] << 16);
                    // Sign extend
                    if ((pcm & 0x800000) != 0) pcm |= unchecked((int)0xFF000000);
                    samples[i] = pcm / 8388608f;
                }
            }
            else if (bitsPerSample == 32)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    int pcm = BitConverter.ToInt32(buffer, i * 4);
                    samples[i] = pcm / 2147483648f;
                }
            }

            return samples;
        }

        _logger.LogWarning("Unsupported wave format encoding: {Encoding}", waveFormat.Encoding);
        return null;
    }

    private float CalculateRmsLevel(float[] samples)
    {
        if (samples.Length == 0) return 0f;

        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            sum += samples[i] * samples[i];
        }

        return (float)Math.Sqrt(sum / samples.Length);
    }

    public AudioCaptureStatistics GetStatistics()
    {
        return new AudioCaptureStatistics
        {
            FramesCaptured = Interlocked.Read(ref _framesCaptured),
            FramesDropped = Interlocked.Read(ref _framesDropped),
            AverageCaptureLatencyMs = 0, // TODO: Calculate actual latency
            CurrentInputLevel = Interlocked.CompareExchange(ref _currentLevel, 0, 0),
            PeakInputLevel = Interlocked.CompareExchange(ref _peakLevel, 0, 0),
            BufferUnderruns = Interlocked.Read(ref _bufferUnderruns),
            CpuUsagePercent = 0 // TODO: Calculate CPU usage
        };
    }

    public void Dispose()
    {
        _cts.Cancel();

        lock (_lock)
        {
            if (_capture != null)
            {
                _capture.DataAvailable -= OnDataAvailable;
                _capture.RecordingStopped -= OnRecordingStopped;
                _capture.Dispose();
                _capture = null;
            }
        }

        _cts.Dispose();
    }
}