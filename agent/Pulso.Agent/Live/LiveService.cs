using Pulso.Agent.Frames;
using Pulso.Agent.Games;
using Pulso.Agent.Net;
using Pulso.Agent.Sensors;
using Pulso.Agent.Sessions;

namespace Pulso.Agent.Live;

/// <summary>
/// The agent's heartbeat. Every 100 ms: frame statistics. Every second: sensors, game detection, a sample
/// for the session being recorded. Publishes an immutable <see cref="LiveSnapshot"/> the WebSocket sends.
/// </summary>
public sealed class LiveService : BackgroundService
{
    /// <summary>A foreground app presenting at least this rate, for this long, starts a session.</summary>
    private const double MinFps = 20;
    private static readonly TimeSpan Confirm = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NoFramesEnd = TimeSpan.FromSeconds(120);

    private readonly HardwareMonitor _hw;
    private readonly FrameHub _hub;
    private readonly NetworkMonitor _net;
    private readonly SessionRecorder _rec;
    private readonly PresentMonReader _pm;
    private readonly MemoryMonitor _mem;
    private readonly DiskMonitor _disk;
    private readonly ProcessCpu _procs = new();
    private readonly CoreParking _parking = new();
    private readonly ILogger<LiveService> _log;

    private LiveSnapshot _current = new();
    private HwReading? _reading;
    private (double Ram, double Cpu) _self;
    private FrameHub.Stats? _stats;

    // Game state
    private int _candidatePid;
    private DateTime _candidateSince;
    private DateTime _candidateSeen;
    private int _gamePid;
    private string _gameExe = "", _gameName = "";
    private DateTime _lastFrames;

    private readonly object _evLock = new();
    private readonly List<StutterEvent> _events = [];
    private long _eventId;

    public LiveService(HardwareMonitor hw, FrameHub hub, NetworkMonitor net, SessionRecorder rec, PresentMonReader pm, MemoryMonitor mem, DiskMonitor disk, ILogger<LiveService> log)
    {
        _mem = mem; _disk = disk;
        _hw = hw; _hub = hub; _net = net; _rec = rec; _pm = pm; _log = log;
        _hub.TrackedFrame += _rec.Frame;
        _hub.Stutter += OnStutter;
    }

