using System;

namespace UzakEkran.Agent.Core.Models;

/// <summary>Agent:Recording settings.</summary>
public class RecordingConfig
{
    /// <summary>False hides recording from the panel.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Where the recordings are kept.</summary>
    public string RecordingDirectory { get; set; } = @"C:\ProgramData\UzakEkran\Recordings";
}

/// <summary>A finished recording.</summary>
public sealed record RecordingInfo
{
    /// <summary>Its name without extension, such as 20261225-231500 (UTC start).</summary>
    public required string Id { get; init; }

    /// <summary>When it started (UTC).</summary>
    public required DateTime StartedAt { get; init; }

    /// <summary>Its length.</summary>
    public required long DurationMs { get; init; }

    /// <summary>The picture's width when it started.</summary>
    public required int Width { get; init; }

    /// <summary>The picture's height when it started.</summary>
    public required int Height { get; init; }

    /// <summary>video/mp4 or video/webm.</summary>
    public required string MimeType { get; init; }

    /// <summary>The file's size.</summary>
    public long SizeBytes { get; init; }
}

/// <summary>Why a recording ended.</summary>
public enum RecordingEnd
{
    /// <summary>The panel stopped it.</summary>
    Stopped,

    /// <summary>Nobody was connected any more, so there was no picture to record.</summary>
    NoViewer,

    /// <summary>The disk is (nearly) full.</summary>
    DiskFull,

    /// <summary>The file could not be written.</summary>
    Failed,

    /// <summary>The agent closed.</summary>
    AgentClosed,
}

/// <summary>What the panel is told about recording.</summary>
/// <param name="Number">Counts the recordings since the agent started; 0 before the first.</param>
/// <param name="On">Started and not yet stopped.</param>
/// <param name="Running">Pictures are being written now; false before the first one and while nobody is connected.</param>
/// <param name="ElapsedMs">The length recorded so far.</param>
/// <param name="End">Why the last recording ended; null while one is on and before the first.</param>
/// <param name="Saved">The last recording's id; null when it ended before its first picture.</param>
public sealed record RecordingState(int Number, bool On, bool Running, long ElapsedMs, RecordingEnd? End = null, string? Saved = null);
