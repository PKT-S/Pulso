using System.Runtime.InteropServices;

namespace Pulso.Agent.Sensors;

/// <summary>
/// Which logical processors Windows has parked (\Processor Information(*)\Parking Status). On a Ryzen X3D the AMD
/// driver parks the CCD without V-Cache while a game runs, so the game stays on the V-Cache: that CCD being parked is
/// the direct sign the game is where it should be. Read with the English counter name, so it works on any Windows
/// language.
/// </summary>
public sealed partial class CoreParking : IDisposable
{
    private nint _query, _counter;
    private bool _broken;

    /// <summary>Parked flag per logical processor index (group 0), or null if the counter is not available.</summary>
    public unsafe bool[]? Read()
    {
        if (_broken) return null;
        try
        {
            if (_query == 0)
            {
                if (PdhOpenQueryW(null, 0, out _query) != 0
                    || PdhAddEnglishCounterW(_query, @"\Processor Information(*)\Parking Status", 0, out _counter) != 0)
                { _broken = true; return null; }
            }
            if (PdhCollectQueryData(_query) != 0) return null;
            uint size = 0;
            PdhGetFormattedCounterArrayW(_counter, PdhFmtLong, ref size, out _, null);
            if (size == 0 || size > 1 << 20) return null;
            var buf = new byte[size];
            fixed (byte* b = buf)
            {
                if (PdhGetFormattedCounterArrayW(_counter, PdhFmtLong, ref size, out var n, b) != 0) return null;
                var parked = new bool[64];
                var max = -1;
                for (var i = 0; i < n; i++)
                {
                    // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then CStatus (4), padding, value (LONG at +16)
                    var item = b + i * 24;
                    var name = new string(*(char**)item);
                    var comma = name.IndexOf(',');
                    if (comma < 0 || name[..comma] != "0" || !int.TryParse(name.AsSpan(comma + 1), out var lp) || lp is < 0 or > 63) continue;
                    if (*(uint*)(item + 8) != 0) continue;
                    parked[lp] = *(int*)(item + 16) != 0;
                    max = Math.Max(max, lp);
                }
                return max < 0 ? null : parked[..(max + 1)];
            }
        }
        catch { _broken = true; return null; }
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
    }

    private const uint PdhFmtLong = 0x100;
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int PdhOpenQueryW(string? source, nint user, out nint query);
    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [LibraryImport("pdh.dll")] private static partial int PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")] private static unsafe partial int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* items);
    [LibraryImport("pdh.dll")] private static partial int PdhCloseQuery(nint query);
}