    public LiveSnapshot Current => Volatile.Read(ref _current);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { _rec.RecoverOpenSessions(); } catch (Exception e) { _log.LogWarning(e, "recovery failed"); }
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (tick++ % 10 == 0) Slow();
                _stats = _hub.TrackedPid != 0 ? _hub.Compute() : null;
                Publish();
            }
            catch (Exception e) { _log.LogWarning(e, "live tick failed"); }
            try { await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { break; }
        }
        _rec.End();
    }

    private void Slow()
    {
        _reading = _hw.Read();
        if (_reading is { } rd) FillCcds(rd.Cpu);
        _self = _procs.Self();
        Detect();
        try { _mem.Sample(_hub.TrackedPid, _reading?.Ram.Used); } catch (Exception e) { _log.LogDebug(e, "memory sample failed"); }
        try { _disk.Sample(_hub.TrackedPid); } catch (Exception e) { _log.LogDebug(e, "disk sample failed"); }
        if (_gamePid != 0 && DateTime.UtcNow.Second % 2 == 0) _procs.Sample(_gamePid);

        if (_rec.Active)
        {
            var s = _stats;
            var r = _reading;
            var m = _mem.Current;
            _rec.Sample(s?.Fps, s?.Frametime, s?.Low1, r?.Gpu.Temp, r?.Cpu.Temp, r?.Gpu.Load, r?.Gpu.Power, _net.CurrentPing, _net.Server?.ToString(),
                m.Game?.Gb, m.Game?.HardFaults, m.Used, r?.Cpu.CcdLoad, r?.Cpu.OtherParked, r?.Cpu.GameCcd);
        }
    }

    /// <summary>
    /// Per-CCD load, how much of the CCD without V-Cache Windows has parked, and from both, which CCD the game is on.
    /// When the AMD driver has parked (most of) the other CCD during a game, the game is on the V-Cache one; otherwise
    /// it is the clearly busier CCD, or unknown when both work alike (the game spread over both).
    /// </summary>
    private void FillCcds(CpuInfo cpu)
    {
        if (cpu.Ccds != 2 || cpu.Cores.Length < 2) return;
        var half = cpu.Cores.Length / 2;
        double a = cpu.Cores.Take(half).Average(), b = cpu.Cores.Skip(half).Average();
        cpu.CcdLoad = [Math.Round(a, 1), Math.Round(b, 1)];
        var other = Pulso.OffVcache.Other;
        if (other != 0 && _parking.Read() is { } parked)
        {
            int n = 0, p = 0;
            for (var i = 0; i < parked.Length; i++)
                if ((other >> i & 1) != 0) { n++; if (parked[i]) p++; }
            if (n > 0) cpu.OtherParked = Math.Round((double)p / n, 2);
        }
        if (_hub.TrackedPid == 0) return;
        if (cpu.VcacheCcd is { } v && cpu.OtherParked >= 0.75) cpu.GameCcd = v;
        else cpu.GameCcd = Math.Abs(a - b) >= 15 ? (a > b ? 0 : 1) : null;
    }

    private void Detect()
    {
        var now = DateTime.UtcNow;
        var rates = _hub.Rates();

        if (_gamePid != 0)
        {
            if (rates.TryGetValue(_gamePid, out var rr) && rr.Fps > 0) _lastFrames = now;
            if (!Win32.IsAlive(_gamePid) || now - _lastFrames > NoFramesEnd)
            {
                _log.LogInformation("Game ended: {Name}", _gameName);
                _rec.End();
                _gamePid = 0;
                Untrack();
            }
            return;
        }

        if (_candidatePid != 0 && rates.ContainsKey(_candidatePid)) _candidateSeen = now;
        var (fg, fullscreen) = Win32.Foreground();
        // A process forced with --track counts as if it were in front.
        foreach (var (pid, rate) in rates)
            if (Options.Forced.Contains(rate.App)) { fg = pid; fullscreen = true; break; }
        if (fg != 0 && rates.TryGetValue(fg, out var r) && r.Fps >= MinFps && IsGame(r.App, fullscreen))
        {
            if (_candidatePid != fg)
            {
                _candidatePid = fg;
                _candidateSince = now;
                _candidateSeen = now;
                _hub.Track(fg); // show it live straight away, record once confirmed
                _net.SetGame(fg);
                _gameExe = r.App;
                _gameName = Win32.FriendlyName(r.App, Win32.ImagePath(fg));
                _log.LogInformation("Candidate: {Name} ({Exe}, pid {Pid}, {Fps:0} fps)", _gameName, r.App, fg, r.Fps);
            }
            else if (now - _candidateSince >= Confirm)
            {
                _gamePid = fg;
                _lastFrames = now;
                _rec.Start(_gameExe, _gameName, _reading?.Gpu.Driver);
            }
        }
        // Loading screens and alt-tab pause presenting: only drop a candidate after 5 s without frames.
        else if (_candidatePid != 0 && (now - _candidateSeen > TimeSpan.FromSeconds(5) || !Win32.IsAlive(_candidatePid)))
        {
            _log.LogInformation("Candidate {Pid} dropped", _candidatePid);
            Untrack();
        }
    }

    private void Untrack()
    {
        _candidatePid = 0;
        _hub.Track(0);
        _net.SetGame(0);
        lock (_evLock) _events.Clear();
    }

    private static bool IsGame(string exe, bool fullscreen) =>
        Options.Forced.Contains(exe) ||
        !Win32.NotGames.Contains(exe) && (fullscreen || Win32.KnownGames.ContainsKey(exe.ToLowerInvariant()) || Options.ExtraGames.Contains(exe));

    /// <summary>Puts a cause on a stutter from what else happened at that moment. Runs on PresentMon's thread.</summary>
    private void OnStutter(double ms, double? gpuBusy, double? cpuBusy)
    {
        string cause, detail;
        var ping = _net.CurrentPing;
        var median = _net.RecentMedian();
        var top = _procs.Top;
        var gpu = _reading?.Gpu;
        var server = _net.Server?.ToString() ?? "1.1.1.1";

        if (median is { } m && (ping is null || ping > m * 2 && ping > m + 30))
        {
            cause = "Pico de ping";
            detail = ping is null ? $"ping perdido con {server}" : $"{ping:0} ms con {server} (normal {m:0} ms)";
        }
        else if (gpuBusy is { } g && g >= ms * 0.8)
        {
            cause = "Pico de GPU";
            detail = $"la GPU tardó {g:0.#} ms en ese frame";
        }
        else if (cpuBusy is { } c && c >= ms * 0.8)
        {
            cause = "Pico de CPU";
            detail = $"el juego tardó {c:0.#} ms en preparar el frame"
                     + (top is { PctOfCore: >= 25 } bg ? $" ({bg.Name} usaba {bg.PctOfCore:0} % de un núcleo)" : "");
        }
        else if (top is { PctOfCore: >= 25 } t)
        {
            cause = "Segundo plano";
            detail = $"{t.Name} · {t.PctOfCore:0} % de un núcleo";
        }
        else if (gpu is { Vram: { } v, VramTotal: { } vt } && vt > 0 && v / vt >= 0.95)
        {
            cause = $"VRAM al {v / vt * 100:0} %";
            detail = $"{v:0.0} de {vt:0} GB";
        }
        else if (_mem.GameHardFaults is >= 300 and var hf)
        {
            // Paging from disk is either memory pressure (RAM nearly full) or the game streaming its own files.
            var mem = _mem.Current;
            var tight = mem is { Available: { } av, Total: { } tot } && tot > 0 && av / tot < 0.15
                        || mem is { Commit: { } cm, CommitLimit: { } cl } && cl > 0 && cm / cl > 0.9;
            if (tight)
            {
                var other = _mem.TopOther;
                cause = "Falta de RAM";
                detail = $"el juego leía {hf:0} páginas/s del disco y quedaban {mem.Available:0.0} GB libres"
                         + (other is { Gb: >= 1 } o ? $" ({o.Name} ocupaba {o.Gb:0.0} GB)" : "");
            }
            else
            {
                cause = "Carga desde disco";
                detail = $"el juego leía {hf:0} páginas/s de sus archivos (sobraba RAM): carga de zona o streaming";
            }
        }
        else
        {
            cause = "Sin causa clara";
            detail = "CPU, GPU y red normales: carga de datos o compilación de shaders";
        }

        var ev = new StutterEvent { Id = Interlocked.Increment(ref _eventId), At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Ms = Math.Round(ms), Cause = cause, Detail = detail };
        lock (_evLock)
        {
            _events.Insert(0, ev);
            if (_events.Count > 20) _events.RemoveAt(_events.Count - 1);
        }
        _rec.Stutter(ms, cause, detail);
    }

    private void Publish()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var r = _reading;
        var s = _stats;
        var tracked = _hub.TrackedPid;
        var cpu = r?.Cpu ?? new CpuInfo();
        var net = new NetInfo();
        _net.Fill(net);
        List<StutterEvent> events;
        int last60;
        lock (_evLock)
        {
            events = _events.Take(6).ToList();
            last60 = _events.Count(e => e.At >= now - 60_000);
        }

        var snap = new LiveSnapshot
        {
            Now = now,
            Game = tracked == 0 ? null : new LiveGame
            {
                Name = _gameName, Exe = _gameExe, Pid = tracked, Recording = _rec.Active, Background = !_hub.Focused,
                SessionId = _rec.SessionId, SessionStart = _rec.Active ? _rec.StartMs : now,
            },
            Fps = Round(s?.Fps, 1), Low1 = Round(s?.Low1, 1), Low01 = Round(s?.Low01, 1), Frametime = Round(s?.Frametime, 3),
            GpuBusy = Round(s?.GpuBusy, 3), Latency = Round(s?.Latency, 2), Pacing = Round(s?.Pacing, 4),
            Gpu = r?.Gpu ?? new GpuInfo(), Cpu = cpu, Ram = _mem.Current, Disk = _disk.Current, Net = net,
            Agent = new AgentInfo { Ram = _self.Ram, Cpu = _self.Cpu, Elevated = HardwareMonitor.IsElevated, PawnIo = HardwareMonitor.PawnIoInstalled, PresentMon = _pm.Status },
            Events = events,
            Stutters60 = last60,
        };
        Volatile.Write(ref _current, snap);
    }

    private static double? Round(double? v, int d) => v is null || double.IsNaN(v.Value) ? null : Math.Round(v.Value, d);
}
