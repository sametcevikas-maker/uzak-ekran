using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Encode;

namespace UzakEkran.Agent.Network;

/// <summary>
/// Sends the PC's sound to a panel: WASAPI loopback capture → 48 kHz 20 ms frames →
/// Opus → the WebRTC audio track. Capture runs only while a panel session is connected.
///
/// RTP timestamps: the send delegate works like SIPSorcery's <c>SendAudio</c>: the packet
/// gets the track's current timestamp, which then advances by the duration given; an empty
/// payload only advances it. Digital silence is not encoded or sent (Windows often keeps a
/// silent stream open), its frames only advance the timestamp. When the capture itself
/// pauses (WASAPI loopback delivers nothing while nothing plays), the timestamp is moved on
/// by the wall-clock time of the pause, so the browser plays the sound when it happens.
/// </summary>
public sealed class AudioSender : IDisposable
{
    /// <summary>A gap between capture callbacks longer than this is a pause, not jitter.</summary>
    internal const long CapturePauseMs = 100;

    /// <summary>Peak below this (about -80 dBFS) counts as silence.</summary>
    internal const float SilencePeak = 0.0001f;

    private const long StatsPeriodMs = 10_000;
    private static readonly TimeSpan CaptureRetryInterval = TimeSpan.FromSeconds(10);

    private readonly IAudioCapture _capture;
    private readonly IAudioEncoder _encoder;
    private readonly AudioConfig _config;
    private readonly ILogger _logger;
    private readonly Func<long> _nowMs;
    private readonly object _lock = new();
    private readonly AudioFrameAssembler _assembler;
    private readonly int _frameRtpUnits;
    private readonly Action<float[]> _onAssembledFrame;

    private Action<uint, byte[]>? _send;
    private int _session;
    private bool _captureStartedThisSession;
    private Timer? _captureWatchdog;

    // Timestamps
    private long _originMs = -1;   // wall clock of the first frame sent in this session
    private long _sentRtpUnits;    // RTP units the track has advanced in this session
    private long _lastCaptureMs = -1;
    private bool _resync;

    // Statistics for the periodic log line
    private long _periodStartMs = -1;
    private int _periodFrames;
    private int _periodSilentFrames;
    private long _periodBytes;
    private double _periodEncodeMs;
    private long _totalSentFrames;

    /// <param name="capture">Audio capture (WASAPI loopback on Windows).</param>
    /// <param name="encoder">An Opus encoder.</param>
    /// <param name="config">Agent:Audio settings.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="nowMs">Clock in milliseconds; tests pass their own.</param>
    public AudioSender(IAudioCapture capture, IAudioEncoder encoder, AudioConfig config, ILogger logger, Func<long>? nowMs = null)
    {
        _capture = capture;
        _encoder = encoder;
        _config = config;
        _logger = logger;
        var stopwatch = Stopwatch.StartNew();
        _nowMs = nowMs ?? (() => stopwatch.ElapsedMilliseconds);
        _assembler = new AudioFrameAssembler(Channels, FrameMs);
        _frameRtpUnits = AudioFrameAssembler.OutputSampleRate * FrameMs / 1000;
        _onAssembledFrame = OnAssembledFrame;
        _capture.FrameCaptured += OnFrameCaptured;
    }

    /// <summary>Output channels: Agent:Audio:Channels, 1 or 2.</summary>
    public int Channels => _config.Channels == 1 ? 1 : 2;

    private int FrameMs => _config.FrameSizeMs is 10 or 20 or 40 or 60 ? _config.FrameSizeMs : 20;

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsRunning
    {
        get { lock (_lock) return _send != null; }
    }

