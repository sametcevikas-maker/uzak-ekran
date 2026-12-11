using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// Session replayer for playing back recorded sessions with synchronized events.
/// </summary>
public sealed class SessionReplayer : ISessionReplayer
{
    private readonly ILogger<SessionReplayer> _logger;
    private readonly RecordingConfig _config;

    private CancellationTokenSource? _cts;
    private Task? _playbackTask;
    private RecordingSession? _currentSession;
    private RecordingTimeline? _timeline;
    private DateTime _playbackStartTime;
    private double _playbackSpeed = 1.0;
    private bool _paused;
    private long _currentEventIndex = 0;

    public event Action<double>? PlaybackProgress; // 0.0 to 1.0
    public event Action<RecordingEvent>? EventReplayed;
    public event Action? PlaybackCompleted;
    public event Action<string>? PlaybackError;

    public bool IsPlaying => _playbackTask != null && !_playbackTask.IsCompleted;
    public bool IsPaused => _paused;
    public double PlaybackSpeed
    {
        get => _playbackSpeed;
        set => _playbackSpeed = Math.Clamp(value, 0.1, 10.0);
    }
    public RecordingSession? CurrentSession => _currentSession;

    public SessionReplayer(
        ILogger<SessionReplayer> logger,
        IOptions<RecordingConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    /// <summary>
    /// Loads a recording session for playback.
    /// </summary>
    public async Task<bool> LoadAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        try
        {
            var eventsFile = Path.Combine(_config.RecordingDirectory, $"session_{sessionId}_*_events.json");
            var matches = Directory.GetFiles(_config.RecordingDirectory, $"session_{sessionId}_*_events.json");
            if (matches.Length == 0)
            {
                _logger.LogError("Events file not found for session {SessionId}", sessionId);
                return false;
            }

            eventsFile = matches[0];
            var videoFile = eventsFile.Replace("_events.json", $".{_config.ContainerFormat}");

            if (!File.Exists(videoFile))
            {
                _logger.LogError("Video file not found for session {SessionId}", sessionId);
                return false;
            }

            var json = await File.ReadAllTextAsync(eventsFile, cancellationToken);
            _timeline = JsonSerializer.Deserialize<RecordingTimeline>(json);

            if (_timeline == null)
            {
                _logger.LogError("Failed to parse timeline for session {SessionId}", sessionId);
                return false;
            }

            _currentSession = new RecordingSession
            {
                SessionId = sessionId,
                VideoFilePath = videoFile,
                EventsFilePath = eventsFile,
                StartTime = _timeline.SessionStartTime,
                DurationSeconds = _timeline.Events.Count > 0
                    ? _timeline.Events.Max(e => e.TimestampMs) / 1000.0
                    : 0,
                Status = RecordingStatus.Completed
            };

            _currentEventIndex = 0;
            _logger.LogInformation("Loaded session {SessionId}: {EventCount} events, {Duration}s",
                sessionId, _timeline.Events.Count, _currentSession.DurationSeconds);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load session {SessionId}", sessionId);
            PlaybackError?.Invoke($"Failed to load session: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Starts playback of the loaded session.
    /// </summary>
    public async Task StartPlaybackAsync(CancellationToken cancellationToken = default)
    {
        if (_timeline == null || _currentSession == null)
        {
            _logger.LogError("No session loaded for playback");
            return;
        }

        if (IsPlaying)
        {
            _logger.LogWarning("Playback already in progress");
            return;
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _paused = false;
        _playbackStartTime = DateTime.UtcNow;
        _currentEventIndex = 0;

        _playbackTask = Task.Run(PlaybackLoopAsync, _cts.Token);

        _logger.LogInformation("Started playback of session {SessionId}", _currentSession.SessionId);
    }

    /// <summary>
    /// Pauses playback.
    /// </summary>
    public void Pause()
    {
        _paused = true;
        _logger.LogDebug("Playback paused");
    }

    /// <summary>
    /// Resumes playback.
    /// </summary>
    public void Resume()
    {
        _paused = false;
        _logger.LogDebug("Playback resumed");
    }

    /// <summary>
    /// Stops playback.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts != null)
        {
            _cts.Cancel();
            if (_playbackTask != null)
            {
                await Task.WhenAny(_playbackTask, Task.Delay(2000));
            }
            _cts.Dispose();
            _cts = null;
        }
        _playbackTask = null;
        _logger.LogInformation("Playback stopped");
    }

    /// <summary>
    /// Seeks to a specific time in the playback.
    /// </summary>
    public void Seek(double timeSeconds)
    {
        if (_timeline == null) return;

        var targetMs = (long)(timeSeconds * 1000);
        _currentEventIndex = _timeline.Events
            .TakeWhile(e => e.TimestampMs <= targetMs)
            .Count();

        // Adjust playback start time to account for seek
        var elapsed = DateTime.UtcNow - _playbackStartTime;
        var targetElapsed = TimeSpan.FromMilliseconds(targetMs / _playbackSpeed);
        _playbackStartTime = DateTime.UtcNow - (elapsed - targetElapsed);

        _logger.LogDebug("Seeked to {Time}s (event index {Index})", timeSeconds, _currentEventIndex);
    }

    /// <summary>
    /// Gets the video file path for external player playback.
    /// </summary>
    public string? GetVideoFilePath()
    {
        return _currentSession?.VideoFilePath;
    }

    /// <summary>
    /// Gets the events timeline for external processing.
    /// </summary>
    public RecordingTimeline? GetTimeline()
    {
        return _timeline;
    }

    /// <summary>
    /// Exports events to a simplified format for analysis.
    /// </summary>
    public async Task<string> ExportEventsAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        if (_timeline == null)
            throw new InvalidOperationException("No session loaded");

        var export = new
        {
            SessionId = _timeline.SessionId,
            SessionStartTime = _timeline.SessionStartTime,
            DurationSeconds = _currentSession?.DurationSeconds ?? 0,
            Events = _timeline.Events.Select(e => new
            {
                e.TimestampMs,
                e.EventType,
                e.FrameNumber,
                Data = e // Full event data
            })
        };

        var json = JsonSerializer.Serialize(export, new JsonSerializerOptions
        {
            WriteIndented = true
        });

        await File.WriteAllTextAsync(outputPath, json, cancellationToken);
        _logger.LogInformation("Exported events to {Path}", outputPath);

        return outputPath;
    }

    private async Task PlaybackLoopAsync()
    {
        try
        {
            if (_timeline == null) return;

            var totalEvents = _timeline.Events.Count;
            var lastProgressReport = DateTime.MinValue;

            while (!_cts!.Token.IsCancellationRequested && _currentEventIndex < totalEvents)
            {
                if (_paused)
                {
                    await Task.Delay(100, _cts.Token);
                    continue;
                }

                var now = DateTime.UtcNow;
                var elapsedMs = (long)((now - _playbackStartTime).TotalMilliseconds * _playbackSpeed);

                // Process all events that should have occurred by now
                while (_currentEventIndex < totalEvents)
                {
                    var evt = _timeline.Events[(int)_currentEventIndex];
                    if (evt.TimestampMs > elapsedMs)
                        break;

                    EventReplayed?.Invoke(evt);
                    _currentEventIndex++;
                }

                // Report progress periodically
                if (now - lastProgressReport > TimeSpan.FromMilliseconds(100))
                {
                    var progress = _currentSession!.DurationSeconds > 0
                        ? Math.Min(1.0, elapsedMs / (_currentSession.DurationSeconds * 1000.0))
                        : (_currentEventIndex / (double)totalEvents);
                    PlaybackProgress?.Invoke(progress);
                    lastProgressReport = now;
                }

                await Task.Delay(10, _cts.Token);
            }

            // Process any remaining events
            while (_currentEventIndex < totalEvents)
            {
                var evt = _timeline.Events[(int)_currentEventIndex];
                EventReplayed?.Invoke(evt);
                _currentEventIndex++;
            }

            PlaybackProgress?.Invoke(1.0);
            PlaybackCompleted?.Invoke();
            _logger.LogInformation("Playback completed for session {SessionId}", _currentSession?.SessionId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Playback cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Playback error");
            PlaybackError?.Invoke($"Playback error: {ex.Message}");
        }
    }

    public void Dispose()
    {
        try
        {
            StopAsync().GetAwaiter().GetResult();
        }
        catch { }
    }
}