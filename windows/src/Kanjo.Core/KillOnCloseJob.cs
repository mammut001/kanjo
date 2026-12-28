using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kanjo.Core;

/// <summary>
/// Win32 作业对象（<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>）：放进去的进程（以及它们再开的子进程）
/// 在作业句柄关闭时被系统杀掉。应用被强杀 / 崩溃时句柄随进程一起关闭，CLI 子进程就不会留在后台。
/// 只用于 <see cref="ProcessRunner"/> 启动的短命 CLI 子进程；更新器、浏览器登录页这类要活过应用的进程不要放进来。
/// 非 Windows 上 <see cref="Shared"/> 为 null，什么也不做。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class KillOnCloseJob : IDisposable
{
    private static readonly Lazy<KillOnCloseJob?> SharedJob = new(() => TryCreate());
    private static readonly Lazy<KillOnCloseJob?> SharedBackgroundJob = new(() => TryCreate(background: true));

    private IntPtr _handle;

    private KillOnCloseJob(IntPtr handle) => _handle = handle;

    /// <summary>进程共享的作业（应用活着期间一直在；应用退出时系统关掉句柄，里面的子进程随之结束）。非 Windows 或创建失败为 null。</summary>
    public static KillOnCloseJob? Shared => OperatingSystem.IsWindows() ? SharedJob.Value : null;

    /// <summary>
    /// 同 <see cref="Shared"/>，但里面的进程都是「低于正常」优先级（Mac 的 <c>QualityOfService.background</c>）：
    /// 用户没在等的 CLI 运行只用空闲的 CPU，不和前台程序抢。它们再开的子进程（git）也一样。
    /// </summary>
    public static KillOnCloseJob? SharedBackground => OperatingSystem.IsWindows() ? SharedBackgroundJob.Value : null;

    /// <summary>创建一个新作业；失败返回 null。</summary>
    public static KillOnCloseJob? TryCreate(bool background = false)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var handle = NativeMethods.CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
            if (handle == IntPtr.Zero) return null;
            var info = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new NativeMethods.JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                        | (background ? NativeMethods.JOB_OBJECT_LIMIT_PRIORITY_CLASS : 0),
                    PriorityClass = background ? NativeMethods.BELOW_NORMAL_PRIORITY_CLASS : 0,
                },
            };
            if (!NativeMethods.SetInformationJobObject(handle, NativeMethods.JobObjectExtendedLimitInformation,
                    ref info, (uint)Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            {
                NativeMethods.CloseHandle(handle);
                return null;
            }
            return new KillOnCloseJob(handle);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>把进程放进作业。失败（已退出、权限不够、已在不允许嵌套的作业里）返回 false，进程照常运行。</summary>
    public bool TryAssign(Process process)
    {
        var handle = _handle;
        if (handle == IntPtr.Zero) return false;
        try
        {
            return NativeMethods.AssignProcessToJobObject(handle, process.Handle);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero) NativeMethods.CloseHandle(handle);
    }

    private static class NativeMethods
    {
        internal const int JobObjectExtendedLimitInformation = 9;
        internal const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
        internal const uint JOB_OBJECT_LIMIT_PRIORITY_CLASS = 0x00000020;
        internal const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
        internal static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, IntPtr lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpInfo, uint cbInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr hObject);
    }
}
