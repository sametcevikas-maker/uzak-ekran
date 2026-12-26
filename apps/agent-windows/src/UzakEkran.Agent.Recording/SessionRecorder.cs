using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Abstractions;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Recording;

/// <summary>
/// Writes the frames the panel is sent to a file on a thread of its own, so that a slow disk
/// never holds back the picture. It records only what a viewer gets: while nobody is connected
/// the recording pauses, and after a while it ends.
/// </summary>
public sealed class SessionRecorder : ISessionRecorder, IDisposable
{
    /// <summary>
    /// A connected viewer gets at least a frame a second (CapturerVideoSource), so after this
    /// long without one nobody is connected.
    /// </summary>
    internal static readonly TimeSpan PauseAfter = TimeSpan.FromSeconds(3);

    /// <summary>How long a viewer who dropped out, or locked the phone, may take to come back.</summary>
    internal static readonly TimeSpan EndAfter = TimeSpan.FromMinutes(2);

    /// <summary>A recording ends rather than fill the disk Windows runs on.</summary>
    internal const long MinFreeBytes = 2L << 30;

    /// <summary>More than this waiting for the disk (minutes of video) means that it does not keep up.</summary>
    private const long MaxQueuedBytes = 64 << 20;

    private static readonly TimeSpan HousekeepingInterval = TimeSpan.FromSeconds(5);

    private enum Kind { Frame, Start, Stop, Close }

    private readonly record struct Item(Kind Kind, string Codec = "", byte[]? Frame = null, uint Elapsed = 0);

    private readonly string _folder;
    private readonly ILogger<SessionRecorder> _logger;
    private readonly Func<TimeSpan> _now;
    private readonly Func<string, long?> _freeBytes;
    private readonly BlockingCollection<Item> _queue = new();
    private readonly Thread _thread;
    private long _queuedBytes;
    private volatile bool _wanted; // between Start and Stop: frames are worth queueing
    private volatile bool _overflow;
    private int _disposed;

    // Written by the thread; _state under the lock, for State.
    private readonly object _lock = new();
    private RecordingState _state = new(0, On: false, Running: false, 0);
    private TimeSpan _lastFrameAt;
    private RecordingFile? _file;
    private long _time; // of the last frame, in 1/90000 s
    private string? _saved;
    private TimeSpan _checkedAt;

    /// <summary>Creates the recorder. It finishes what a crash left behind and then waits for <see cref="Start"/>.</summary>
    public SessionRecorder(IOptions<RecordingConfig> config, ILogger<SessionRecorder> logger)
        : this(config.Value.RecordingDirectory, logger, null, null)
    {
    }

