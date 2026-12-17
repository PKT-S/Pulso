using System.Runtime.InteropServices;

namespace Pulso.Agent.Sensors;

/// <summary>
/// How much of the graphics card each program uses (\GPU Engine(*)\Utilization Percentage, the counters Task Manager
/// shows): per program, its busiest kind of engine (3D, copy, video…), as Task Manager does. Read once a second while a
/// game runs, to tell when Chrome or Discord (hardware acceleration) take the card from the game. English counter
/// names, so it works on any Windows language.
/// </summary>
public sealed partial class GpuEngines : IDisposable
{
    private nint _query, _counter;
    private bool _broken;

    /// <summary>% of the graphics card per process id (≥ 0.5 %), or null if the counters are not there.</summary>
    public unsafe Dictionary<int, float>? Read()
    {
        if (_broken) return null;
        try
        {
            if (_query == 0)
            {
                if (PdhOpenQueryW(null, 0, out _query) != 0
                    || PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) != 0)
                { _broken = true; return null; }
            }
            if (PdhCollectQueryData(_query) != 0) return null;
            uint size = 0;
            PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out _, null);
            if (size == 0 || size > 1 << 22) return null;
            var buf = new byte[size];
            fixed (byte* b = buf)
            {
                if (PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out var n, b) != 0) return null;
                // per process and kind of engine, the sum of that kind's engines
                var sums = new Dictionary<(int, string), double>();
                for (var i = 0; i < n; i++)
                {
                    // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, CStatus (4), padding, value (double at +16)
                    var item = b + i * 24;
                    if (*(uint*)(item + 8) != 0) continue;
                    var v = *(double*)(item + 16);
                    if (!(v > 0)) continue;
                    if (Parse(new string(*(char**)item)) is not { } key) continue;
                    sums[key] = sums.GetValueOrDefault(key) + v;
                }
                var byPid = new Dictionary<int, float>();
                foreach (var ((pid, _), v) in sums)
                    if (v >= 0.5) byPid[pid] = (float)Math.Min(100, Math.Max(byPid.GetValueOrDefault(pid), v));
                return byPid;
            }
        }
        catch { _broken = true; return null; }
    }

    /// <summary>"pid_1234_luid_0x0_0xD1B5_phys_0_eng_0_engtype_3D" → (1234, "3D").</summary>
    internal static (int Pid, string Type)? Parse(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        var end = instance.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(instance.AsSpan(4, end - 4), out var pid) || pid <= 0) return null;
        var t = instance.LastIndexOf("_engtype_", StringComparison.Ordinal);
        return (pid, t < 0 ? "" : instance[(t + 9)..]);
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }

    private const uint PdhFmtDouble = 0x200;
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int PdhOpenQueryW(string? source, nint user, out nint query);
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial int PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")] private static unsafe partial int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial int PdhCloseQuery(nint query);
}
