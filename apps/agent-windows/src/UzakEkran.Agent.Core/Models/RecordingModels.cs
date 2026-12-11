using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Core.Models;

/// <summary>
/// Session recording configuration.
/// </summary>
public class RecordingConfig
{
    /// <summary>
    /// Gets or sets a value indicating whether session recording is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the directory to store recordings.
    /// </summary>
    public string RecordingDirectory { get; set; } = @"C:\ProgramData\UzakEkran\Recordings";

    /// <summary>
    /// Gets or sets the container format: "mp4" or "webm".
    /// </summary>
    public string ContainerFormat { get; set; } = "mp4";

    /// <summary>
    /// Gets or sets the video codec for recording (h264, vp8, vp9, av1).
    /// </summary>
    public string VideoCodec { get; set; } = "h264";

    /// <summary>
    /// Gets or sets a value indicating whether to include audio in recording (future).
    /// </summary>
    public bool IncludeAudio { get; set; } = false;

    /// <summary>
    /// Gets or sets the maximum recording duration per file (0 = unlimited).
    /// </summary>
    public int MaxDurationMinutes { get; set; } = 60;

    /// <summary>
    /// Gets or sets the maximum file size per recording (0 = unlimited).
    /// </summary>
    public long MaxFileSizeBytes { get; set; } = 2L * 1024 * 1024 * 1024; // 2GB

    /// <summary>
    /// Gets or sets a value indicating whether to auto-start recording on connection.
    /// </summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to record input events (mouse, keyboard).
    /// </summary>
    public bool RecordInputEvents { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to record clipboard events.
    /// </summary>
    public bool RecordClipboardEvents { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to record file transfer events.
    /// </summary>
    public bool RecordFileTransferEvents { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether to record Synergy/KVM screen switches.
    /// </summary>
    public bool RecordSynergyEvents { get; set; } = true;

    /// <summary>
    /// Gets or sets the retention period in days (0 = keep forever).
    /// </summary>
    public int RetentionDays { get; set; } = 30;
}

/// <summary>
/// Recording session metadata.
/// </summary>
public class RecordingSession
{
    /// <summary>
    /// Gets or sets the unique session ID.
    /// </summary>
    public string SessionId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// Gets or sets the node ID that was recorded.
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the remote peer ID (if connected).
    /// </summary>
    public string? PeerId { get; set; }

    /// <summary>
    /// Gets or sets the session start time (UTC).
    /// </summary>
    public DateTime StartTime { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets or sets the session end time (UTC).
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Gets or sets the video resolution width.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the video resolution height.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Gets or sets the video frame rate.
    /// </summary>
    public int FrameRate { get; set; }

    /// <summary>
    /// Gets or sets the video bitrate in kbps.
    /// </summary>
    public int BitrateKbps { get; set; }

    /// <summary>
    /// Gets or sets the video codec used.
    /// </summary>
    public string VideoCodec { get; set; } = "h264";

    /// <summary>
    /// Gets or sets the container format.
    /// </summary>
    public string ContainerFormat { get; set; } = "mp4";

    /// <summary>
    /// Gets or sets the path to the video file.
    /// </summary>
    public string VideoFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the path to the events timeline file (JSON).
    /// </summary>
    public string EventsFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the total duration in seconds.
    /// </summary>
    public double DurationSeconds { get; set; }

    /// <summary>
    /// Gets or sets the total frames recorded.
    /// </summary>
    public long TotalFrames { get; set; }

    /// <summary>
    /// Gets or sets the total keyframes recorded.
    /// </summary>
    public long TotalKeyFrames { get; set; }

    /// <summary>
    /// Gets or sets the file size in bytes.
    /// </summary>
    public long FileSizeBytes { get; set; }

    /// <summary>
    /// Gets or sets the recording status.
    /// </summary>
    public RecordingStatus Status { get; set; } = RecordingStatus.Active;

    /// <summary>
    /// Gets or sets the error message if status is Failed.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets the tags for categorization.
    /// </summary>
    public List<string> Tags { get; set; } = new();
}

/// <summary>
/// Recording status enumeration.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RecordingStatus
{
    /// <summary>
    /// Recording is currently active.
    /// </summary>
    Active,

    /// <summary>
    /// Recording is paused.
    /// </summary>
    Paused,

    /// <summary>
    /// Recording completed successfully.
    /// </summary>
    Completed,

    /// <summary>
    /// Recording failed.
    /// </summary>
    Failed,

    /// <summary>
    /// Recording was cancelled.
    /// </summary>
    Cancelled
}

/// <summary>
/// Base class for all recorded events.
/// </summary>
public abstract class RecordingEvent
{
    /// <summary>
    /// Gets or sets the event timestamp relative to session start (milliseconds).
    /// </summary>
    public long TimestampMs { get; set; }

    /// <summary>
    /// Gets the event type identifier.
    /// </summary>
    public abstract string EventType { get; }

    /// <summary>
    /// Gets or sets the optional frame number associated with this event.
    /// </summary>
    public long? FrameNumber { get; set; }
}

/// <summary>
/// Mouse move event.
/// </summary>
public class MouseMoveEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "MouseMove";

    /// <summary>
    /// Gets or sets the X coordinate.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Gets or sets the Y coordinate.
    /// </summary>
    public int Y { get; set; }
}

/// <summary>
/// Mouse button event.
/// </summary>
public class MouseButtonEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "MouseButton";

    /// <summary>
    /// Gets or sets the X coordinate.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Gets or sets the Y coordinate.
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Gets or sets the mouse button.
    /// </summary>
    public MouseButton Button { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the button is down.
    /// </summary>
    public bool IsDown { get; set; }
}

/// <summary>
/// Mouse wheel event.
/// </summary>
public class MouseWheelEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "MouseWheel";

    /// <summary>
    /// Gets or sets the X coordinate.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Gets or sets the Y coordinate.
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Gets or sets the wheel delta.
    /// </summary>
    public int Delta { get; set; }
}

/// <summary>
/// Keyboard event.
/// </summary>
public class KeyboardEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "Keyboard";

    /// <summary>
    /// Gets or sets the virtual key code.
    /// </summary>
    public ushort VirtualKey { get; set; }

    /// <summary>
    /// Gets or sets the scan code.
    /// </summary>
    public ushort ScanCode { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the key is down.
    /// </summary>
    public bool IsDown { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the key is extended.
    /// </summary>
    public bool Extended { get; set; }

    /// <summary>
    /// Gets or sets the text input (for text input events).
    /// </summary>
    public string? Text { get; set; }
}

/// <summary>
/// Clipboard event.
/// </summary>
public class ClipboardEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "Clipboard";

    /// <summary>
    /// Gets or sets the content type.
    /// </summary>
    public ClipboardContentType ContentType { get; set; }

    /// <summary>
    /// Gets or sets the preview text.
    /// </summary>
    public string? Preview { get; set; }

    /// <summary>
    /// Gets or sets the data size.
    /// </summary>
    public long? DataSize { get; set; }
}

/// <summary>
/// Clipboard content type.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClipboardContentType
{
    /// <summary>
    /// Text content.
    /// </summary>
    Text,

    /// <summary>
    /// Image content.
    /// </summary>
    Image,

    /// <summary>
    /// File list content.
    /// </summary>
    Files,

    /// <summary>
    /// HTML content.
    /// </summary>
    Html,

    /// <summary>
    /// RTF content.
    /// </summary>
    Rtf
}

/// <summary>
/// File transfer event.
/// </summary>
public class FileTransferEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "FileTransfer";

    /// <summary>
    /// Gets or sets the transfer action.
    /// </summary>
    public FileTransferAction Action { get; set; }

    /// <summary>
    /// Gets or sets the file name.
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the file size.
    /// </summary>
    public long FileSize { get; set; }

    /// <summary>
    /// Gets or sets the transferred bytes.
    /// </summary>
    public long TransferredBytes { get; set; }

    /// <summary>
    /// Gets or sets the temporary file path.
    /// </summary>
    public string? TempPath { get; set; }
}

/// <summary>
/// File transfer action.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileTransferAction
{
    /// <summary>
    /// Transfer started.
    /// </summary>
    Start,

    /// <summary>
    /// Transfer in progress.
    /// </summary>
    Progress,

    /// <summary>
    /// Transfer completed.
    /// </summary>
    Complete,

    /// <summary>
    /// Transfer cancelled.
    /// </summary>
    Cancel,

    /// <summary>
    /// Transfer error.
    /// </summary>
    Error
}

/// <summary>
/// Synergy/KVM screen switch event.
/// </summary>
public class SynergySwitchEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "SynergySwitch";

