using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Interface for session recording functionality.
/// Implementations handle video frame recording and event timeline management.
/// </summary>
public interface ISessionRecorder : IDisposable
{
    /// <summary>
    /// Event raised when a recording session starts.
    /// </summary>
    event Action<RecordingSession>? SessionStarted;

    /// <summary>
    /// Event raised when a recording session stops.
    /// </summary>
    event Action<RecordingSession>? SessionStopped;

    /// <summary>
    /// Event raised when a recording error occurs.
    /// </summary>
    event Action<string>? RecordingError;

    /// <summary>
    /// Gets whether a recording is currently in progress.
    /// </summary>
    bool IsRecording { get; }

    /// <summary>
    /// Gets whether the current recording is paused.
    /// </summary>
    bool IsPaused { get; }

    /// <summary>
    /// Gets the current recording session, if any.
    /// </summary>
    RecordingSession? CurrentSession { get; }

    /// <summary>
    /// Starts a new recording session.
    /// </summary>
    /// <param name="nodeId">Local node ID.</param>
    /// <param name="width">Video width.</param>
    /// <param name="height">Video height.</param>
    /// <param name="frameRate">Video frame rate.</param>
    /// <param name="bitrateKbps">Video bitrate in kbps.</param>
    /// <param name="videoCodec">Video codec (h264, vp8, vp9, av1).</param>
    /// <param name="peerId">Optional remote peer ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created recording session, or null if failed.</returns>
    Task<RecordingSession?> StartAsync(
        string nodeId,
        int width,
        int height,
        int frameRate,
        int bitrateKbps,
        string videoCodec,
        string? peerId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops the current recording session.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The completed recording session, or null if none was active.</returns>
    Task<RecordingSession?> StopAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses the current recording.
    /// </summary>
    void Pause();

    /// <summary>
    /// Resumes a paused recording.
    /// </summary>
    void Resume();

    /// <summary>
    /// Queues an encoded frame for recording.
    /// </summary>
    /// <param name="frame">The encoded frame to record.</param>
    void EnqueueFrame(EncodedFrame frame);

    /// <summary>
    /// Queues an event for recording.
    /// </summary>
    /// <param name="evt">The event to record.</param>
    void EnqueueEvent(RecordingEvent evt);

    /// <summary>
    /// Records a mouse move event.
    /// </summary>
    void RecordMouseMove(int x, int y, long? frameNumber = null);

    /// <summary>
    /// Records a mouse button event.
    /// </summary>
    void RecordMouseButton(int x, int y, MouseButton button, bool isDown, long? frameNumber = null);

    /// <summary>
    /// Records a mouse wheel event.
    /// </summary>
    void RecordMouseWheel(int x, int y, int delta, long? frameNumber = null);

    /// <summary>
    /// Records a keyboard event.
    /// </summary>
    void RecordKeyboard(ushort virtualKey, ushort scanCode, bool isDown, bool extended, string? text = null, long? frameNumber = null);

    /// <summary>
    /// Records a clipboard event.
    /// </summary>
    void RecordClipboard(ClipboardContentType contentType, string? preview = null, long? dataSize = null, long? frameNumber = null);

    /// <summary>
    /// Records a file transfer event.
    /// </summary>
    void RecordFileTransfer(FileTransferAction action, string fileName, long fileSize, long transferredBytes, string? tempPath = null, long? frameNumber = null);

    /// <summary>
    /// Records a Synergy screen switch event.
    /// </summary>
    void RecordSynergySwitch(string fromScreenId, string toScreenId, string edge, int warpX, int warpY, long? frameNumber = null);

    /// <summary>
    /// Records a connection state change event.
    /// </summary>
    void RecordConnection(ConnectionAction action, string? peerId = null, string? reason = null, long? frameNumber = null);

    /// <summary>
    /// Records a screen resolution change event.
    /// </summary>
    void RecordResolutionChange(int oldWidth, int oldHeight, int newWidth, int newHeight, long? frameNumber = null);

    /// <summary>
    /// Gets a list of all recorded sessions.
    /// </summary>
    List<RecordingSession> GetRecordedSessions();

    /// <summary>
    /// Deletes a recording session.
    /// </summary>
    bool DeleteSession(string sessionId);

    /// <summary>
    /// Cleans up old recordings based on retention policy.
    /// </summary>
    int CleanupOldRecordings();
}

/// <summary>
/// Interface for session playback functionality.
/// </summary>
public interface ISessionReplayer : IDisposable
{
    /// <summary>
    /// Event raised with playback progress (0.0 to 1.0).
    /// </summary>
    event Action<double>? PlaybackProgress;

    /// <summary>
    /// Event raised when an event is replayed.
    /// </summary>
    event Action<RecordingEvent>? EventReplayed;

    /// <summary>
    /// Event raised when playback completes.
    /// </summary>
    event Action? PlaybackCompleted;

    /// <summary>
    /// Event raised when a playback error occurs.
    /// </summary>
    event Action<string>? PlaybackError;

    /// <summary>
    /// Gets whether playback is in progress.
    /// </summary>
    bool IsPlaying { get; }

    /// <summary>
    /// Gets whether playback is paused.
    /// </summary>
    bool IsPaused { get; }

    /// <summary>
    /// Gets or sets the playback speed (0.1x to 10x).
    /// </summary>
    double PlaybackSpeed { get; set; }

    /// <summary>
    /// Gets the current session being played back.
    /// </summary>
    RecordingSession? CurrentSession { get; }

    /// <summary>
    /// Loads a recording session for playback.
    /// </summary>
    Task<bool> LoadAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts playback of the loaded session.
    /// </summary>
    Task StartPlaybackAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Pauses playback.
    /// </summary>
    void Pause();

    /// <summary>
    /// Resumes playback.
    /// </summary>
    void Resume();

    /// <summary>
    /// Stops playback.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Seeks to a specific time in the playback.
    /// </summary>
    void Seek(double timeSeconds);

    /// <summary>
    /// Gets the video file path for external player playback.
    /// </summary>
    string? GetVideoFilePath();

    /// <summary>
    /// Gets the events timeline for external processing.
    /// </summary>
    RecordingTimeline? GetTimeline();

    /// <summary>
    /// Exports events to a simplified format for analysis.
    /// </summary>
    Task<string> ExportEventsAsync(string outputPath, CancellationToken cancellationToken = default);
}