    /// <summary>For tests: with a clock and a disk of their own.</summary>
    internal SessionRecorder(string folder, ILogger<SessionRecorder> logger, Func<TimeSpan>? now, Func<string, long?>? freeBytes)
    {
        _folder = Path.GetFullPath(folder);
        _logger = logger;
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
        _freeBytes = freeBytes ?? FreeBytes;
        _thread = new Thread(Run) { IsBackground = true, Name = "Recording", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <inheritdoc />
    public event Action? StateChanged;

    /// <inheritdoc />
    public RecordingState State
    {
        get
        {
            lock (_lock)
            {
                return _state with { ElapsedMs = _state.On ? EndTime() / (Container.Clock / 1000) : _state.ElapsedMs };
            }
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _wanted = true;
        _queue.Add(new Item(Kind.Start));
    }

    /// <inheritdoc />
    public void Stop()
    {
        _wanted = false;
        if (Volatile.Read(ref _disposed) == 0) _queue.Add(new Item(Kind.Stop));
    }

    /// <inheritdoc />
    public void AddFrame(string codec, byte[] frame, uint elapsed)
    {
        if (!_wanted || _overflow) return;
        if (Interlocked.Add(ref _queuedBytes, frame.Length) > MaxQueuedBytes)
        {
            _overflow = true;
        }
        _queue.Add(new Item(Kind.Frame, codec, frame, elapsed));
    }

    /// <summary>Ends a recording that is on, and saves it.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _wanted = false;
        _queue.Add(new Item(Kind.Close));
        _thread.Join(TimeSpan.FromSeconds(10));
    }

    private void Run()
    {
        FinishLeftovers();
        while (true)
        {
            var got = _queue.TryTake(out var item, _state.On ? 500 : Timeout.Infinite);
            try
            {
                if (got && item.Kind == Kind.Frame) Interlocked.Add(ref _queuedBytes, -item.Frame!.Length);
                if (got) Handle(item);
                if (_state.On) CheckOnRecording();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Recording failed");
                End(RecordingEnd.Failed);
            }
            if (got && item.Kind == Kind.Close) return;
        }
    }

    private void FinishLeftovers()
    {
        try
        {
            var finished = RecordingFile.FinishLeftovers(_folder, (id, ex) => _logger.LogWarning(ex, "Could not finish the interrupted recording {Id}", id));
            if (finished > 0) _logger.LogInformation("Finished {Count} interrupted recordings", finished);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not look for interrupted recordings in {Folder}", _folder);
        }
    }

    private void Handle(Item item)
    {
        switch (item.Kind)
        {
            case Kind.Start when !_state.On:
                (_saved, _time, _lastFrameAt, _checkedAt, _overflow) = (null, 0, _now(), _now(), false);
                _wanted = true; // the end of a recording just before this one may have cleared it
                Change(new RecordingState(_state.Number + 1, On: true, Running: false, 0));
                PrepareFolder(_folder);
                if (_freeBytes(_folder) < MinFreeBytes)
                {
                    End(RecordingEnd.DiskFull);
                    break;
                }
                _logger.LogInformation("Recording started, in {Folder}", _folder);
                break;
            case Kind.Stop:
                End(RecordingEnd.Stopped);
                break;
            case Kind.Close:
                End(RecordingEnd.AgentClosed);
                break;
            case Kind.Frame when _state.On:
                Write(item);
                break;
        }
    }

    private void Write(Item item)
    {
        if (_file != null && !string.Equals(_file.Codec, item.Codec, StringComparison.OrdinalIgnoreCase))
        {
            // A new viewer whose browser takes another codec: the recording goes on in a second file.
            Save();
        }
        if (_file == null)
        {
            var file = RecordingFile.Create(_folder, item.Codec, DateTime.UtcNow)
                ?? throw new NotSupportedException($"Codec {item.Codec} cannot be recorded");
            lock (_lock) (_file, _time) = (file, 0);
        }

        // A session's first frame does not know the time since the session before it. That gap is left out.
        var time = !_file.Started ? 0 : item.Elapsed > 0 ? _time + item.Elapsed : EndTime();
        if (!_file.Add(item.Frame!, time)) return;
        lock (_lock)
        {
            _time = time;
            _lastFrameAt = _now();
        }
        if (!_state.Running) Change(_state with { Running = true });
    }

    private void CheckOnRecording()
    {
        var now = _now();
        var idle = now - _lastFrameAt;
        if (_overflow)
        {
            _logger.LogError("Recording ended: the disk does not keep up");
            End(RecordingEnd.Failed);
        }
        else if (idle > EndAfter)
        {
            End(RecordingEnd.NoViewer);
        }
        else if (idle > PauseAfter && _state.Running)
        {
            Change(_state with { Running = false });
        }
        else if (now - _checkedAt > HousekeepingInterval)
        {
            _checkedAt = now;
            _file?.Flush();
            if (_freeBytes(_folder) < MinFreeBytes) End(RecordingEnd.DiskFull);
        }
    }

    /// <summary>The recording's length now: the last frame counts for as long as it has been the picture.</summary>
    private long EndTime()
    {
        if (_file is not { Started: true }) return 0;
        var shown = _now() - _lastFrameAt;
        return _time + (long)(Math.Clamp(shown.TotalSeconds, 0, PauseAfter.TotalSeconds) * Container.Clock);
    }

    private void Save()
    {
        var file = _file;
        if (file == null) return;
        var end = EndTime();
        lock (_lock) _file = null;
        var info = file.Finish(end);
        if (info == null) return;
        _saved = info.Id;
        _logger.LogInformation("Recording {Id} saved: {Seconds:0} s, {Megabytes:0.0} MB, {Width}x{Height} {MimeType}",
            info.Id, info.DurationMs / 1000.0, info.SizeBytes / 1048576.0, info.Width, info.Height, info.MimeType);
    }

    private void End(RecordingEnd reason)
    {
        if (!_state.On) return;
        _wanted = false;
        var length = State.ElapsedMs;
        try
        {
            Save();
        }
        catch (Exception ex)
        {
            // The agent's next start tries again (FinishLeftovers).
            _logger.LogError(ex, "Could not save the recording");
            reason = RecordingEnd.Failed;
        }
        _logger.LogInformation("Recording ended: {Reason}", reason);
        Change(_state with { On = false, Running = false, ElapsedMs = length, End = reason, Saved = _saved });
    }

    private void Change(RecordingState state)
    {
        lock (_lock) _state = state;
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not report the state of the recording");
        }
    }

    private static long? FreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null; // a network folder: not known
        }
    }

    /// <summary>
    /// Creates the folder so that other Windows accounts on the computer cannot watch the
    /// recordings. A folder that somebody chose and that exists already keeps its rights.
    /// </summary>
    private static void PrepareFolder(string folder)
    {
        var isDefault = string.Equals(folder, Path.GetFullPath(new RecordingConfig().RecordingDirectory), StringComparison.OrdinalIgnoreCase);
        var directory = new DirectoryInfo(folder);
        if (!OperatingSystem.IsWindows())
        {
            directory.Create();
            return;
        }
        if (directory.Exists && !isDefault) return;

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var user = WindowsIdentity.GetCurrent();
        foreach (var account in new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            user.User!,
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        if (directory.Exists) directory.SetAccessControl(security);
        else directory.Create(security);
    }
}
