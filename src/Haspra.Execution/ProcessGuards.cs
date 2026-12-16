using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Haspra.Core.Common;
using Microsoft.Win32.SafeHandles;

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

    private readonly object _handleSync = new();
    private SafeJobObjectHandle? _jobHandle;

    public string GuardKind => "WindowsJobObject";

    public WindowsJobObjectProcessGuard()
    {
        var rawHandle = CreateJobObjectW(IntPtr.Zero, null);
        if (rawHandle == IntPtr.Zero || rawHandle == new IntPtr(-1))
        {
            return;
        }

        var handle = new SafeJobObjectHandle(rawHandle);
        var info = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        var length = (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ref info, length))
        {
            handle.Dispose();
            return;
        }

        _jobHandle = handle;
    }

    public bool HasActiveJobHandle
    {
        get
        {
            lock (_handleSync)
            {
                return _jobHandle is not null && !_jobHandle.IsInvalid && !_jobHandle.IsClosed;
            }
        }
    }

    public void Attach(Process process)
    {
        lock (_handleSync)
        {
            if (_jobHandle is null || _jobHandle.IsInvalid || _jobHandle.IsClosed)
            {
                return;
            }

            try
            {
                if (process.HasExited)
                {
                    return;
                }

                _ = AssignProcessToJobObject(_jobHandle, process.Handle);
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
    }

    public void TerminateTree(Process process)
    {
        lock (_handleSync)
        {
            if (_jobHandle is not null && !_jobHandle.IsInvalid && !_jobHandle.IsClosed)
            {
                try
                {
                    _ = TerminateJobObject(_jobHandle, 1);
                }
                catch
                {
                }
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
        lock (_handleSync)
        {
            _jobHandle?.Dispose();
            _jobHandle = null;
        }
    }

    private sealed class SafeJobObjectHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobObjectHandle() : base(ownsHandle: true)
        {
        }

        public SafeJobObjectHandle(IntPtr existingHandle) : base(ownsHandle: true)
        {
            SetHandle(existingHandle);
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeJobObjectHandle hJob,
        int infoType,
        ref JobObjectExtendedLimitInformation lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeJobObjectHandle hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeJobObjectHandle hJob, uint uExitCode);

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
