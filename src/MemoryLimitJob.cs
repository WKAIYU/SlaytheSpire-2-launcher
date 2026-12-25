using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sts2Launcher.Services;

/// <summary>
/// 给游戏进程施加硬内存上限（Windows Job Object 的「进程虚拟内存上限」）。
/// 自动模式不调用；手动模式在启动游戏后对游戏进程调用 <see cref="Apply"/>。
/// 仅对当前启动的游戏进程生效，不碰游戏本体、不写存档。
/// </summary>
public static class MemoryLimitJob
{
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, JobObjectInfoType infoType,
        IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private enum JobObjectInfoType
    {
        ExtendedLimitInformation = 9
    }

    [Flags]
    private enum LimitFlags : uint
    {
        ProcessMemory = 0x00000100, // JOB_OBJECT_LIMIT_PROCESS_MEMORY
        BreakawayOk = 0x00000800    // JOB_OBJECT_LIMIT_BREAKAWAY_OK
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LargeInteger
    {
        public long QuadPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public LargeInteger PerProcessUserTimeLimit;
        public LargeInteger PerJobUserTimeLimit;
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

    /// <summary>MB 转字节；越界或非法值返回 Zero（表示不限制）。</summary>
    public static UIntPtr BytesFromMb(int mb)
    {
        if (mb <= 0) return UIntPtr.Zero;
        if (mb > 1024 * 1024) mb = 1024 * 1024; // 1 TB 封顶，防溢出与离谱值
        long bytes = (long)mb * 1024L * 1024L;
        return new UIntPtr(unchecked((ulong)bytes));
    }

    /// <summary>是否启用手动内存上限。</summary>
    public static bool IsEnabled(string? mode, int mb)
        => string.Equals(mode, "manual", StringComparison.OrdinalIgnoreCase) && mb > 0;

    /// <summary>
    /// 给进程施加虚拟内存上限。成功返回 job 句柄（调用方负责在进程退出后调用 <see cref="Close"/>），
    /// 失败返回 Zero 与原因文本，不影响游戏正常启动。
    /// </summary>
    public static (IntPtr Handle, bool Ok, string Message) Apply(Process proc, int mb)
    {
        if (!IsEnabled("manual", mb))
            return (IntPtr.Zero, false, "未启用手动内存限制");

        var hJob = CreateJobObject(IntPtr.Zero, null);
        if (hJob == IntPtr.Zero)
            return (IntPtr.Zero, false, "CreateJobObject 失败：" + LastError());

        var info = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation =
            {
                LimitFlags = (uint)(LimitFlags.ProcessMemory | LimitFlags.BreakawayOk)
            },
            ProcessMemoryLimit = BytesFromMb(mb)
        };

        int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        IntPtr p = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, p, false);
            if (!SetInformationJobObject(hJob, JobObjectInfoType.ExtendedLimitInformation, p, (uint)size))
            {
                CloseHandle(hJob);
                return (IntPtr.Zero, false, "SetInformationJobObject 失败：" + LastError());
            }
        }
        finally
        {
            Marshal.FreeHGlobal(p);
        }

        if (!AssignProcessToJobObject(hJob, proc.Handle))
        {
            CloseHandle(hJob);
            return (IntPtr.Zero, false, "AssignProcessToJobObject 失败（进程可能已在别的作业里）：" + LastError());
        }

        return (hJob, true, $"已对进程 {proc.Id} 施加 {mb} MB 虚拟内存上限");
    }

    /// <summary>关闭 job 句柄；句柄为零时安全空操作。</summary>
    public static void Close(IntPtr handle)
    {
        if (handle != IntPtr.Zero) CloseHandle(handle);
    }

    private static string LastError() => new Win32Exception(Marshal.GetLastWin32Error()).Message;
}
