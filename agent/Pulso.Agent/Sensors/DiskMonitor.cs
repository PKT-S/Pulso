using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using Pulso.Agent.Games;

namespace Pulso.Agent.Sensors;

/// <summary>
/// The disk the game runs from (without a game, the one Windows is on):
///  - PDH's PhysicalDisk counters for reads, writes, how busy it is and how long a request takes (no driver, no admin);
///  - the game's own reads, from its process I/O counters;
///  - its model and kind, asked once of the disk itself (IOCTL_STORAGE_QUERY_PROPERTY, no access rights needed);
///  - free space from its volumes;
///  - temperature, remaining life, data written and hours on, from SMART through LibreHardwareMonitor's storage
///    support. That part is opened on its own, so a disk or a library that fails only leaves those values empty, and only
///    the disk on screen is asked, every 10 s, so a sleeping hard disk is not woken up again and again.
/// </summary>
public sealed partial class DiskMonitor : IDisposable
{
    private const int Window = 120;
    private readonly ILogger<DiskMonitor> _log;
    private readonly IntPtr _query, _cRead, _cWrite, _cIdle, _cLatency, _cRLat, _cWLat, _cQueue;
    private readonly Dictionary<int, Ring> _rings = new();
    private readonly Dictionary<int, (string? Model, string? Kind)> _ids = new();
    private readonly Ring _gameRing = new();
    private readonly object _lock = new();
    private DiskInfo? _info;

    // the game
    private int _gamePid;
    private string? _gameLetter;
    private ulong _gameLastRead;
    private long _gameLastTick;
    private double _gameTotal;

    // SMART (LibreHardwareMonitor), opened in the background
    private Computer? _smart;
    private volatile bool _smartBusy;
    /// <summary>The stutter experiment pauses SMART reads in some blocks.</summary>
    public bool PauseSmart { get; set; }
    private bool _smartOff;
    private long _smartNext;
    private readonly Dictionary<int, Health> _health = new();

    private sealed record Health(double? Temp, double? Warn, double? Life, double? Written, double? Hours);

    private sealed class Ring
    {
        public readonly double?[] Read = new double?[Window], Write = new double?[Window];
        public int Pos;
        public void Push(double? r, double? w) { Read[Pos] = r; Write[Pos] = w; Pos = (Pos + 1) % Window; }
        public double?[] Ordered(double?[] a) => [.. a[Pos..], .. a[..Pos]];
    }

