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

    private WasapiCapture? _capture;
    private WaveFormat? _waveFormat;
    private string? _currentDeviceId;
    private MMDeviceEnumerator? _deviceEnumerator;
    private DefaultDeviceWatcher? _deviceWatcher;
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

    public Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (IsCapturing)
            {
                _logger.LogDebug("Audio capture already started");
                return Task.FromResult(true);
            }

            try
            {
                _logger.LogInformation("Starting WASAPI audio capture...");

                var device = GetCaptureDevice();
                if (device == null)
                {
                    _logger.LogError("No audio device found for capture");
                    return Task.FromResult(false);
                }
                _logger.LogInformation("Using audio device: {Name} ({Id})", device.FriendlyName, device.ID);

                // Ask Windows for what the Opus encoder takes (48 kHz float, 1 or 2 channels):
                // NAudio opens shared-mode streams with AUTOCONVERTPCM, so the audio engine
                // resamples and mixes down. Where it refuses, take the device's mix format and
                // let the sender convert.
                var channels = _config.Channels == 1 ? 1 : 2;
                if (!TryStartCapture(device, WaveFormat.CreateIeeeFloatWaveFormat(48000, channels), out var error) &&
                    !TryStartCapture(device, null, out error))
                {
                    _logger.LogError(error, "Failed to start audio capture on {Name}", device.FriendlyName);
                    return Task.FromResult(false);
                }

                _currentDeviceId = device.ID;
                WatchDefaultDevice();

                IsCapturing = true;
                _frameNumber = 0;
                _lastFrameTime = DateTime.UtcNow;
                _currentLevel = 0f;
                _peakLevel = 0f;
                _framesCaptured = 0;
                _framesDropped = 0;
                _bufferUnderruns = 0;

                _logger.LogInformation("WASAPI audio capture started: {SampleRate}Hz, {Channels}ch, {Encoding}",
                    _waveFormat!.SampleRate, _waveFormat.Channels, _waveFormat.Encoding);
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start audio capture");
                IsCapturing = false;
                ReleaseCapture();
                return Task.FromResult(false);
            }
        }
    }

    public Task StopAsync()
    {
        lock (_lock)
        {
            if (!IsCapturing && _capture == null)
                return Task.CompletedTask;

            _logger.LogInformation("Stopping WASAPI audio capture...");
            IsCapturing = false;
            ReleaseCapture();
            _logger.LogInformation("WASAPI audio capture stopped");
        }
        return Task.CompletedTask;
    }

    private MMDevice? GetCaptureDevice()
    {
        using var enumerator = new MMDeviceEnumerator();
        var deviceId = !string.IsNullOrEmpty(DeviceId) ? DeviceId : _config.DeviceId;
        if (!string.IsNullOrEmpty(deviceId))
        {
            return enumerator.GetDevice(deviceId);
        }
        return _config.InputMode == AudioInputMode.Microphone
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia)
            : enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    /// <summary>Opens and starts a capture; <paramref name="format"/> null keeps the device's mix format.</summary>
    private bool TryStartCapture(MMDevice device, WaveFormat? format, out Exception? error)
    {
        error = null;
        // An output device is captured in loopback (what the PC plays), an input device directly.
        WasapiCapture capture = device.DataFlow == DataFlow.Render ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
        capture.ShareMode = AudioClientShareMode.Shared;
        if (format != null)
        {
            capture.WaveFormat = format;
        }

        try
        {
            _capture = capture;
            _waveFormat = capture.WaveFormat;
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording(); // initializes the audio client; throws for an unsupported format
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            if (format != null)
            {
                _logger.LogInformation("Device refused {SampleRate}Hz {Channels}ch capture ({Message}); using its own format",
                    format.SampleRate, format.Channels, ex.Message);
            }
            ReleaseCapture();
            return false;
        }
    }

    /// <summary>Stops and disposes the current NAudio capture. Called under _lock.</summary>
    private void ReleaseCapture()
    {
        var capture = _capture;
        _capture = null;
        if (capture == null)
        {
            return;
        }
        capture.DataAvailable -= OnDataAvailable;
        capture.RecordingStopped -= OnRecordingStopped;
        try
        {
            capture.Dispose(); // stops recording and waits for the capture thread
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error disposing audio capture");
        }
    }

    /// <summary>
    /// Follows the default output device (headphones plugged in, another device chosen):
    /// a loopback capture stays on the device it opened, which then goes silent.
    /// </summary>
    private void WatchDefaultDevice()
    {
        if (_deviceWatcher != null || !string.IsNullOrEmpty(_config.DeviceId) || !string.IsNullOrEmpty(DeviceId))
        {
            return;
        }
        try
        {
            var enumerator = new MMDeviceEnumerator();
            var watcher = new DefaultDeviceWatcher(this);
            enumerator.RegisterEndpointNotificationCallback(watcher);
            _deviceEnumerator = enumerator;
            _deviceWatcher = watcher;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not watch for default audio device changes");
        }
    }

    private void OnDefaultDeviceChanged(DataFlow flow, Role role, string? deviceId)
    {
        var wanted = _config.InputMode == AudioInputMode.Microphone ? DataFlow.Capture : DataFlow.Render;
        if (flow != wanted || role != Role.Multimedia)
        {
            return;
        }
        lock (_lock)
        {
            if (!IsCapturing || string.Equals(deviceId, _currentDeviceId, StringComparison.Ordinal))
            {
                return;
            }
        }

        // Not on the notification thread: COM does not allow audio client calls there.
        _ = Task.Run(async () =>
        {
            _logger.LogInformation("Default audio device changed; restarting the capture");
            await StopAsync().ConfigureAwait(false);
            await StartAsync().ConfigureAwait(false);
        });
    }

    private sealed class DefaultDeviceWatcher : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient
    {
        private readonly WasapiAudioCapturer _owner;

        public DefaultDeviceWatcher(WasapiAudioCapturer owner) => _owner = owner;

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) =>
            _owner.OnDefaultDeviceChanged(flow, role, defaultDeviceId);

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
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
        // Only a capture that stops by itself gets here (device removed, format changed):
        // ReleaseCapture unsubscribes before stopping. Not under _lock: StopAsync holds it
        // while it waits for the capture thread that raises this.
        if (!ReferenceEquals(sender, _capture))
        {
            return;
        }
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
            IsCapturing = false;
            ReleaseCapture();
            if (_deviceEnumerator != null && _deviceWatcher != null)
            {
                try
                {
                    _deviceEnumerator.UnregisterEndpointNotificationCallback(_deviceWatcher);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not stop watching audio devices");
                }
            }
            _deviceEnumerator?.Dispose();
            _deviceEnumerator = null;
            _deviceWatcher = null;
        }

        _cts.Dispose();
    }
}