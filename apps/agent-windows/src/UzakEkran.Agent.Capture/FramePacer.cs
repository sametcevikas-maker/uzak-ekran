using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UzakEkran.Agent.Capture;

/// <summary>
/// Paces a loop to a fixed rate. Each <see cref="Wait"/> sleeps until the next tick of a fixed
/// schedule, so the time the loop body takes and a late wake-up do not add up.
/// </summary>
/// <remarks>
/// Windows wakes ordinary waits (Task.Delay, WaitOne) on a 15.6 ms clock. A loop that waits
/// "33 ms minus the work" after every frame therefore runs slower than asked. A high-resolution
/// waitable timer (Windows 10 1803+) wakes within about a millisecond, without raising the
/// timer resolution of the process as timeBeginPeriod does.
/// </remarks>
internal sealed class FramePacer : IDisposable
{
    // Always give up the CPU for a moment, also when the loop is behind its schedule.
    private const double MinWaitMs = 1;

    private readonly double _intervalMs;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HighResolutionTimer? _timer = HighResolutionTimer.TryCreate();
    private double _dueMs;

    public FramePacer(double framesPerSecond)
    {
        _intervalMs = 1000.0 / Math.Max(1, framesPerSecond);
    }

    /// <summary>False when Windows has no high-resolution timer; waits then end on the 15.6 ms clock.</summary>
    public bool IsHighResolution => _timer != null;

    /// <summary>Waits for the next tick. Returns false when cancelled.</summary>
    public bool Wait(CancellationToken cancellationToken)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        _dueMs = NextDue(_dueMs, now, _intervalMs);
        var waitMs = Math.Max(MinWaitMs, _dueMs - now);
        if (_timer != null)
        {
            _timer.Wait(waitMs, cancellationToken);
        }
        else
        {
            cancellationToken.WaitHandle.WaitOne((int)Math.Ceiling(waitMs));
        }
        return !cancellationToken.IsCancellationRequested;
    }

    /// <summary>
    /// The tick after <paramref name="dueMs"/>. A loop less than one interval late keeps the
    /// schedule and catches up; one further behind (a still screen, a stall) starts a new
    /// schedule at <paramref name="nowMs"/> instead of racing through the missed ticks.
    /// </summary>
    internal static double NextDue(double dueMs, double nowMs, double intervalMs)
    {
        var next = dueMs + intervalMs;
        return nowMs - next >= intervalMs ? nowMs : next;
    }

    public void Dispose() => _timer?.Dispose();

    private sealed class HighResolutionTimer : WaitHandle
    {
        private const uint CreateWaitableTimerHighResolution = 0x00000002;
        private const uint TimerAllAccess = 0x001F0003;

        // [timer, cancellation]; kept to avoid an allocation per frame.
        private readonly WaitHandle[] _handles = new WaitHandle[2];

        private HighResolutionTimer(SafeWaitHandle handle)
        {
            SafeWaitHandle = handle;
            _handles[0] = this;
        }

        public static HighResolutionTimer? TryCreate()
        {
            var handle = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, CreateWaitableTimerHighResolution, TimerAllAccess);
            if (!handle.IsInvalid)
            {
                return new HighResolutionTimer(handle);
            }
            handle.Dispose();
            return null;
        }

        public void Wait(double milliseconds, CancellationToken cancellationToken)
        {
            // Negative = relative, in 100 ns units.
            var dueTime = -(long)(milliseconds * TimeSpan.TicksPerMillisecond);
            if (!SetWaitableTimer(SafeWaitHandle, in dueTime, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                cancellationToken.WaitHandle.WaitOne((int)Math.Ceiling(milliseconds));
                return;
            }
            _handles[1] = cancellationToken.WaitHandle;
            WaitAny(_handles);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint desiredAccess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long dueTime, int period,
            IntPtr completionRoutine, IntPtr completionArgument, [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}
