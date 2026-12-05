using System.Runtime.InteropServices;
using System.Text;

namespace Pulso.Agent.Sensors;

/// <summary>
/// Everything about RAM, from Windows itself (no driver, no admin):
///  - PDH counters for the Task Manager breakdown (in use / modified / standby cache / free) and hard faults per second;
///  - GetPerformanceInfo for the commit charge;
///  - NtQuerySystemInformation for each process's private working set (the "Memory" column of Task Manager) and
///    hard faults, read straight from one buffer every 5 s instead of opening every process;
///  - SMBIOS type 17 for the installed modules, their rated and configured speed (EXPO/XMP on or off);
///  - NtQuerySystemInformation for the paging files (size, in use, peak) and the registry for how they are set.
/// </summary>
public sealed partial class MemoryMonitor : IDisposable
{
    private const double Gb = 1024.0 * 1024 * 1024;
    private readonly IntPtr _query;
    private readonly IntPtr _cModified, _cStandbyCore, _cStandbyNormal, _cStandbyReserve, _cFree, _cPagesIn;
    private readonly double?[] _history = new double?[120];
    private int _historyPos;
    private IntPtr _buf;
    private int _bufSize = 1 << 20;
    private readonly Dictionary<long, uint> _lastFaults = new();
    private long _lastProcTick;
    private List<RamProcess> _top = [];
    private volatile RamGame? _game;
    private RamProcess? _topOther;
    // The game's RAM over its whole run: one value per _step seconds, halved in resolution when it reaches 360.
    private long _histPid;
    private readonly List<double> _gameHist = [];
    private int _step = 10;
    private long _nextHistTick;
    private double _peak;
    private readonly List<RamModule> _modules;

    /// <summary>The speed the RAM runs at (MT/s, the slowest module), as the BIOS set it at boot: EXPO/XMP on or off.</summary>
    public int? RamSpeed => _modules.Select(m => m.ConfiguredSpeed).Where(v => v is > 0).Min();
    private readonly object _lock = new();
    private RamInfo _info = new();
    private List<PageFileInfo> _pageFiles = [];
    private string? _pageMode;
    private long _pageTick = long.MinValue / 2;
    private double? _compressed;

