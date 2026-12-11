using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FFmpeg.AutoGen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;
using CoreEncodedFrame = UzakEkran.Agent.Core.Abstractions.EncodedFrame;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// Session recorder that captures encoded video frames and events to MP4/WebM files.
/// Uses FFmpeg for container muxing.
/// </summary>
public sealed class SessionRecorder : ISessionRecorder
{
    private readonly ILogger<SessionRecorder> _logger;
    private readonly RecordingConfig _config;
    private readonly object _lock = new();

    private SessionRecorderState _state = SessionRecorderState.Idle;
    private RecordingSession? _currentSession;
    private string? _tempVideoPath;
    private string? _tempEventsPath;
    private Process? _ffmpegProcess;
    private Stream? _ffmpegStdin;
    private CancellationTokenSource? _cts;
    private Task? _ffmpegMonitorTask;
    private readonly ConcurrentQueue<CoreEncodedFrame> _frameQueue = new();
    private readonly ConcurrentQueue<RecordingEvent> _eventQueue = new();
    private Task? _frameWriterTask;
    private Task? _eventWriterTask;
    private long _framesWritten = 0;
    private long _keyFramesWritten = 0;
    private DateTime _sessionStartTime;
    private uint _rtpTimestamp = 0;

    public event Action<RecordingSession>? SessionStarted;
    public event Action<RecordingSession>? SessionStopped;
    public event Action<string>? RecordingError;

    public bool IsRecording => _state == SessionRecorderState.Recording;
    public bool IsPaused => _state == SessionRecorderState.Paused;
    public RecordingSession? CurrentSession => _currentSession;

    public SessionRecorder(
        ILogger<SessionRecorder> logger,
        IOptions<RecordingConfig> config)
    {
        _logger = logger;
        _config = config.Value;
    }

    /// <summary>
    /// Starts a new recording session.
    /// </summary>
    public async Task<RecordingSession?> StartAsync(
        string nodeId,
        int width,
        int height,
        int frameRate,
        int bitrateKbps,
        string videoCodec,
        string? peerId = null,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_state != SessionRecorderState.Idle && _state != SessionRecorderState.Stopped)
            {
                _logger.LogWarning("Recording already in progress (state: {State})", _state);
                return null;
            }

