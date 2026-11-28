#pragma warning disable CS0618 // TraceEvent.TimeStampQPC: the raw clock is what is needed to match frames
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Pulso.Agent.Sensors;

/// <summary>
/// How long drivers hold each CPU (DPCs and interrupts, what LatencyMon measures), from the kernel's own ETW events.
/// Only while a game is tracked and only as administrator. A driver that keeps a core for milliseconds stalls whatever
/// game thread was meant to run there: this tells, for each stutter, whether that happened and which driver it was.
/// Memory is fixed: 10 ms slots per CPU for the last 5 s, and a ring of the DPCs/ISRs of 0.1 ms or more.
/// </summary>
public sealed partial class DpcMonitor(ILogger<DpcMonitor> log) : IDisposable
{
    private const double SlotMs = 10;
    private const int Slots = 512;              // 5.12 s
    private const int LongRing = 16384;         // DPCs/ISRs ≥ 0.1 ms
    private const double LongMs = 0.1;

    private static readonly long SlotTicks = (long)(Stopwatch.Frequency * SlotMs / 1000);
    private readonly int _cpus = Environment.ProcessorCount;
    private readonly object _lock = new();
    private float[] _slotMs = [];               // [slot % Slots, cpu]
    private long[] _slotOf = [];                // which absolute slot each row holds
    private readonly Long[] _long = new Long[LongRing];
    private long _longN;
    private readonly Dictionary<ushort, Agg> _agg = [];
    private long _events, _clockChecks;
    private bool _clockOk = true;

    private TraceEventSession? _session;
    private int _running;

    private readonly record struct Long(long Start, float Ms, ushort Cpu, ushort Driver, bool Isr);

    public sealed class Agg { public long Count; public double TotalMs; public double MaxMs; public long Over1; public long Over4; }

    public string Status { get; private set; } = Security.Elevated ? "idle" : "off";

    /// <summary>The kernel logs a DPC/ISR when it ends: its start is the event's time minus its duration.</summary>
    private static long Start(long endQpc, double ms) => endQpc - (long)(ms / 1000 * Stopwatch.Frequency);