    /// <summary>
    /// True when the panel's SDP offer has an audio section the agent can answer with its
    /// track. An older panel offers no audio: then no audio track may be added, because
    /// SIPSorcery would answer with an m-line the offer does not have and the browser would
    /// reject the whole answer.
    /// </summary>
    public static bool OfferReceivesAudio(string? sdp)
    {
        if (string.IsNullOrEmpty(sdp))
        {
            return false;
        }

        var inAudio = false;
        var audioUsable = false;
        foreach (var raw in sdp.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                if (inAudio && audioUsable)
                {
                    return true;
                }
                // m=audio <port> ...: port 0 means the section is rejected.
                var parts = line.Split(' ');
                inAudio = parts[0] == "m=audio";
                audioUsable = inAudio && parts.Length > 3 && parts[1] != "0";
                continue;
            }
            if (inAudio && (line == "a=inactive" || line == "a=sendonly"))
            {
                // The panel would not receive (sendonly is the offerer sending only).
                audioUsable = false;
            }
        }
        return inAudio && audioUsable;
    }

    /// <summary>
    /// Starts sending to a connected session: initializes the encoder and starts the capture.
    /// <paramref name="send"/> is the track's send (see the class remarks).
    /// </summary>
    public void Start(Action<uint, byte[]> send)
    {
        int session;
        lock (_lock)
        {
            if (!_encoder.Initialize(AudioFrameAssembler.OutputSampleRate, Channels, Math.Clamp(_config.TargetBitrateKbps, 6, 510),
                    FrameMs, Math.Clamp(_config.OpusComplexity, 0, 10)))
            {
                _logger.LogWarning("Audio: the Opus encoder could not be initialized; this session has no sound");
                return;
            }

            _send = send;
            session = ++_session;
            _captureStartedThisSession = false;
            _assembler.Reset();
            _originMs = -1;
            _sentRtpUnits = 0;
            _lastCaptureMs = -1;
            _resync = false;
            _periodStartMs = -1;
            ResetPeriod();
            _totalSentFrames = 0;
            _captureWatchdog?.Dispose();
            _captureWatchdog = new Timer(_ => _ = RestartCaptureIfStoppedAsync(session), null, CaptureRetryInterval, CaptureRetryInterval);
        }

        _ = StartCaptureAsync(session);
    }

    /// <summary>Stops sending and the capture. Safe to call when not running.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_send == null)
            {
                return;
            }
            _send = null;
            _session++;
            _captureWatchdog?.Dispose();
            _captureWatchdog = null;
            if (_totalSentFrames > 0)
            {
                _logger.LogInformation("Audio: session ended, {Frames} frames sent", _totalSentFrames);
            }
        }

        // Outside the lock: stopping waits for the capture thread, which may be waiting for
        // this lock in OnFrameCaptured.
        _ = StopCaptureAsync();
    }

    private async Task StartCaptureAsync(int session)
    {
        try
        {
            var started = await _capture.StartAsync().ConfigureAwait(false);
            lock (_lock)
            {
                if (session != _session)
                {
                    // Stopped (or restarted) while starting: the newer call owns the capture.
                    return;
                }
                if (started)
                {
                    _captureStartedThisSession = true;
                    _logger.LogInformation("Audio: capture started ({SampleRate} Hz, {Channels} ch), sending Opus {Out} ch {Kbps} kbps",
                        _capture.SampleRate, _capture.Channels, Channels, _config.TargetBitrateKbps);
                }
                else
                {
                    _logger.LogWarning("Audio: capture could not start (no output device, or RDP session?); this session has no sound");
                }
            }
            if (!started)
            {
                return;
            }
            // A Stop() between StartAsync and here found the capture not yet running.
            if (!IsCurrent(session))
            {
                await _capture.StopAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Audio: capture could not start");
        }
    }

    private async Task StopCaptureAsync()
    {
        try
        {
            await _capture.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Audio: error stopping the capture");
        }
    }

    /// <summary>A capture that stopped by itself (device removed or changed) is started again.</summary>
    private async Task RestartCaptureIfStoppedAsync(int session)
    {
        lock (_lock)
        {
            if (session != _session || !_captureStartedThisSession || _capture.IsCapturing)
            {
                return;
            }
            _assembler.Reset();
            _resync = true;
        }
        _logger.LogInformation("Audio: capture stopped during the session; starting it again");
        await StartCaptureAsync(session).ConfigureAwait(false);
    }

    private bool IsCurrent(int session)
    {
        lock (_lock) return session == _session && _send != null;
    }

    [ThreadStatic]
    private static bool t_priorityRaised;

    /// <summary>
    /// The capture thread also encodes. On a busy CPU (field: Celeron, software VP8) it waited
    /// behind the video threads and a 20 ms frame took 50-180 ms, so the sound broke up with
    /// the picture. Opus needs ~1% of a core, so running it above the video costs the video
    /// next to nothing.
    /// </summary>
    private static void RaiseCaptureThreadPriority()
    {
        if (t_priorityRaised)
        {
            return;
        }
        t_priorityRaised = true;
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
        }
        catch (Exception)
        {
            // Not allowed on this thread: keep the default.
        }
    }

    private void OnFrameCaptured(AudioFrame frame)
    {
        if (frame.Samples == null || frame.Samples.Length == 0)
        {
            return;
        }
        RaiseCaptureThreadPriority();

        lock (_lock)
        {
            if (_send == null)
            {
                return;
            }

            var now = _nowMs();
            if (_lastCaptureMs >= 0 && now - _lastCaptureMs > CapturePauseMs)
            {
                // Nothing came for a while: the samples left over from before the pause do not
                // continue into these.
                _assembler.Reset();
                _resync = true;
            }
            _lastCaptureMs = now;

            _assembler.Push(frame.Samples, frame.SampleRate, frame.Channels, _onAssembledFrame);
        }
    }

    /// <summary>Called under the lock for each 20 ms frame.</summary>
    private void OnAssembledFrame(float[] pcm)
    {
        var send = _send;
        if (send == null)
        {
            return;
        }

        var now = _nowMs();
        try
        {
            if (_originMs < 0)
            {
                _originMs = now;
                _resync = false;
            }
            else if (_resync)
            {
                // Move the timestamp on by the time the capture paused.
                var wallUnits = (now - _originMs) * (AudioFrameAssembler.OutputSampleRate / 1000);
                var gap = wallUnits - _sentRtpUnits;
                if (gap > 0)
                {
                    send((uint)Math.Min(gap, uint.MaxValue), Array.Empty<byte>());
                    _sentRtpUnits += gap;
                }
                _resync = false;
            }

            if (Peak(pcm) < SilencePeak)
            {
                send((uint)_frameRtpUnits, Array.Empty<byte>());
                _sentRtpUnits += _frameRtpUnits;
                _periodSilentFrames++;
            }
            else
            {
                var started = Stopwatch.GetTimestamp();
                var encoded = _encoder.EncodeSamples(pcm, pcm.Length);
                var encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var payload = encoded?.Data;
                // A frame the encoder failed on still takes its time on the track.
                send((uint)_frameRtpUnits, payload is { Length: > 0 } ? payload : Array.Empty<byte>());
                _sentRtpUnits += _frameRtpUnits;
                if (payload is { Length: > 0 })
                {
                    _periodFrames++;
                    _periodBytes += payload.Length;
                    _periodEncodeMs += encodeMs;
                    if (++_totalSentFrames == 1)
                    {
                        _logger.LogInformation("Audio: first Opus frame sent to the panel ({Bytes} bytes)", payload.Length);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Audio: could not send a frame");
        }

        LogPeriod(now);
    }

    private void LogPeriod(long now)
    {
        if (_periodStartMs < 0)
        {
            _periodStartMs = now;
            return;
        }
        var elapsed = now - _periodStartMs;
        if (elapsed < StatsPeriodMs)
        {
            return;
        }
        var seconds = elapsed / 1000.0;
        _logger.LogInformation(
            "Audio {Seconds:0}s: {Frames} frames sent, {Silent} silent skipped, {Kbps:0} kbps, encode avg {EncodeMs:0.00} ms",
            seconds, _periodFrames, _periodSilentFrames, _periodBytes * 8 / 1000.0 / seconds,
            _periodFrames > 0 ? _periodEncodeMs / _periodFrames : 0);
        _periodStartMs = now;
        ResetPeriod();
    }

    private void ResetPeriod()
    {
        _periodFrames = 0;
        _periodSilentFrames = 0;
        _periodBytes = 0;
        _periodEncodeMs = 0;
    }

    internal static float Peak(float[] pcm)
    {
        var peak = 0f;
        foreach (var s in pcm)
        {
            var a = Math.Abs(s);
            if (a > peak) peak = a;
        }
        return peak;
    }

    public void Dispose()
    {
        Stop();
        _capture.FrameCaptured -= OnFrameCaptured;
    }
}