            if (!_config.Enabled)
            {
                _logger.LogInformation("Recording is disabled in configuration");
                return null;
            }
        }

        try
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // Create session
            _currentSession = new RecordingSession
            {
                SessionId = Guid.NewGuid().ToString("N"),
                NodeId = nodeId,
                PeerId = peerId,
                StartTime = DateTime.UtcNow,
                Width = width,
                Height = height,
                FrameRate = frameRate,
                BitrateKbps = bitrateKbps,
                VideoCodec = videoCodec,
                ContainerFormat = _config.ContainerFormat,
                Status = RecordingStatus.Active
            };

            _sessionStartTime = DateTime.UtcNow;
            _rtpTimestamp = 0;

            // Ensure recording directory exists
            Directory.CreateDirectory(_config.RecordingDirectory);

            // Create file paths
            var timestamp = _sessionStartTime.ToString("yyyyMMdd_HHmmss");
            var baseName = $"session_{_currentSession.SessionId}_{timestamp}";
            _tempVideoPath = Path.Combine(_config.RecordingDirectory, $"{baseName}.{_config.ContainerFormat}.tmp");
            _currentSession.VideoFilePath = Path.Combine(_config.RecordingDirectory, $"{baseName}.{_config.ContainerFormat}");
            _tempEventsPath = Path.Combine(_config.RecordingDirectory, $"{baseName}_events.json.tmp");
            _currentSession.EventsFilePath = Path.Combine(_config.RecordingDirectory, $"{baseName}_events.json");

            _logger.LogInformation("Starting recording session {SessionId}: {Width}x{Height}@{Fps}fps {Codec} {Container}",
                _currentSession.SessionId, width, height, frameRate, videoCodec, _config.ContainerFormat);

            // Start FFmpeg process for video encoding/muxing
            if (!await StartFfmpegAsync(width, height, frameRate, videoCodec))
            {
                throw new InvalidOperationException("Failed to start FFmpeg process");
            }

            // Start frame writer task
            _frameWriterTask = Task.Run(WriteFramesLoopAsync, _cts.Token);

            // Start event writer task
            _eventWriterTask = Task.Run(WriteEventsLoopAsync, _cts.Token);

            _state = SessionRecorderState.Recording;
            _framesWritten = 0;
            _keyFramesWritten = 0;

            SessionStarted?.Invoke(_currentSession);
            _logger.LogInformation("Recording session {SessionId} started successfully", _currentSession.SessionId);

            return _currentSession;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start recording session");
            RecordingError?.Invoke($"Failed to start recording: {ex.Message}");
            await CleanupAsync();
            return null;
        }
    }

    /// <summary>
    /// Stops the current recording session.
    /// </summary>
    public async Task<RecordingSession?> StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_state != SessionRecorderState.Recording && _state != SessionRecorderState.Paused)
            {
                _logger.LogWarning("No active recording to stop (state: {State})", _state);
                return null;
            }
        }

        _logger.LogInformation("Stopping recording session {SessionId}", _currentSession?.SessionId);

        try
        {
            // Signal end of frames
            _frameQueue.Enqueue(new CoreEncodedFrame { Data = Array.Empty<byte>(), IsKeyFrame = false }); // Sentinel

            // Wait for frame writer to finish
            if (_frameWriterTask != null)
            {
                await Task.WhenAny(_frameWriterTask, Task.Delay(10000, cancellationToken));
            }

            // Close FFmpeg stdin to finalize the file
            _ffmpegStdin?.Close();
            _ffmpegStdin?.Dispose();
            _ffmpegStdin = null;

            // Wait for FFmpeg to finish
            if (_ffmpegProcess != null && !_ffmpegProcess.HasExited)
            {
                await _ffmpegProcess.WaitForExitAsync(cancellationToken);
            }

            // Wait for event writer
            if (_eventWriterTask != null)
            {
                await Task.WhenAny(_eventWriterTask, Task.Delay(5000, cancellationToken));
            }

            // Finalize session
            if (_currentSession != null)
            {
                _currentSession.EndTime = DateTime.UtcNow;
                _currentSession.DurationSeconds = (_currentSession.EndTime.Value - _currentSession.StartTime).TotalSeconds;
                _currentSession.TotalFrames = _framesWritten;
                _currentSession.TotalKeyFrames = _keyFramesWritten;
                _currentSession.Status = RecordingStatus.Completed;

                // Get file size
                if (File.Exists(_currentSession.VideoFilePath))
                {
                    _currentSession.FileSizeBytes = new FileInfo(_currentSession.VideoFilePath).Length;
                }

                // Rename temp files to final names
                if (File.Exists(_tempVideoPath))
                {
                    if (File.Exists(_currentSession.VideoFilePath))
                        File.Delete(_currentSession.VideoFilePath);
                    File.Move(_tempVideoPath, _currentSession.VideoFilePath);
                }

                if (File.Exists(_tempEventsPath))
                {
                    if (File.Exists(_currentSession.EventsFilePath))
                        File.Delete(_currentSession.EventsFilePath);
                    File.Move(_tempEventsPath, _currentSession.EventsFilePath);
                }

                SessionStopped?.Invoke(_currentSession);
                _logger.LogInformation("Recording session {SessionId} stopped: {Frames} frames, {KeyFrames} keyframes, {Duration}s, {Size} bytes",
                    _currentSession.SessionId, _framesWritten, _keyFramesWritten, _currentSession.DurationSeconds, _currentSession.FileSizeBytes);
            }

            await CleanupAsync();
            _state = SessionRecorderState.Stopped;

            return _currentSession;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error stopping recording session");
            RecordingError?.Invoke($"Error stopping recording: {ex.Message}");

            if (_currentSession != null)
            {
                _currentSession.Status = RecordingStatus.Failed;
                _currentSession.ErrorMessage = ex.Message;
            }

            await CleanupAsync();
            _state = SessionRecorderState.Stopped;
            return _currentSession;
        }
    }

    /// <summary>
    /// Pauses the current recording.
    /// </summary>
    public void Pause()
    {
        lock (_lock)
        {
            if (_state == SessionRecorderState.Recording)
            {
                _state = SessionRecorderState.Paused;
                if (_currentSession != null)
                    _currentSession.Status = RecordingStatus.Paused;
                _logger.LogInformation("Recording paused");
            }
        }
    }

    /// <summary>
    /// Resumes a paused recording.
    /// </summary>
    public void Resume()
    {
        lock (_lock)
        {
            if (_state == SessionRecorderState.Paused)
            {
                _state = SessionRecorderState.Recording;
                if (_currentSession != null)
                    _currentSession.Status = RecordingStatus.Active;
                _logger.LogInformation("Recording resumed");
            }
        }
    }

    /// <summary>
    /// Queues an encoded frame for recording.
    /// </summary>
    public void EnqueueFrame(CoreEncodedFrame frame)
    {
        if (_state != SessionRecorderState.Recording)
            return;

        _frameQueue.Enqueue(frame);
    }

    /// <summary>
    /// Queues an event for recording.
    /// </summary>
    public void EnqueueEvent(RecordingEvent evt)
    {
        if (_state != SessionRecorderState.Recording && _state != SessionRecorderState.Paused)
            return;

        evt.TimestampMs = (long)(DateTime.UtcNow - _sessionStartTime).TotalMilliseconds;
        _eventQueue.Enqueue(evt);
    }

    /// <summary>
    /// Records a mouse move event.
    /// </summary>
    public void RecordMouseMove(int x, int y, long? frameNumber = null)
    {
        if (!_config.RecordInputEvents) return;
        EnqueueEvent(new MouseMoveEvent { X = x, Y = y, FrameNumber = frameNumber });
    }

    /// <summary>
    /// Records a mouse button event.
    /// </summary>
    public void RecordMouseButton(int x, int y, MouseButton button, bool isDown, long? frameNumber = null)
    {
        if (!_config.RecordInputEvents) return;
        EnqueueEvent(new MouseButtonEvent { X = x, Y = y, Button = button, IsDown = isDown, FrameNumber = frameNumber });
    }

    /// <summary>
    /// Records a mouse wheel event.
    /// </summary>
    public void RecordMouseWheel(int x, int y, int delta, long? frameNumber = null)
    {
        if (!_config.RecordInputEvents) return;
        EnqueueEvent(new MouseWheelEvent { X = x, Y = y, Delta = delta, FrameNumber = frameNumber });
    }

    /// <summary>
    /// Records a keyboard event.
    /// </summary>
    public void RecordKeyboard(ushort virtualKey, ushort scanCode, bool isDown, bool extended, string? text = null, long? frameNumber = null)
    {
        if (!_config.RecordInputEvents) return;
        EnqueueEvent(new KeyboardEvent
        {
            VirtualKey = virtualKey,
            ScanCode = scanCode,
            IsDown = isDown,
            Extended = extended,
            Text = text,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Records a clipboard event.
    /// </summary>
    public void RecordClipboard(ClipboardContentType contentType, string? preview = null, long? dataSize = null, long? frameNumber = null)
    {
        if (!_config.RecordClipboardEvents) return;
        EnqueueEvent(new ClipboardEvent
        {
            ContentType = contentType,
            Preview = preview,
            DataSize = dataSize,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Records a file transfer event.
    /// </summary>
    public void RecordFileTransfer(FileTransferAction action, string fileName, long fileSize, long transferredBytes, string? tempPath = null, long? frameNumber = null)
    {
        if (!_config.RecordFileTransferEvents) return;
        EnqueueEvent(new FileTransferEvent
        {
            Action = action,
            FileName = fileName,
            FileSize = fileSize,
            TransferredBytes = transferredBytes,
            TempPath = tempPath,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Records a Synergy screen switch event.
    /// </summary>
    public void RecordSynergySwitch(string fromScreenId, string toScreenId, string edge, int warpX, int warpY, long? frameNumber = null)
    {
        if (!_config.RecordSynergyEvents) return;
        EnqueueEvent(new SynergySwitchEvent
        {
            FromScreenId = fromScreenId,
            ToScreenId = toScreenId,
            Edge = edge,
            WarpX = warpX,
            WarpY = warpY,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Records a connection state change event.
    /// </summary>
    public void RecordConnection(ConnectionAction action, string? peerId = null, string? reason = null, long? frameNumber = null)
    {
        EnqueueEvent(new ConnectionEvent
        {
            Action = action,
            PeerId = peerId,
            Reason = reason,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Records a screen resolution change event.
    /// </summary>
    public void RecordResolutionChange(int oldWidth, int oldHeight, int newWidth, int newHeight, long? frameNumber = null)
    {
        EnqueueEvent(new ResolutionChangeEvent
        {
            OldWidth = oldWidth,
            OldHeight = oldHeight,
            NewWidth = newWidth,
            NewHeight = newHeight,
            FrameNumber = frameNumber
        });
    }

    /// <summary>
    /// Gets a list of all recorded sessions.
    /// </summary>
    public List<RecordingSession> GetRecordedSessions()
    {
        var sessions = new List<RecordingSession>();

        try
        {
            if (!Directory.Exists(_config.RecordingDirectory))
                return sessions;

            var eventFiles = Directory.GetFiles(_config.RecordingDirectory, "*_events.json");
            foreach (var eventFile in eventFiles)
            {
                try
                {
                    var json = File.ReadAllText(eventFile);
                    var timeline = JsonSerializer.Deserialize<RecordingTimeline>(json);
                    if (timeline != null)
                    {
                        var videoFile = eventFile.Replace("_events.json", $".{_config.ContainerFormat}");
                        var info = new FileInfo(videoFile);
                        sessions.Add(new RecordingSession
                        {
                            SessionId = timeline.SessionId,
                            StartTime = timeline.SessionStartTime,
                            DurationSeconds = timeline.Events.Count > 0
                                ? timeline.Events.Max(e => e.TimestampMs) / 1000.0
                                : 0,
                            VideoFilePath = videoFile,
                            EventsFilePath = eventFile,
                            FileSizeBytes = info.Exists ? info.Length : 0,
                            Status = RecordingStatus.Completed
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to parse session file {File}", eventFile);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get recorded sessions");
        }

        return sessions.OrderByDescending(s => s.StartTime).ToList();
    }

    /// <summary>
    /// Deletes a recording session.
    /// </summary>
    public bool DeleteSession(string sessionId)
    {
        try
        {
            foreach (var file in Directory.GetFiles(_config.RecordingDirectory, $"session_{sessionId}_*.{_config.ContainerFormat}"))
                File.Delete(file);
            foreach (var file in Directory.GetFiles(_config.RecordingDirectory, $"session_{sessionId}_*_events.json"))
                File.Delete(file);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete session {SessionId}", sessionId);
            return false;
        }
    }

    /// <summary>
    /// Cleans up old recordings based on retention policy.
    /// </summary>
    public int CleanupOldRecordings()
    {
        if (_config.RetentionDays <= 0)
            return 0;

        var deleted = 0;
        var cutoff = DateTime.UtcNow.AddDays(-_config.RetentionDays);

        try
        {
            var eventFiles = Directory.GetFiles(_config.RecordingDirectory, "*_events.json");
            foreach (var eventFile in eventFiles)
            {
                try
                {
                    var json = File.ReadAllText(eventFile);
                    var timeline = JsonSerializer.Deserialize<RecordingTimeline>(json);
                    if (timeline != null && timeline.SessionStartTime < cutoff)
                    {
                        DeleteSession(timeline.SessionId);
                        deleted++;
                    }
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to cleanup old recordings");
        }

        if (deleted > 0)
            _logger.LogInformation("Cleaned up {Count} old recording sessions", deleted);

        return deleted;
    }

    private async Task<bool> StartFfmpegAsync(int width, int height, int frameRate, string videoCodec)
    {
        try
        {
            // Build FFmpeg command line
            // Input: raw H.264/VP8/VP9 frames from stdin
            // Output: MP4/WebM container

            var codec = videoCodec.Equals("h264", StringComparison.OrdinalIgnoreCase) ? "h264"
                : videoCodec.Equals("vp8", StringComparison.OrdinalIgnoreCase) ? "vp8"
                : videoCodec.Equals("vp9", StringComparison.OrdinalIgnoreCase) ? "vp9"
                : videoCodec.Equals("av1", StringComparison.OrdinalIgnoreCase) ? "av1"
                : "h264";

            var containerFormat = _config.ContainerFormat.Equals("webm", StringComparison.OrdinalIgnoreCase) ? "webm" : "mp4";
            var muxerOptions = containerFormat == "mp4" ? "-movflags +faststart -frag_duration 1000000" : "";

            var ffmpegArgs = $"-y -f {codec} -r {frameRate} -i pipe:0 " +
                            $"-c:v copy " +
                            $"{muxerOptions} " +
                            $"\"{_tempVideoPath}\"";

            _logger.LogDebug("FFmpeg command: ffmpeg {Args}", ffmpegArgs);

            var psi = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                Arguments = ffmpegArgs,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            _ffmpegProcess = Process.Start(psi);
            if (_ffmpegProcess == null)
            {
                _logger.LogError("Failed to start FFmpeg process");
                return false;
            }

            _ffmpegStdin = _ffmpegProcess.StandardInput.BaseStream;

            // Monitor FFmpeg stderr for errors
            _ffmpegMonitorTask = Task.Run(async () =>
            {
                try
                {
                    using var reader = _ffmpegProcess.StandardError;
                    string? line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        _logger.LogTrace("FFmpeg: {Line}", line);
                        if (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("Error", StringComparison.OrdinalIgnoreCase))
                        {
                            _logger.LogWarning("FFmpeg error: {Line}", line);
                        }
                    }
                }
                catch (Exception ex) when (!_cts!.Token.IsCancellationRequested)
                {
                    _logger.LogError(ex, "FFmpeg monitor error");
                }
            }, _cts.Token);

            // Give FFmpeg a moment to initialize
            await Task.Delay(500, _cts.Token);

            if (_ffmpegProcess.HasExited)
            {
                var error = await _ffmpegProcess.StandardError.ReadToEndAsync();
                _logger.LogError("FFmpeg exited immediately: {Error}", error);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start FFmpeg");
            return false;
        }
    }

    private async Task WriteFramesLoopAsync()
    {
        try
        {
            while (!_cts!.Token.IsCancellationRequested)
            {
                if (_frameQueue.TryDequeue(out var frame))
                {
                    // Sentinel frame (empty data) signals end of stream
                    if (frame.Data == null || frame.Data.Length == 0)
                        break;

                    if (_state != SessionRecorderState.Recording)
                        continue;

                    try
                    {
                        // Write frame data to FFmpeg stdin
                        await _ffmpegStdin!.WriteAsync(frame.Data, 0, frame.Data.Length, _cts.Token);
                        await _ffmpegStdin.FlushAsync(_cts.Token);

                        _framesWritten++;
                        if (frame.IsKeyFrame)
                            _keyFramesWritten++;
                    }
                    catch (ObjectDisposedException)
                    {
                        // Stream closed, exit loop
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error writing frame to FFmpeg");
                        break;
                    }
                }
                else
                {
                    await Task.Delay(1, _cts.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Frame writer loop error");
        }
    }

    private async Task WriteEventsLoopAsync()
    {
        var events = new List<RecordingEvent>();
        var flushInterval = TimeSpan.FromSeconds(5);
        var lastFlush = DateTime.UtcNow;

        try
        {
            using var fileStream = new FileStream(_tempEventsPath!, FileMode.Create, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(fileStream);

            // Write opening of JSON array
            await writer.WriteLineAsync("[");
            await writer.FlushAsync();

            bool firstEvent = true;

            while (!_cts!.Token.IsCancellationRequested)
            {
                bool hasEvents = false;

                while (_eventQueue.TryDequeue(out var evt))
                {
                    events.Add(evt);
                    hasEvents = true;

                    // Serialize event
                    var json = JsonSerializer.Serialize(evt, new JsonSerializerOptions
                    {
                        WriteIndented = false
                    });

                    if (!firstEvent)
                        await writer.WriteLineAsync(",");
                    await writer.WriteAsync("  " + json);
                    firstEvent = false;
                }

                // Periodic flush
                if (hasEvents || DateTime.UtcNow - lastFlush > flushInterval)
                {
                    await writer.FlushAsync();
                    lastFlush = DateTime.UtcNow;
                }

                await Task.Delay(100, _cts.Token);
            }

            // Close JSON array
            await writer.WriteLineAsync();
            await writer.WriteLineAsync("]");
            await writer.FlushAsync();

            _logger.LogDebug("Events timeline written: {Count} events", events.Count);
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event writer loop error");
        }
    }

    private async Task CleanupAsync()
    {
        _cts?.Cancel();

        if (_ffmpegProcess != null)
        {
            try
            {
                if (!_ffmpegProcess.HasExited)
                {
                    _ffmpegStdin?.Close();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _ffmpegProcess.WaitForExitAsync(cts.Token);
                }
            }
            catch { }
            _ffmpegProcess.Dispose();
            _ffmpegProcess = null;
        }

        _ffmpegStdin?.Dispose();
        _ffmpegStdin = null;

        _cts?.Dispose();
        _cts = null;

        // Clear queues
        while (_frameQueue.TryDequeue(out _)) { }
        while (_eventQueue.TryDequeue(out _)) { }
    }

    public void Dispose()
    {
        if (_state == SessionRecorderState.Recording || _state == SessionRecorderState.Paused)
        {
            try
            {
                StopAsync().GetAwaiter().GetResult();
            }
            catch { }
        }

        CleanupAsync().GetAwaiter().GetResult();
    }
}

/// <summary>
/// Internal recorder state.
/// </summary>
internal enum SessionRecorderState
{
    Idle,
    Recording,
    Paused,
    Stopped
}