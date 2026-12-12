using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UzakEkran.Agent.Mesh;

/// <summary>Runs meshd until it exits or the run is cancelled.</summary>
public interface IMeshdLauncher
{
    /// <summary>Runs <paramref name="fileName"/>; returns its exit code (or -1 when cancelled).</summary>
    Task<int> RunAsync(string fileName, IReadOnlyList<string> args, Action<string> onOutput, CancellationToken cancellationToken);
}

/// <summary>
/// Starts meshd as a child process. On Windows the process is put in a job object
/// that is closed with the agent, so meshd (and its Wintun adapter) never outlives it.
/// </summary>
public sealed class ProcessMeshdLauncher : IMeshdLauncher
{
    public async Task<int> RunAsync(string fileName, IReadOnlyList<string> args, Action<string> onOutput, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(fileName) ?? AppContext.BaseDirectory,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
        if (!process.Start())
        {
            throw new InvalidOperationException($"{fileName} did not start");
        }
        if (OperatingSystem.IsWindows())
        {
            KillOnAgentExit.Add(process);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or OperationCanceledException)
            {
            }
            return -1;
        }
    }

    /// <summary>A job object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, held for the agent's lifetime.</summary>
    private static class KillOnAgentExit
    {
        private static readonly Lazy<IntPtr> Job = new(Create);

        public static void Add(Process process)
        {
            var job = Job.Value;
            if (job != IntPtr.Zero)
            {
                AssignProcessToJobObject(job, process.Handle);
            }
        }

        private static IntPtr Create()
        {
            var job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                // 9 = JobObjectExtendedLimitInformation
                return SetInformationJobObject(job, 9, ptr, (uint)size) ? job : IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    }
}