    /// <summary>
    /// Gets or sets the source screen ID.
    /// </summary>
    public string FromScreenId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the target screen ID.
    /// </summary>
    public string ToScreenId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the edge crossed (left, right, top, bottom).
    /// </summary>
    public string Edge { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the warp X coordinate.
    /// </summary>
    public int WarpX { get; set; }

    /// <summary>
    /// Gets or sets the warp Y coordinate.
    /// </summary>
    public int WarpY { get; set; }
}

/// <summary>
/// Connection state change event.
/// </summary>
public class ConnectionEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "Connection";

    /// <summary>
    /// Gets or sets the connection action.
    /// </summary>
    public ConnectionAction Action { get; set; }

    /// <summary>
    /// Gets or sets the peer ID.
    /// </summary>
    public string? PeerId { get; set; }

    /// <summary>
    /// Gets or sets the reason.
    /// </summary>
    public string? Reason { get; set; }
}

/// <summary>
/// Connection action.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionAction
{
    /// <summary>
    /// Connected.
    /// </summary>
    Connected,

    /// <summary>
    /// Disconnected.
    /// </summary>
    Disconnected,

    /// <summary>
    /// Reconnecting.
    /// </summary>
    Reconnecting,

    /// <summary>
    /// Failed.
    /// </summary>
    Failed
}

/// <summary>
/// Screen resolution change event.
/// </summary>
public class ResolutionChangeEvent : RecordingEvent
{
    /// <inheritdoc />
    public override string EventType => "ResolutionChange";

    /// <summary>
    /// Gets or sets the old width.
    /// </summary>
    public int OldWidth { get; set; }

    /// <summary>
    /// Gets or sets the old height.
    /// </summary>
    public int OldHeight { get; set; }

    /// <summary>
    /// Gets or sets the new width.
    /// </summary>
    public int NewWidth { get; set; }

    /// <summary>
    /// Gets or sets the new height.
    /// </summary>
    public int NewHeight { get; set; }
}

/// <summary>
/// Recording events timeline container.
/// </summary>
public class RecordingTimeline
{
    /// <summary>
    /// Gets or sets the session ID.
    /// </summary>
    public string SessionId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the session start time.
    /// </summary>
    public DateTime SessionStartTime { get; set; }

    /// <summary>
    /// Gets or sets the events.
    /// </summary>
    public List<RecordingEvent> Events { get; set; } = new();

    /// <summary>
    /// Gets or sets the metadata.
    /// </summary>
    public Dictionary<string, object> Metadata { get; set; } = new();
}

