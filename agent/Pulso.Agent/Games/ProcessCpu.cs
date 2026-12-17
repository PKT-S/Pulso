using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pulso.Agent.Games;

/// <summary>
/// CPU use of every other program, a few times a second while a game runs, from one system call (no Process objects).
/// Keeps what each program normally uses during the session, so a stutter can name the one that was clearly above
/// its normal at that moment, and the session can say which programs are busier when stutters happen than otherwise.
/// Memory is fixed: one reusable native buffer and a short ring of recent samples.
/// </summary>
public sealed unsafe partial class ProcessCpu : IDisposable
{
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "", "Idle", "System", "Registry", "Memory Compression", "Secure System" };
    private const int Recent = 24;

    private byte* _buf;
    private int _bufLen = 1 << 20;
    private Dictionary<long, (long Cpu, string Name)> _last = []; // by pid ^ create time
    private long _lastQpc;
    private readonly object _lock = new();

    /// <summary>One interval: the share of a core each program used between the two times (programs ≥ 1 % only).</summary>
    public sealed record Sample(long From, long To, Dictionary<string, float> Pct);
    private readonly Queue<Sample> _recent = new();

    // Session baseline: sum and sum of squares of each program's share per interval, over every interval.
    private readonly Dictionary<string, (double Sum, double Sq)> _base = new(StringComparer.OrdinalIgnoreCase);
    private long _samples;
    // At stutters: sum of each program's share in the interval of the stutter, and how often it was flagged.
    private readonly Dictionary<string, (double Sum, int Flagged)> _atHitch = new(StringComparer.OrdinalIgnoreCase);
    private int _hitches;
    // The graphics card (Sensors.GpuEngines, once a second): each program's share now, its sum over the session, and
    // the sum at stutters (the second before each one).
    private Dictionary<int, string> _pidNames = [];
    private Dictionary<string, float> _gpuNow = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _gpuBase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _gpuAtHitch = new(StringComparer.OrdinalIgnoreCase);
    private long _gpuSamples;

    /// <summary>The busiest other program in the last interval.</summary>
    public (string Name, double PctOfCore)? Top { get; private set; }

    /// <summary>Every program's share of one core in the last interval (≥ 1 %).</summary>
    public IReadOnlyDictionary<string, float> Last { get; private set; } = new Dictionary<string, float>();

    /// <summary>Called with every program seen in each scan (pid, name), for the experiment that moves apps.</summary>
    public event Action<IReadOnlyList<(int Pid, string Name)>>? Scanned;

    public ProcessCpu() => _buf = (byte*)NativeMemory.Alloc((nuint)_bufLen);

    /// <summary>Also each program's memory and I/O (for the process log; the stutters' scan leaves it off).</summary>
    public bool MemoryAndIo { get; init; }
    /// <summary>Per program, from the last scan: private RAM and committed memory (GB), and its reads and writes (MB/s;
    /// every file read and write, the ones served from the cache too).</summary>
    public IReadOnlyDictionary<string, (float Ram, float Commit, float Read, float Write)> LastMemIo { get; private set; } = new Dictionary<string, (float, float, float, float)>();
    private Dictionary<long, (long R, long W)> _lastIo = [];

    public void Reset()
    {
        lock (_lock) { _base.Clear(); _samples = 0; _atHitch.Clear(); _hitches = 0; _gpuBase.Clear(); _gpuAtHitch.Clear(); _gpuSamples = 0; _gpuNow.Clear(); }
    }

    public void Scan(int excludePid)
    {
        var now = Stopwatch.GetTimestamp();
        int ret = 0;
        for (var tries = 0; tries < 3; tries++)
        {
            ret = NtQuerySystemInformation(5 /* SystemProcessInformation */, _buf, _bufLen, out var need);
            if (ret != unchecked((int)0xC0000004)) break; // STATUS_INFO_LENGTH_MISMATCH
            NativeMemory.Free(_buf);
            _bufLen = Math.Max(_bufLen * 2, need + (1 << 16));
            _buf = (byte*)NativeMemory.Alloc((nuint)_bufLen);
        }
        if (ret != 0) return;

        var cur = new Dictionary<long, (long, string)>(_last.Count + 16);
        var pct = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var seen = new List<(int, string)>(_last.Count + 16);
        var dt = _lastQpc > 0 ? (now - _lastQpc) / (double)Stopwatch.Frequency : 0;
        var mem = MemoryAndIo ? new Dictionary<string, (float, float, float, float)>(StringComparer.OrdinalIgnoreCase) : null;
        var io = MemoryAndIo ? new Dictionary<long, (long, long)>(_lastIo.Count + 16) : null;
        for (var p = _buf; ;)
        {
            // SYSTEM_PROCESS_INFORMATION (x64): NextEntryOffset 0, CreateTime 32, UserTime 40, KernelTime 48,
            // ImageName (UNICODE_STRING: Length 56, Buffer 64), UniqueProcessId 80.
            var next = *(uint*)p;
            var pid = (int)*(nint*)(p + 80);
            if (pid != 0 && pid != excludePid)
            {
                var create = *(long*)(p + 32);
                var key = pid ^ create;
                var cpu = *(long*)(p + 40) + *(long*)(p + 48);
                string name;
                if (_last.TryGetValue(key, out var prev)) name = prev.Name;
                else
                {
                    var len = *(ushort*)(p + 56);
                    var str = *(char**)(p + 64);
                    name = str is null || len == 0 ? "" : new string(str, 0, len / 2);
                }
                cur[key] = (cpu, name);
                seen.Add((pid, name));
                if (mem is not null && !Skip.Contains(name))
                {
                    // WorkingSetPrivateSize 8, PagefileUsage (private commit) 0xB8, ReadTransferCount 0xE8, WriteTransferCount 0xF0
                    const double Gb = 1024.0 * 1024 * 1024;
                    long rd = *(long*)(p + 0xE8), wr = *(long*)(p + 0xF0);
                    io![key] = (rd, wr);
                    float r = 0, w = 0;
                    if (dt > 0 && _lastIo.TryGetValue(key, out var pio) && rd >= pio.R && wr >= pio.W)
                    {
                        r = (float)((rd - pio.R) / 1e6 / dt);
                        w = (float)((wr - pio.W) / 1e6 / dt);
                    }
                    var m = mem.GetValueOrDefault(name);
                    mem[name] = (m.Item1 + (float)(*(long*)(p + 8) / Gb), m.Item2 + (float)(*(nuint*)(p + 0xB8) / Gb), m.Item3 + r, m.Item4 + w);
                }
                if (dt > 0 && prev.Name is not null && !Skip.Contains(name))
                {
                    var v = (float)((cpu - prev.Cpu) / 1e7 / dt * 100); // % of one core
                    if (v >= 1) pct[name] = pct.GetValueOrDefault(name) + v;
                }
            }
            if (next == 0) break;
            p += next;
        }
        var from = _lastQpc;
        var names = new Dictionary<int, string>(seen.Count);
        foreach (var (spid, sname) in seen) names[spid] = sname;
        lock (_lock) _pidNames = names;
        if (mem is not null) { LastMemIo = mem; _lastIo = io!; }
        _last = cur;
        _lastQpc = now;
        if (dt <= 0) return;
        var top = pct.Count > 0 ? pct.MaxBy(kv => kv.Value) : default;
        Top = pct.Count > 0 ? (top.Key, Math.Round(top.Value)) : null;
        Last = pct;
        lock (_lock)
        {
            _recent.Enqueue(new Sample(from, now, pct));
            while (_recent.Count > Recent) _recent.Dequeue();
            _samples++;
            foreach (var (n, v) in pct)
            {
                var b = _base.GetValueOrDefault(n);
                _base[n] = (b.Sum + v, b.Sq + (double)v * v);
            }
        }
        Scanned?.Invoke(seen);
    }

    /// <summary>Each program's share of the graphics card this second (by process id, from GpuEngines); the game's own
    /// is left out.</summary>
    public void Gpu(Dictionary<int, float>? byPid, int excludePid)
    {
        if (byPid is null) return;
        lock (_lock)
        {
            var now = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            foreach (var (pid, v) in byPid)
                if (pid != excludePid && _pidNames.TryGetValue(pid, out var n) && !Skip.Contains(n)) now[n] = now.GetValueOrDefault(n) + v;
            _gpuNow = now;
            _gpuSamples++;
            foreach (var (n, v) in now) _gpuBase[n] = _gpuBase.GetValueOrDefault(n) + v;
        }
    }

    /// <summary>Windows' own upkeep: updates, the antivirus, the search index, telemetry. They start on their own, often
    /// while you play, and are named for what they are.</summary>
    private static readonly Dictionary<string, string> Upkeep = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng.exe"] = "el antivirus de Windows (Defender) analizando", ["MpDefenderCoreService.exe"] = "el antivirus de Windows (Defender)",
        ["NisSrv.exe"] = "el antivirus de Windows (Defender)", ["MRT.exe"] = "la herramienta de eliminación de malware de Windows",
        ["TiWorker.exe"] = "Windows Update instalando", ["TrustedInstaller.exe"] = "Windows Update instalando",
        ["MoUsoCoreWorker.exe"] = "Windows Update", ["usocoreworker.exe"] = "Windows Update", ["wuauclt.exe"] = "Windows Update",
        ["SearchIndexer.exe"] = "el indexador de búsqueda de Windows", ["SearchProtocolHost.exe"] = "el indexador de búsqueda de Windows",
        ["CompatTelRunner.exe"] = "la telemetría de Windows", ["DeviceCensus.exe"] = "la telemetría de Windows",
        ["defrag.exe"] = "la optimización de unidades de Windows",
    };

    /// <summary>A Windows upkeep task using a tenth of a core or more in the interval that holds <paramref name="qpc"/>,
    /// whatever its normal: (what it is, its exe, share).</summary>
    public (string What, string Name, double Pct)? Maintenance(long qpc)
    {
        lock (_lock)
        {
            foreach (var r in _recent)
            {
                if (qpc <= r.From || qpc > r.To) continue;
                return r.Pct.Where(p => p.Value >= 10 && Upkeep.ContainsKey(p.Key))
                    .OrderByDescending(p => p.Value).Select(p => ((string, string, double)?)(Upkeep[p.Key], p.Key, p.Value)).FirstOrDefault();
            }
            return null;
        }
    }

    /// <summary>A program well above its normal in the interval that holds <paramref name="qpc"/>: (name, share, normal).</summary>
    public (string Name, double Pct, double Normal)? Unusual(long qpc, bool count)
    {
        lock (_lock)
        {
            Sample? s = null;
            foreach (var r in _recent) if (qpc > r.From && qpc <= r.To) { s = r; break; }
            if (s is null) return null;
            if (count)
            {
                _hitches++;
                foreach (var (n, v) in _gpuNow) _gpuAtHitch[n] = _gpuAtHitch.GetValueOrDefault(n) + v;
            }
            (string, double, double)? best = null;
            double bestExcess = 0;
            foreach (var (n, v) in s.Pct)
            {
                var (mean, sd) = Normal(n);
                if (count)
                {
                    var h = _atHitch.GetValueOrDefault(n);
                    _atHitch[n] = (h.Sum + v, h.Flagged);
                }
                var excess = v - mean;
                if (v >= 15 && excess >= Math.Max(15, 3 * sd) && excess > bestExcess) { bestExcess = excess; best = (n, v, mean); }
            }
            if (best is { } b && count)
            {
                var h = _atHitch[b.Item1];
                _atHitch[b.Item1] = (h.Sum, h.Flagged + 1);
            }
            return best;
        }
    }

    private (double Mean, double Sd) Normal(string name)
    {
        if (_samples < 10 || !_base.TryGetValue(name, out var b)) return (0, 0);
        var mean = b.Sum / _samples;
        return (mean, Math.Sqrt(Math.Max(0, b.Sq / _samples - mean * mean)));
    }

    public sealed record ProcStat(string Name, double Normal, double AtStutters, int Flagged, int Stutters)
    {
        /// <summary>% of the graphics card, usually and at stutters (null: not measured).</summary>
        public double? GpuNormal { get; init; }
        public double? GpuAtStutters { get; init; }
    }

    /// <summary>Programs that use at least 1 % of a core on average or were flagged: normal share vs share at stutters.</summary>
    public List<ProcStat> Stats()
    {
        lock (_lock)
        {
            if (_samples == 0) return [];
            var list = new List<ProcStat>();
            double? GpuOf(string n) => _gpuSamples > 0 ? Math.Round(_gpuBase.GetValueOrDefault(n) / _gpuSamples, 1) : null;
            double? GpuAt(string n) => _gpuSamples > 0 && _hitches > 0 ? Math.Round(_gpuAtHitch.GetValueOrDefault(n) / _hitches, 1) : null;
            foreach (var (n, b) in _base)
            {
                var normal = b.Sum / _samples;
                var h = _atHitch.GetValueOrDefault(n);
                if (normal < 1 && h.Flagged == 0 && !(GpuOf(n) >= 1)) continue;
                list.Add(new ProcStat(n, Math.Round(normal, 1), _hitches > 0 ? Math.Round(h.Sum / _hitches, 1) : 0, h.Flagged, _hitches) { GpuNormal = GpuOf(n), GpuAtStutters = GpuAt(n) });
            }
            return list.OrderByDescending(p => p.AtStutters - p.Normal).Take(40).ToList();
        }
    }

    // ---- The agent's own use (unchanged) ----

    private static readonly int Cores = Environment.ProcessorCount;
    private TimeSpan _selfCpu;
    private long _selfTick;

    /// <summary>Working set (MB) and CPU (% of the whole machine) of the agent and its PresentMon child.</summary>
    public (double RamMb, double CpuPct) Self()
    {
        double ram = 0;
        var cpu = TimeSpan.Zero;
        using (var me = Process.GetCurrentProcess()) { ram += me.WorkingSet64; cpu += me.TotalProcessorTime; }
        foreach (var p in Process.GetProcessesByName("PresentMon"))
            using (p) try { ram += p.WorkingSet64; cpu += p.TotalProcessorTime; } catch { /* exited */ }
        var now = Environment.TickCount64;
        double pct = 0;
        if (_selfTick > 0 && now > _selfTick) pct = (cpu - _selfCpu).TotalMilliseconds / (now - _selfTick) / Cores * 100;
        _selfCpu = cpu; _selfTick = now;
        return (Math.Round(ram / 1048576), Math.Round(Math.Max(0, pct), 1));
    }

    public void Dispose()
    {
        if (_buf is not null) { NativeMemory.Free(_buf); _buf = null; }
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(int infoClass, void* info, int length, out int returned);
}
