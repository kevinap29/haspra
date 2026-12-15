using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Haspra.Core.Common;

namespace Haspra.Execution;

public sealed class PlatformProcessGuardFactory : IProcessGuardFactory
{
    public string GuardKind =>
        OperatingSystem.IsWindows()
            ? "WindowsJobObject"
            : OperatingSystem.IsMacOS()
                ? "MacOsProcessTree"
                : "LinuxProcessTree";

    public IProcessGuard CreatePerProcessGuard()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsJobObjectProcessGuard();
        }

        return new PosixProcessTreeGuard();
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsJobObjectProcessGuard : IProcessGuard
{
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private IntPtr _jobHandle;

    public string GuardKind => "WindowsJobObject";

    public WindowsJobObjectProcessGuard()
    {
        _jobHandle = CreateJobObjectW(IntPtr.Zero, null);
        if (_jobHandle == IntPtr.Zero)
        {
            return;
        }

        var info = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        var length = (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        if (!SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformationClass, ref info, length))
        {
            CloseHandle(_jobHandle);
            _jobHandle = IntPtr.Zero;
        }
    }

    public bool HasActiveJobHandle => Volatile.Read(ref _jobHandle) != IntPtr.Zero;

    public void Attach(Process process)
    {
        var handle = Volatile.Read(ref _jobHandle);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (process.HasExited)
            {
                return;
            }

            _ = AssignProcessToJobObject(handle, process.Handle);
        }
        catch (InvalidOperationException)
        {
            // Process exited between HasExited check and Handle access
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Process already exited or handle unavailable
        }
    }

    public void TerminateTree(Process process)
    {
        var handle = Volatile.Read(ref _jobHandle);
        if (handle != IntPtr.Zero)
        {
            try
            {
                _ = TerminateJobObject(handle, 1);
            }
            catch
            {
            }
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _jobHandle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            _ = CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int infoType,
        ref JobObjectExtendedLimitInformation lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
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
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}

public sealed class PosixProcessTreeGuard : IProcessGuard
{
    private const int SigKill = 9;
    private int _attachedPid;

    public string GuardKind => OperatingSystem.IsMacOS() ? "MacOsProcessTree" : "LinuxProcessTree";

    public void Attach(Process process)
    {
        try
        {
            _attachedPid = process.Id;
        }
        catch
        {
            _attachedPid = 0;
        }
    }

    public void TerminateTree(Process process)
    {
        var pid = _attachedPid;
        if (pid <= 0)
        {
            try { pid = process.Id; } catch { pid = 0; }
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }

        // Only signal the POSIX process group if the child is its own process group leader
        // (avoids ever signaling the parent Haspra / test runner process group).
        if (pid > 0 && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            try
            {
                var pgid = GetPgid(pid);
                if (pgid == pid)
                {
                    _ = PosixKill(-pgid, SigKill);
                }
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
    }

    [DllImport("libc", EntryPoint = "getpgid", SetLastError = true)]
    private static extern int GetPgid(int pid);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);
}