    /// <summary>Starts measuring (when a game is tracked). Safe to call repeatedly.</summary>
    public void Start()
    {
        if (!Security.Elevated || Interlocked.Exchange(ref _running, 1) == 1) return;
        lock (_lock)
        {
            _slotMs = new float[Slots * _cpus];
            _slotOf = new long[Slots];
            _longN = 0;
            _events = 0; _clockChecks = 0; _clockOk = true;
            _cpuMs = new double[_cpus]; _since = Stopwatch.GetTimestamp();
        }
        Task.Run(() =>
        {
            try
            {
                var s = new TraceEventSession("PulsoAgentDpc") { StopOnDispose = true, BufferSizeMB = 4 };
                s.EnableKernelProvider(KernelTraceEventParser.Keywords.DeferedProcedureCalls | KernelTraceEventParser.Keywords.Interrupt);
                var k = s.Source.Kernel;
                k.PerfInfoDPC += d => Add(Start(d.TimeStampQPC, d.ElapsedTimeMSec), d.ElapsedTimeMSec, d.ProcessorNumber, d.Routine, false);
                k.PerfInfoTimerDPC += d => Add(Start(d.TimeStampQPC, d.ElapsedTimeMSec), d.ElapsedTimeMSec, d.ProcessorNumber, d.Routine, false);
                k.PerfInfoThreadedDPC += d => Add(Start(d.TimeStampQPC, d.ElapsedTimeMSec), d.ElapsedTimeMSec, d.ProcessorNumber, d.Routine, false);
                k.PerfInfoISR += d => Add(Start(d.TimeStampQPC, d.ElapsedTimeMSec), d.ElapsedTimeMSec, d.ProcessorNumber, d.Routine, true);
                _session = s;
                Status = "running";
                var t = new Thread(() =>
                {
                    try { s.Source.Process(); }
                    catch (Exception e) { log.LogDebug(e, "dpc trace stopped"); }
                }) { IsBackground = true, Name = "pulso-etw-dpc" };
                t.Start();
            }
            catch (Exception e)
            {
                Status = "error";
                log.LogInformation("DPC/ISR tracing unavailable ({Msg})", e.Message);
                Stop();
            }
        });
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _running, 0) == 0) return;
        try { _session?.Dispose(); } catch { /* already gone */ }
        _session = null;
        if (Status == "running") Status = "idle";
    }

    /// <summary>Clears the per-driver totals (a new session starts).</summary>
    public void ResetTotals() { lock (_lock) _agg.Clear(); }

    private void Add(long start, double ms, int cpu, ulong routine, bool isr)
    {
        if (ms <= 0 || ms > 1000 || cpu < 0 || cpu >= _cpus) return;
        var driver = _drivers.Of(routine);
        lock (_lock)
        {
            // The event's start must be on the Stopwatch clock to be matched with frames; checked on the first events.
            if (_clockChecks < 64)
            {
                _clockChecks++;
                var diff = Math.Abs(Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;
                if (diff > 10) { _clockOk = false; if (_clockChecks == 1) log.LogWarning("DPC events are not on the QPC clock; only totals are kept"); }
            }
            _events++;
            if (!_agg.TryGetValue(driver, out var a)) _agg[driver] = a = new Agg();
            a.Count++; a.TotalMs += ms;
            if (ms > a.MaxMs) a.MaxMs = ms;
            if (ms >= 1) a.Over1++;
            if (ms >= 4) a.Over4++;
            if (!_clockOk) return;

            var slot = start / SlotTicks;
            var row = (int)(slot % Slots);
            if (_slotOf[row] != slot)
            {
                if (slot < _slotOf[row]) return; // older than what the ring holds
                _slotOf[row] = slot;
                Array.Clear(_slotMs, row * _cpus, _cpus);
            }
            _slotMs[row * _cpus + cpu] += (float)ms;
            _cpuMs[cpu] += ms;
            if (ms >= LongMs) _long[_longN++ % LongRing] = new Long(start, (float)ms, (ushort)cpu, driver, isr);
        }
    }

    // Each CPU's usual share of DPC/ISR time since tracking began: interrupts land mostly on a few CPUs, which always
    // carry some (here ≈ 15 % of CPU 0), so a stutter is only blamed on drivers for time above that.
    private double[] _cpuMs = [];
    private long _since;

    /// <summary>WorstCpuMs: the busiest CPU's DPC/ISR time in the window; ExcessMs: the most any CPU had above its usual.</summary>
    public sealed record WindowStats(double WorstCpuMs, int WorstCpu, double ExcessMs, double LongestMs, string? LongestDriver, string? TopDriver, double TopDriverMs);

    /// <summary>What drivers did between two Stopwatch times: the busiest CPU's DPC/ISR time, the longest single one,
    /// and the driver with the most time in it. Null when not measured.</summary>
    public WindowStats? Window(long from, long to)
    {
        lock (_lock)
        {
            if (_running == 0 || !_clockOk || _slotOf.Length == 0) return null;
            double worst = 0; var worstCpu = -1;
            var perCpu = new double[_cpus];
            for (var slot = from / SlotTicks; slot <= to / SlotTicks; slot++)
            {
                var row = (int)(slot % Slots);
                if (_slotOf[row] != slot) continue;
                for (var c = 0; c < _cpus; c++) perCpu[c] += _slotMs[row * _cpus + c];
            }
            for (var c = 0; c < _cpus; c++) if (perCpu[c] > worst) { worst = perCpu[c]; worstCpu = c; }
            var span = (Stopwatch.GetTimestamp() - _since) / (double)Stopwatch.Frequency * 1000;
            var len = (to - from) / (double)Stopwatch.Frequency * 1000;
            double excess = 0;
            for (var c = 0; c < _cpus; c++)
            {
                var usual = span > 5000 && _cpuMs.Length == _cpus ? _cpuMs[c] / span * len : 0;
                excess = Math.Max(excess, perCpu[c] - usual);
            }
            Long? longest = null;
            var byDriver = new Dictionary<ushort, double>();
            var first = Math.Max(0, _longN - LongRing);
            for (var i = _longN - 1; i >= first; i--)
            {
                var l = _long[i % LongRing];
                if (l.Start > to) continue;
                if (l.Start + (long)(l.Ms / 1000 * Stopwatch.Frequency) < from) { if (l.Start < from - 2 * Stopwatch.Frequency) break; continue; } // ETW delivers per-CPU buffers slightly out of order
                if (longest is null || l.Ms > longest.Value.Ms) longest = l;
                byDriver[l.Driver] = byDriver.GetValueOrDefault(l.Driver) + l.Ms;
            }
            var top = byDriver.Count > 0 ? byDriver.MaxBy(kv => kv.Value) : default;
            return new WindowStats(worst, worstCpu, excess, longest?.Ms ?? 0, longest is { } lg ? _drivers.Name(lg.Driver) : null,
                byDriver.Count > 0 ? _drivers.Name(top.Key) : null, top.Value);
        }
    }

    /// <summary>The busiest CPU's DPC/ISR milliseconds in each 10 ms slot from <paramref name="from"/> (for the black box).</summary>
    public float[] Lane(long from, int slots)
    {
        var lane = new float[slots];
        lock (_lock)
        {
            if (_running == 0 || !_clockOk || _slotOf.Length == 0) return lane;
            var s0 = from / SlotTicks;
            for (var i = 0; i < slots; i++)
            {
                var slot = s0 + i;
                var row = (int)(slot % Slots);
                if (_slotOf[row] != slot) continue;
                float m = 0;
                for (var c = 0; c < _cpus; c++) m = Math.Max(m, _slotMs[row * _cpus + c]);
                lane[i] = m;
            }
        }
        return lane;
    }

    public static long LaneSlotTicks => SlotTicks;

    /// <summary>Per-driver totals since <see cref="ResetTotals"/>, busiest first.</summary>
    public List<(string Driver, Agg Agg)> Totals()
    {
        lock (_lock) return _agg.OrderByDescending(kv => kv.Value.TotalMs).Select(kv => (_drivers.Name(kv.Key), new Agg
        {
            Count = kv.Value.Count, TotalMs = kv.Value.TotalMs, MaxMs = kv.Value.MaxMs, Over1 = kv.Value.Over1, Over4 = kv.Value.Over4,
        })).ToList();
    }

    public void Dispose() => Stop();

    // ---- Routine address → driver file ----

    private readonly DriverMap _drivers = new();

    private sealed partial class DriverMap
    {
        private readonly object _lock = new();
        private readonly List<string> _names = ["?"];
        private readonly Dictionary<string, ushort> _ids = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, ushort> _cache = [];
        private (ulong Base, string Name)[] _bases = [];
        private long _loaded;

        public string Name(ushort id) { lock (_lock) return id < _names.Count ? _names[id] : "?"; }

        public ushort Of(ulong routine)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(routine, out var id)) return id;
                if (_bases.Length == 0 || Environment.TickCount64 - _loaded > 60_000) Load();
                var name = "?";
                // The module with the highest base at or below the routine.
                int lo = 0, hi = _bases.Length - 1, best = -1;
                while (lo <= hi)
                {
                    var mid = (lo + hi) / 2;
                    if (_bases[mid].Base <= routine) { best = mid; lo = mid + 1; } else hi = mid - 1;
                }
                if (best >= 0 && routine - _bases[best].Base < 256UL << 20) name = _bases[best].Name;
                if (!_ids.TryGetValue(name, out id))
                {
                    if (_names.Count >= ushort.MaxValue) return 0;
                    id = (ushort)_names.Count;
                    _names.Add(name);
                    _ids[name] = id;
                }
                if (_cache.Count < 50_000) _cache[routine] = id;
                return id;
            }
        }

        private unsafe void Load()
        {
            _loaded = Environment.TickCount64;
            try
            {
                var arr = new nint[2048];
                if (!EnumDeviceDrivers(arr, (uint)(arr.Length * nint.Size), out var needed)) return;
                var n = (int)Math.Min(arr.Length, needed / (uint)nint.Size);
                var list = new List<(ulong, string)>(n);
                var buf = stackalloc char[260];
                for (var i = 0; i < n; i++)
                {
                    if (arr[i] == 0) continue;
                    var len = GetDeviceDriverBaseNameW(arr[i], buf, 260);
                    if (len > 0) list.Add(((ulong)arr[i], new string(buf, 0, (int)len)));
                }
                _bases = list.OrderBy(b => b.Item1).ToArray();
            }
            catch { /* keep what there was */ }
        }

        [LibraryImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EnumDeviceDrivers([Out] nint[] drivers, uint cb, out uint needed);

        [LibraryImport("psapi.dll", SetLastError = true)]
        private static unsafe partial uint GetDeviceDriverBaseNameW(nint imageBase, char* name, uint size);
    }

    /// <summary>"nvlddmkm.sys" → "el driver de NVIDIA (nvlddmkm.sys)", for sentences.</summary>
    public static string Describe(string driver)
    {
        var d = driver.ToLowerInvariant();
        var what = d switch
        {
            "nvlddmkm.sys" => "el driver de NVIDIA",
            "amdkmdag.sys" or "atikmdag.sys" => "el driver de AMD",
            "dxgkrnl.sys" or "dxgmms2.sys" => "DirectX",
            "ndis.sys" or "tcpip.sys" or "netio.sys" => "la red",
            "usbxhci.sys" or "ucx01000.sys" or "usbport.sys" or "usbhub3.sys" or "hidclass.sys" or "hidusb.sys" => "el USB",
            "hdaudbus.sys" or "portcls.sys" or "ks.sys" => "el audio",
            "acpi.sys" => "la placa (ACPI)",
            "storport.sys" or "stornvme.sys" or "storahci.sys" or "ataport.sys" => "el disco",
            "wdf01000.sys" => "un driver (marco WDF)",
            "ntoskrnl.exe" => "el núcleo de Windows",
            "pawnio.sys" => "PawnIO (sensores)",
            _ => null,
        };
        return what is null ? driver : $"{what} ({driver})";
    }
}