    public MemoryMonitor(ILogger<MemoryMonitor> log)
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) == 0)
        {
            _cModified = Add(@"\Memory\Modified Page List Bytes");
            _cStandbyCore = Add(@"\Memory\Standby Cache Core Bytes");
            _cStandbyNormal = Add(@"\Memory\Standby Cache Normal Priority Bytes");
            _cStandbyReserve = Add(@"\Memory\Standby Cache Reserve Bytes");
            _cFree = Add(@"\Memory\Free & Zero Page List Bytes");
            _cPagesIn = Add(@"\Memory\Pages Input/sec");
            PdhCollectQueryData(_query);
        }
        _buf = Marshal.AllocHGlobal(_bufSize);
        try { _modules = ReadModules(); }
        catch (Exception e) { log.LogWarning(e, "SMBIOS read failed"); _modules = []; }
        log.LogInformation("Memory modules: {Modules}", string.Join(", ", _modules.Select(m => $"{m.Slot} {m.Gb} GB {m.Type} {m.ConfiguredSpeed}/{m.RatedSpeed}")));
    }

    private IntPtr Add(string path) => PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    private double? Read(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        return PdhGetFormattedCounterValue(counter, 0x200 /* PDH_FMT_DOUBLE */, IntPtr.Zero, out var v) == 0 && v.CStatus is 0 or 1 ? v.Value : null;
    }

    public RamInfo Current { get { lock (_lock) return _info; } }

    /// <summary>Once a second. Processes are walked every 5 s (and for the game, every second it is tracked).</summary>
    public void Sample(int gamePid, double? lhmUsed)
    {
        double? used = null, total = null, avail = null, commit = null, commitLimit = null, commitPeak = null;
        var pi = new PerformanceInformation { Size = Marshal.SizeOf<PerformanceInformation>() };
        if (GetPerformanceInfo(out pi, pi.Size))
        {
            var page = (double)pi.PageSize;
            total = pi.PhysicalTotal * page / Gb;
            avail = pi.PhysicalAvailable * page / Gb;
            used = total - avail;
            commit = pi.CommitTotal * page / Gb;
            commitLimit = pi.CommitLimit * page / Gb;
            commitPeak = pi.CommitPeak * page / Gb;
            if (Environment.TickCount64 - _pageTick >= 5000)
            {
                _pageTick = Environment.TickCount64;
                try { _pageFiles = PageFiles(page); } catch { /* keep the last */ }
                try { _pageMode = PageMode(); } catch { _pageMode = null; }
            }
        }
        used ??= lhmUsed;

        double? modified = null, standby = null, free = null, pagesIn = null;
        if (_query != IntPtr.Zero && PdhCollectQueryData(_query) == 0)
        {
            modified = Read(_cModified) / Gb;
            var parts = new[] { Read(_cStandbyCore), Read(_cStandbyNormal), Read(_cStandbyReserve) };
            standby = parts.All(p => p is null) ? null : parts.Sum(p => p ?? 0) / Gb;
            free = Read(_cFree) / Gb;
            pagesIn = Read(_cPagesIn);
        }

        var now = Environment.TickCount64;
        if (now - _lastProcTick >= 5000 || gamePid != 0 && now - _lastProcTick >= 1000) WalkProcesses(gamePid, now);
        else if (gamePid == 0) _game = null;

        _history[_historyPos] = used is null ? null : Math.Round(used.Value, 2);
        _historyPos = (_historyPos + 1) % _history.Length;
        var hist = new double?[_history.Length];
        for (var i = 0; i < hist.Length; i++) hist[i] = _history[(_historyPos + i) % _history.Length];

        var info = new RamInfo
        {
            Used = R(used, 1), Total = HardwareMonitor.InstalledGb ?? R(total, 0), Available = R(avail, 2),
            Modified = R(modified, 2), Standby = R(standby, 2), Free = R(free, 2),
            Commit = R(commit, 1), CommitLimit = R(commitLimit, 1), CommitPeak = R(commitPeak, 1),
            PageFiles = _pageFiles, PageFileMode = _pageMode, Compressed = R(_compressed, 2),
            HardFaults = R(pagesIn, 0),
            Game = _game,
            TopOther = _topOther,
            Top = _top, Modules = _modules, History = hist,
        };
        lock (_lock) _info = info;
    }

    /// <summary>Hard faults per second of the game, for stutter causes (null when unknown).</summary>
    public double? GameHardFaults => _game?.HardFaults;
    public RamProcess? TopOther => _topOther;

    private static double? R(double? v, int d) => v is null || double.IsNaN(v.Value) ? null : Math.Round(v.Value, d);

    // ------------------------------------------------------------------ processes
    private void WalkProcesses(int gamePid, long now)
    {
        int status, needed;
        while ((status = NtQuerySystemInformation(5 /* SystemProcessInformation */, _buf, _bufSize, out needed)) == unchecked((int)0xC0000004))
        {
            Marshal.FreeHGlobal(_buf);
            _bufSize = Math.Max(needed + (1 << 16), _bufSize * 2);
            _buf = Marshal.AllocHGlobal(_bufSize);
        }
        if (status != 0) return;

        var dt = _lastProcTick == 0 ? 0 : (now - _lastProcTick) / 1000.0;
        var groups = new Dictionary<string, (long Bytes, int Count)>(StringComparer.OrdinalIgnoreCase);
        var faults = new Dictionary<long, uint>(_lastFaults.Count);
        RamGame? game = null;
        double? compressed = null;
        var offset = 0;
        while (true)
        {
            var p = _buf + offset;
            var next = Marshal.ReadInt32(p);
            var priv = Marshal.ReadInt64(p, 0x08);       // WorkingSetPrivateSize
            var hard = (uint)Marshal.ReadInt32(p, 0x10); // HardFaultCount
            var nameLen = (ushort)Marshal.ReadInt16(p, 0x38);
            var namePtr = Marshal.ReadIntPtr(p, 0x40);
            var pid = Marshal.ReadIntPtr(p, 0x50).ToInt64();
            var name = pid == 0 ? "Idle" : namePtr == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(namePtr, nameLen / 2);
            faults[pid] = hard;
            // the compressed store lives in the working set of «Memory Compression» (Task Manager's «Comprimida»)
            if (name == "Memory Compression") compressed = Marshal.ReadInt64(p, 0x90) / Gb;
            if (pid != 0)
            {
                groups[name] = groups.TryGetValue(name, out var g) ? (g.Bytes + priv, g.Count + 1) : (priv, 1);
                if (pid == gamePid)
                {
                    double? rate = dt > 0 && _lastFaults.TryGetValue(pid, out var prev) && hard >= prev ? (hard - prev) / dt : null;
                    game = new RamGame { Name = name, Gb = Math.Round(priv / Gb, 2), HardFaults = rate is null ? null : Math.Round(rate.Value) };
                }
            }
            if (next == 0) break;
            offset += next;
        }
        _lastFaults.Clear();
        foreach (var kv in faults) _lastFaults[kv.Key] = kv.Value;
        _compressed = compressed;
        _lastProcTick = now;
        if (gamePid != _histPid) { _histPid = gamePid; _gameHist.Clear(); _step = 10; _nextHistTick = 0; _peak = 0; }
        if (game is { Gb: { } gb })
        {
            _peak = Math.Max(_peak, gb);
            if (now >= _nextHistTick)
            {
                _gameHist.Add(gb);
                if (_gameHist.Count > 360)
                {
                    for (var k = 0; k < _gameHist.Count / 2; k++) _gameHist[k] = Math.Max(_gameHist[2 * k], _gameHist[2 * k + 1]);
                    _gameHist.RemoveRange(_gameHist.Count / 2, _gameHist.Count - _gameHist.Count / 2);
                    _step *= 2;
                }
                _nextHistTick = now + _step * 1000L;
            }
            game.Peak = Math.Round(_peak, 2);
            game.History = [.. _gameHist];
            game.Step = _step;
        }
        _game = gamePid == 0 ? null : game;
        var gameName = game?.Name;
        _topOther = groups
            .Where(kv => kv.Key is not ("Idle" or "System" or "Registry" or "Secure System" or "Memory Compression" or "svchost.exe" or "dwm.exe" or "csrss.exe")
                         && !string.Equals(kv.Key, gameName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(kv => kv.Value.Bytes)
            .Select(kv => new RamProcess { Name = kv.Key, Gb = Math.Round(kv.Value.Bytes / Gb, 2), Count = kv.Value.Count })
            .FirstOrDefault();
        _top = groups
            .Where(kv => kv.Key is not ("Idle" or "System" or "Registry" or "Secure System"))
            .OrderByDescending(kv => kv.Value.Bytes).Take(7)
            .Select(kv => new RamProcess { Name = kv.Key, Gb = Math.Round(kv.Value.Bytes / Gb, 2), Count = kv.Value.Count })
            .ToList();
    }

    // ------------------------------------------------------------------ paging files
    /// <summary>Each paging file: path, size, in use and peak (SYSTEM_PAGEFILE_INFORMATION, in pages).</summary>
    private static List<PageFileInfo> PageFiles(double page)
    {
        var list = new List<PageFileInfo>();
        var size = 4096;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            int status;
            while ((status = NtQuerySystemInformation(18 /* SystemPageFileInformation */, buf, size, out var need)) == unchecked((int)0xC0000004) && size < 1 << 20)
            {
                Marshal.FreeHGlobal(buf);
                size = Math.Max(size * 2, need);
                buf = Marshal.AllocHGlobal(size);
            }
            if (status != 0) return list;
            for (var off = 0; ;)
            {
                var p = buf + off;
                var next = Marshal.ReadInt32(p);
                var total = (uint)Marshal.ReadInt32(p, 4);
                var inUse = (uint)Marshal.ReadInt32(p, 8);
                var peak = (uint)Marshal.ReadInt32(p, 12);
                var len = (ushort)Marshal.ReadInt16(p, 16);
                var str = Marshal.ReadIntPtr(p, 24);
                var path = str == IntPtr.Zero ? "" : Marshal.PtrToStringUni(str, len / 2);
                if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
                if (total > 0) list.Add(new PageFileInfo { Path = path, Size = Math.Round(total * page / Gb, 1), Used = Math.Round(inUse * page / Gb, 2), Peak = Math.Round(peak * page / Gb, 2) });
                if (next == 0) break;
                off += next;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    /// <summary>How the paging file is set: "auto" (Windows manages every drive's), "system" (system-managed size),
    /// "custom" (a size you chose: "custom:4096-8192" MB) or "none".</summary>
    private static string? PageMode()
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
        if (k?.GetValue("PagingFiles") is not string[] files) return null;
        var entries = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        if (entries.Count == 0) return "none";
        if (entries.Any(e => e.StartsWith("?:", StringComparison.Ordinal))) return "auto";
        var parts = entries[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && int.TryParse(parts[1], out var min) && int.TryParse(parts[2], out var max) && (min > 0 || max > 0)) return $"custom:{min}-{max}";
        return "system";
    }

    // ------------------------------------------------------------------ SMBIOS modules
    private static List<RamModule> ReadModules()
    {
        const uint RSMB = 0x52534D42;
        var size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0) return [];
        var raw = new byte[size];
        if (GetSystemFirmwareTable(RSMB, 0, raw, size) == 0) return [];
        var len = BitConverter.ToInt32(raw, 4);
        var data = raw.AsSpan(8, Math.Min(len, raw.Length - 8));
        var list = new List<RamModule>();
        var i = 0;
        while (i + 4 <= data.Length)
        {
            var type = data[i];
            var hlen = data[i + 1];
            if (hlen < 4 || i + hlen > data.Length) break;
            var s = data.Slice(i, hlen).ToArray();
            // strings follow the formatted area, ending with a double NUL
            var j = i + hlen;
            var strings = new List<string>();
            var start = j;
            while (j + 1 < data.Length && !(data[j] == 0 && data[j + 1] == 0))
            {
                if (data[j] == 0) { strings.Add(Encoding.ASCII.GetString(data[start..j]).Trim()); start = j + 1; }
                j++;
            }
            if (j > start) strings.Add(Encoding.ASCII.GetString(data[start..j]).Trim());
            string? Str(int at) => at < hlen && s[at] > 0 && s[at] <= strings.Count ? strings[s[at] - 1] : null;

            if (type == 17 && hlen >= 0x17)
            {
                var sizeField = BitConverter.ToUInt16(s[0x0C..]);
                double mb = sizeField == 0x7FFF && hlen >= 0x20 ? BitConverter.ToUInt32(s[0x1C..]) & 0x7FFFFFFF
                          : (sizeField & 0x8000) != 0 ? (sizeField & 0x7FFF) / 1024.0 : sizeField;
                if (sizeField is not (0 or 0xFFFF) && mb > 0)
                {
                    var rated = BitConverter.ToUInt16(s[0x15..]);
                    int? configured = hlen >= 0x22 ? BitConverter.ToUInt16(s[0x20..]) : null;
                    list.Add(new RamModule
                    {
                        Slot = Str(0x10) ?? $"DIMM {list.Count}",
                        Gb = Math.Round(mb / 1024, 1),
                        Type = s[0x12] switch { 0x1A => "DDR4", 0x22 => "DDR5", 0x18 => "DDR3", 0x1E => "LPDDR4", 0x23 => "LPDDR5", _ => null },
                        RatedSpeed = rated is 0 or 0xFFFF ? null : rated,
                        ConfiguredSpeed = configured is 0 or 0xFFFF ? null : configured,
                        Maker = (hlen > 0x17 ? Clean(Str(0x17)) : null) ?? MakerFromPart(hlen > 0x1A ? Clean(Str(0x1A)) : null),
                        Part = hlen > 0x1A ? Clean(Str(0x1A)) : null,
                        KitSpeed = KitSpeedFromPart(hlen > 0x1A ? Clean(Str(0x1A)) : null),
                    });
                }
            }
            if (type == 127) break;
            i = j + 2;
        }
        return list;
    }

    /// <summary>Kit speed from the part number: CMH32GX5M2B6000Z30 → 6000, F5-6000J3038F16G → 6000, KF560C30 → 5600.</summary>
    private static int? KitSpeedFromPart(string? part)
    {
        if (part is null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(part, @"(?<!\d)([4-8]\d{3})(?!\d)");
        if (m.Success) return int.Parse(m.Groups[1].Value);
        m = System.Text.RegularExpressions.Regex.Match(part, @"^KF(\d{3})C", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) * 10 : null;
    }

    private static string? MakerFromPart(string? part) => part?.ToUpperInvariant() switch
    {
        null => null,
        var p when p.StartsWith("CM") => "Corsair",
        var p when p.StartsWith("F5-") || p.StartsWith("F4-") => "G.Skill",
        var p when p.StartsWith("KF") || p.StartsWith("KVR") => "Kingston",
        var p when p.StartsWith("CT") || p.StartsWith("BL") => "Crucial",
        var p when p.StartsWith("TF") || p.StartsWith("TED") || p.StartsWith("FF") => "TeamGroup",
        var p when p.StartsWith("M3") || p.StartsWith("M4") => "Samsung",
        var p when p.StartsWith("HMC") || p.StartsWith("HMA") => "SK hynix",
        _ => null,
    };

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) || s.Contains("Unknown", StringComparison.OrdinalIgnoreCase) ? null : s.Trim();

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
    }

    // ------------------------------------------------------------------ interop
    [StructLayout(LayoutKind.Explicit)]
    private struct PdhValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public int Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [LibraryImport("pdh.dll")] private static partial int PdhCollectQueryData(IntPtr query);
    [LibraryImport("pdh.dll")] private static partial int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhValue value);
    [LibraryImport("pdh.dll")] private static partial int PdhCloseQuery(IntPtr query);
    [LibraryImport("psapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetPerformanceInfo(out PerformanceInformation info, int size);
    [LibraryImport("ntdll.dll")] private static partial int NtQuerySystemInformation(int cls, IntPtr buffer, int length, out int needed);
    [LibraryImport("kernel32.dll")] private static partial uint GetSystemFirmwareTable(uint provider, uint id, [Out] byte[]? buffer, uint size);
}