    public DiskMonitor(ILogger<DiskMonitor> log)
    {
        _log = log;
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) == 0)
        {
            _cRead = Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
            _cWrite = Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
            _cIdle = Add(@"\PhysicalDisk(*)\% Idle Time");
            _cLatency = Add(@"\PhysicalDisk(*)\Avg. Disk sec/Transfer");
            _cRLat = Add(@"\PhysicalDisk(*)\Avg. Disk sec/Read");
            _cWLat = Add(@"\PhysicalDisk(*)\Avg. Disk sec/Write");
            _cQueue = Add(@"\PhysicalDisk(*)\Current Disk Queue Length");
            PdhCollectQueryData(_query);
        }
        Task.Run(OpenSmart);
    }

    public DiskInfo? Current { get { lock (_lock) return _info; } }

    private IntPtr Add(string path) => PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    private void OpenSmart()
    {
        try
        {
            var c = new Computer { IsStorageEnabled = true };
            c.Open();
            _smart = c;
            _log.LogInformation("Discos (SMART): {Disks}", string.Join(", ", c.Hardware.Select(h => $"{h.Name} {h.Identifier}")));
        }
        catch (Exception e)
        {
            _smartOff = true;
            _log.LogWarning("Salud de los discos desactivada: {Error}: {Message}", e.GetType().Name, e.Message);
        }
    }

    /// <summary>Once a second, from the live loop.</summary>
    public void Sample(int gamePid)
    {
        if (_query == IntPtr.Zero) return;
        PdhCollectQueryData(_query);
        var read = Instances(_cRead); var write = Instances(_cWrite); var idle = Instances(_cIdle); var lat = Instances(_cLatency);
        var rlat = Instances(_cRLat); var wlat = Instances(_cWLat); var queue = Instances(_cQueue);

        // "0 C:", "1 D: E:" → disk number and its letters
        var disks = new Dictionary<int, string[]>();
        foreach (var name in read.Keys)
        {
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !int.TryParse(parts[0], out var n)) continue;
            disks[n] = parts[1..];
            if (!_rings.TryGetValue(n, out var ring)) _rings[n] = ring = new Ring();
            ring.Push(Mb(read.GetValueOrDefault(name)), Mb(write.GetValueOrDefault(name)));
        }

        // the game, and the disk it runs from
        if (gamePid != _gamePid)
        {
            _gamePid = gamePid; _gameTotal = 0; _gameLastRead = 0; _gameLastTick = 0;
            Array.Clear(_gameRing.Read); _gameRing.Pos = 0;
            _gameLetter = gamePid == 0 ? null : Win32.ImagePath(gamePid) is { } path ? Path.GetPathRoot(path)?.TrimEnd('\\').ToUpperInvariant() : null;
        }
        double? gameRead = null;
        if (gamePid != 0 && GameIo(gamePid) is { } bytes)
        {
            var now = Environment.TickCount64;
            if (_gameLastTick != 0 && bytes >= _gameLastRead)
            {
                var diff = bytes - _gameLastRead;
                _gameTotal += diff / 1e9;
                gameRead = diff / 1e6 / Math.Max(0.2, (now - _gameLastTick) / 1000.0);
            }
            _gameLastRead = bytes; _gameLastTick = now;
        }
        if (gamePid != 0) _gameRing.Push(gameRead, null);

        var system = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\').ToUpperInvariant() ?? "C:";
        var letter = _gameLetter ?? system;
        if (disks.Count == 0) return;
        var num = disks.Where(d => d.Value.Contains(letter, StringComparer.OrdinalIgnoreCase)).Select(d => (int?)d.Key).FirstOrDefault() ?? disks.Keys.Min();
        var inst = $"{num} {string.Join(' ', disks[num])}";

        if (!_ids.TryGetValue(num, out var id)) _ids[num] = id = Identify(num);
        var info = new DiskInfo
        {
            Number = num, Name = id.Model, Kind = id.Kind, Letters = string.Join(' ', disks[num]),
            ForGame = _gameLetter is not null && disks[num].Contains(_gameLetter, StringComparer.OrdinalIgnoreCase),
            Read = Round(Mb(read.GetValueOrDefault(inst)), 2), Write = Round(Mb(write.GetValueOrDefault(inst)), 2),
            Busy = idle.GetValueOrDefault(inst) is { } i ? Math.Round(Math.Clamp(100 - i, 0, 100), 1) : null,
            Latency = lat.GetValueOrDefault(inst) is { } l ? Math.Round(l * 1000, 2) : null,
            ReadLatency = rlat.GetValueOrDefault(inst) is { } rl ? Math.Round(rl * 1000, 2) : null,
            WriteLatency = wlat.GetValueOrDefault(inst) is { } wl ? Math.Round(wl * 1000, 2) : null,
            Queue = queue.GetValueOrDefault(inst) is { } q ? Math.Round(q, 0) : null,
            ReadHistory = _rings[num].Ordered(_rings[num].Read).Select(v => Round(v, 2)).ToArray(),
            WriteHistory = _rings[num].Ordered(_rings[num].Write).Select(v => Round(v, 2)).ToArray(),
        };
        Space(disks[num], info);
        if (gamePid != 0)
        {
            info.GameRead = Round(gameRead, 2);
            info.GameReadTotal = Math.Round(_gameTotal, 2);
            info.GameHistory = _gameRing.Ordered(_gameRing.Read).Select(v => Round(v, 2)).ToArray();
        }

        // SMART: the disk on screen, every 10 s, off the live loop
        var tick = Environment.TickCount64;
        if (_smart is { } smart && !_smartOff && !_smartBusy && !PauseSmart && tick >= _smartNext)
        {
            _smartNext = tick + 10_000;
            _smartBusy = true;
            Task.Run(() =>
            {
                try { using (Live.AgentActivity.Time(Live.AgentActivity.Smart)) ReadSmart(smart, num); }
                finally { _smartBusy = false; }
            });
        }
        lock (_lock)
        {
            if (_health.TryGetValue(num, out var h))
            {
                info.Temp = h.Temp; info.TempWarn = h.Warn; info.Life = h.Life; info.Written = h.Written; info.Hours = h.Hours;
            }
            _info = info;
        }
    }

    private void ReadSmart(Computer smart, int number)
    {
        try
        {
            var hw = smart.Hardware.FirstOrDefault(h => h.Identifier.ToString().EndsWith("/" + number, StringComparison.Ordinal));
            if (hw is null) return;
            hw.Update();
            double? Get(SensorType t, params string[] names) =>
                names.Select(n => hw.Sensors.FirstOrDefault(s => s.SensorType == t && s.Name == n)?.Value).FirstOrDefault(v => v is not null) is { } f && !float.IsNaN(f) ? f : null;
            var temp = Get(SensorType.Temperature, "Composite Temperature", "Temperature");
            var warn = Get(SensorType.Temperature, "Warning Temperature");
            var life = Get(SensorType.Level, "Life");
            var written = Get(SensorType.Data, "Data Written");
            var hours = Get(SensorType.Factor, "Power On Hours");
            lock (_lock)
                _health[number] = new Health(temp is > 0 and < 150 ? Math.Round(temp.Value) : null, warn is > 0 and < 150 ? warn : null,
                    life is >= 0 and <= 100 ? life : null, written is > 0 ? Math.Round(written.Value / 1000, 1) : null, hours is > 0 ? hours : null);
        }
        catch (Exception e)
        {
            _smartOff = true;
            _log.LogWarning("Salud de los discos desactivada: {Error}: {Message}", e.GetType().Name, e.Message);
        }
    }

    private static void Space(string[] letters, DiskInfo info)
    {
        double free = 0, total = 0;
        foreach (var l in letters)
        {
            try
            {
                var d = new DriveInfo(l);
                if (!d.IsReady) continue;
                free += d.AvailableFreeSpace; total += d.TotalSize;
            }
            catch { /* not a volume we can read */ }
        }
        if (total > 0) { info.Free = Math.Round(free / 1e9, 1); info.Total = Math.Round(total / 1e9, 1); }
    }

    private static double? Mb(double? bytes) => bytes is { } b ? b / 1e6 : null;
    private static double? Round(double? v, int d) => v is { } x && !double.IsNaN(x) ? Math.Round(x, d) : null;

    /// <summary>Every instance of a wildcard counter, by name.</summary>
    private static unsafe Dictionary<string, double?> Instances(IntPtr counter)
    {
        var map = new Dictionary<string, double?>();
        if (counter == IntPtr.Zero) return map;
        uint size = 0, count = 0;
        if (PdhGetFormattedCounterArray(counter, 0x200, ref size, out count, IntPtr.Zero) != unchecked((int)0x800007D2) || size == 0) return map;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, 0x200, ref size, out count, buf) != 0) return map;
            var item = (CounterItem*)buf;
            for (var i = 0; i < count; i++)
            {
                var name = Marshal.PtrToStringUni(item[i].Name);
                if (name is null || name == "_Total") continue;
                map[name] = item[i].Value.CStatus is 0 or 1 ? item[i].Value.Value : null;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return map;
    }

    /// <summary>Bytes the game has read so far (files, and whatever else it reads through Windows).</summary>
    private static ulong? GameIo(int pid)
    {
        var h = OpenProcess(0x1000, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try { return GetProcessIoCounters(h, out var io) ? io.ReadTransferCount : null; }
        finally { CloseHandle(h); }
    }

    /// <summary>The disk's model and kind (NVMe, SSD or HDD), asked once; needs no access to its data.</summary>
    private static unsafe (string? Model, string? Kind) Identify(int number)
    {
        var h = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1)) return (null, null);
        try
        {
            string? model = null; string? kind = null;
            var q = stackalloc int[3];
            var buf = stackalloc byte[1024];
            q[0] = 0; q[1] = 0; // StorageDeviceProperty, PropertyStandardQuery
            if (DeviceIoControl(h, 0x2D1400, q, 12, buf, 1024, out _, IntPtr.Zero))
            {
                var productOff = *(uint*)(buf + 16);
                var bus = *(int*)(buf + 28);
                if (productOff is > 0 and < 1024) model = Marshal.PtrToStringAnsi((IntPtr)(buf + productOff))?.Trim();
                if (bus == 17) kind = "NVMe";
            }
            if (kind is null)
            {
                q[0] = 7; q[1] = 0; // StorageDeviceSeekPenaltyProperty
                var p = stackalloc byte[12];
                if (DeviceIoControl(h, 0x2D1400, q, 12, p, 12, out _, IntPtr.Zero)) kind = p[8] != 0 ? "HDD" : "SSD";
            }
            return (string.IsNullOrWhiteSpace(model) ? null : model, kind);
        }
        finally { CloseHandle(h); }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        try { _smart?.Close(); } catch { /* closing */ }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PdhValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem { public IntPtr Name; public PdhValue Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [LibraryImport("pdh.dll")] private static partial int PdhCollectQueryData(IntPtr query);
    [LibraryImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static partial int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [LibraryImport("pdh.dll")] private static partial int PdhCloseQuery(IntPtr query);
    [LibraryImport("kernel32.dll")] private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(IntPtr h);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(IntPtr h, uint code, void* input, int inSize, void* output, int outSize, out int returned, IntPtr overlapped);
}
