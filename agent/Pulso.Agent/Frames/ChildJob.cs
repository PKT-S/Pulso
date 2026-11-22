using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pulso.Agent.Frames;

/// <summary>
/// A Windows Job Object that kills its processes when the agent exits for any reason (crash, Task Manager
/// "End task", power button): PresentMon can never be left running on its own.
/// </summary>
internal static partial class ChildJob
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit { public long PerProcessTime, PerJobTime; public uint LimitFlags; public UIntPtr MinWs, MaxWs; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong R, W, O, RB, WB, OB; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit { public BasicLimit Basic; public IoCounters Io; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW")] private static partial IntPtr CreateJobObject(IntPtr attrs, IntPtr name);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, int size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    private static readonly IntPtr Job = Create();

    private static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
        var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
        SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<ExtendedLimit>());
        return job; // never closed: the OS closes it, and kills the children, when the agent dies
    }

    public static void Adopt(Process p)
    {
        try { AssignProcessToJobObject(Job, p.Handle); } catch { /* best effort */ }
    }
}
