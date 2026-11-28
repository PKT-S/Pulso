using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pulso;

/// <summary>
/// Keeps Pulso off the cores games want. On a Ryzen X3D with two CCDs (7950X3D, 7900X3D, 9950X3D…) one CCD has
/// the 3D V-Cache and the game runs there; Pulso's processes are pinned to the other CCD so they never take time or
/// cache from the game. The V-Cache CCD is found from the hardware (the L3 that is larger than the others), not from
/// the CPU's name; on any other CPU nothing changes.
/// Two locks: the affinity mask, and the process's default CPU Sets (what Windows' Game Mode uses). The second one
/// matters: LibreHardwareMonitor pins its thread to each core in turn to read it, and on Windows 11 that drops the
/// process's affinity mask; CPU Sets stay, and a thread that pins itself only overrides them while it is pinned.
/// </summary>
public static partial class OffVcache
{
    private static readonly Lazy<ulong> Mask = new(() => { try { return OtherCores(); } catch { return 0; } });
    /// <summary>The logical processors without the V-Cache (0 on CPUs without it), worked out once.</summary>
    public static ulong Other => Mask.Value;

    /// <summary>Keeps the current process off the V-Cache cores. Returns the mask applied, or 0 if none.</summary>
    public static ulong Apply()
    {
        using var me = Process.GetCurrentProcess();
        return Apply(me);
    }

    /// <summary>Keeps <paramref name="p"/> (this process or one it started) off the V-Cache cores.</summary>
    public static ulong Apply(Process p)
    {
        var mask = Mask.Value;
        if (mask == 0) return 0;
        try { p.ProcessorAffinity = (nint)(long)mask; } catch { /* gone already, or not ours */ }
        try { SetCpuSets(p.Handle, mask); } catch { }
        return mask;
    }

    /// <summary>Puts another process (by handle with PROCESS_SET_LIMITED_INFORMATION) on the cores without V-Cache,
    /// or back to all cores with <paramref name="off"/> = false. Returns whether Windows accepted it.</summary>
    public static unsafe bool MoveOff(nint process, bool off)
    {
        var mask = Mask.Value;
        if (mask == 0) return false;
        if (!off) return SetProcessDefaultCpuSets(process, null, 0);
        return SetCpuSets(process, mask);
    }

    /// <summary>The process's default CPU Sets: the ids of the logical processors in <paramref name="mask"/> (group 0).</summary>
    private static unsafe bool SetCpuSets(nint process, ulong mask)
    {
        uint len = 0;
        GetSystemCpuSetInformation(null, 0, ref len, process, 0);
        if (len == 0 || len > 1 << 20) return false;
        var buf = new byte[len];
        var ids = new List<uint>();
        fixed (byte* p = buf)
        {
            if (!GetSystemCpuSetInformation(p, len, ref len, process, 0)) return false;
            for (uint off = 0; off + 16 <= len;)
            {
                var rec = p + off;
                var size = *(uint*)rec;
                if (size == 0) break;
                // SYSTEM_CPU_SET_INFORMATION: Size, Type (0 = CpuSetInformation), then Id at 8, Group at 12,
                // LogicalProcessorIndex at 14.
                if (*(int*)(rec + 4) == 0 && *(ushort*)(rec + 12) == 0 && rec[14] < 64 && (mask >> rec[14] & 1) != 0)
                    ids.Add(*(uint*)(rec + 8));
                off += size;
            }
        }
        if (ids.Count == 0) return false;
        var arr = ids.ToArray();
        fixed (uint* a = arr) return SetProcessDefaultCpuSets(process, a, (uint)arr.Length);
    }

    /// <summary>The logical processors outside the largest L3, when the L3s differ in size (0 otherwise).</summary>
    public static unsafe ulong OtherCores()
    {
        const int RelationCache = 2;
        uint len = 0;
        GetLogicalProcessorInformationEx(RelationCache, null, ref len);
        if (len == 0 || len > 1 << 20) return 0;
        var buf = new byte[len];
        fixed (byte* p = buf)
        {
            if (!GetLogicalProcessorInformationEx(RelationCache, p, ref len)) return 0;
            var l3 = new List<(uint Size, ulong Mask)>();
            for (uint off = 0; off + 56 <= len;)
            {
                var rec = p + off;
                var size = *(uint*)(rec + 4);
                if (size == 0) break;
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX + CACHE_RELATIONSHIP: Level at 8, CacheSize at 12,
                // GroupCount at 38, GroupMask[0] (KAFFINITY Mask, WORD Group) at 40.
                if (*(int*)rec == RelationCache && rec[8] == 3 && *(ushort*)(rec + 48) == 0)
                    l3.Add((*(uint*)(rec + 12), *(ulong*)(rec + 40)));
                off += size;
            }
            if (l3.Count < 2) return 0;
            var big = l3.MaxBy(c => c.Size);
            if (l3.All(c => c.Size == big.Size)) return 0; // no V-Cache CCD (or both have it)
            ulong rest = 0;
            foreach (var c in l3) if (c.Mask != big.Mask) rest |= c.Mask;
            return rest & ~big.Mask;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetSystemCpuSetInformation(byte* info, uint length, ref uint returned, nint process, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetProcessDefaultCpuSets(nint process, uint* ids, uint count);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetLogicalProcessorInformationEx(int relation, byte* buffer, ref uint length);
}
