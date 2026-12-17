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
public sealed partial class LiveService : BackgroundService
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
    private readonly DpcMonitor _dpc;
    private readonly Experiment _exp;
    private readonly CoreParking _parking = new();
    private readonly GpuEngines _gpuEngines = new();
    private readonly Games.Overlays _hooks;
    private readonly ILogger<LiveService> _log;

    private readonly GameCatalog _games;
    private readonly LiveHistory _history;
    private readonly Net.NetIncidents _netLags;
    private readonly ProcessLog _procLog;
    private LiveSnapshot _current = new();
    private HwReading? _reading;
    private (double Ram, double Cpu) _self;
    private FrameHub.Stats? _stats;
    private double? _dpcLong;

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

    public LiveService(HardwareMonitor hw, FrameHub hub, NetworkMonitor net, SessionRecorder rec, PresentMonReader pm, MemoryMonitor mem, DiskMonitor disk, GameCatalog games,
                       DpcMonitor dpc, Experiment exp, LiveHistory history, Net.NetIncidents netLags, ProcessLog procLog, ILogger<LiveService> log)
    {
        _history = history; _netLags = netLags; _procLog = procLog;
        _mem = mem; _disk = disk; _games = games; _dpc = dpc; _exp = exp;
        _procs.Scanned += _exp.Scanned;
        _hw = hw; _hub = hub; _net = net; _rec = rec; _pm = pm; _log = log;
        _hub.TrackedFrame += _rec.Frame;
        _hub.Stutter += OnStutter;
        _hub.ModeChanged += OnModeChanged;
        _hooks = new Games.Overlays(log);
    }

    public LiveSnapshot Current => Volatile.Read(ref _current);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { _rec.RecoverOpenSessions(); } catch (Exception e) { _log.LogWarning(e, "recovery failed"); }
        _hooks.Start();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (tick % 10 == 0) Slow();
                // Other programs' CPU, ~3 times a second while a game is tracked (for the stutters' "who was busy").
                if (tick % 3 == 0 && _hub.TrackedPid != 0)
                    using (AgentActivity.Time(AgentActivity.Scan)) _procs.Scan(_hub.TrackedPid);
                tick++;
                FinishStutters(false);
                _stats = _hub.TrackedPid != 0 ? _hub.Compute() : null;
                Publish();
            }
            catch (Exception e) { _log.LogWarning(e, "live tick failed"); }
            try { await timer.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { break; }
        }
        EndSession();
        _history.Flush();
        _hooks.Dispose();
        _gpuEngines.Dispose();
        _exp.Dispose();
        _dpc.Stop();
    }

    /// <summary>Saves the pending stutters and the session's driver and program totals, then closes the session.</summary>
    private void EndSession()
    {
        FinishStutters(true);
        if (_rec.Active)
        {
            var secs = (System.Diagnostics.Stopwatch.GetTimestamp() - _rec.StartQpc) / (double)System.Diagnostics.Stopwatch.Frequency;
            double? duty = secs > 0 ? Math.Round(AgentActivity.Spent(AgentActivity.Sensors) / (double)System.Diagnostics.Stopwatch.Frequency / secs, 4) : null;
            try { _rec.SaveCauses(_dpc.Totals(), _procs.Stats(), duty); } catch (Exception e) { _log.LogWarning(e, "causes not saved"); }
            try { if (_hooks.For(_gamePid) is { } hooked) _rec.SaveOverlays(hooked); } catch (Exception e) { _log.LogDebug(e, "overlays not saved"); }
        }
        _rec.End();
        _exp.Tick(false);
    }

    private void Slow()
    {
        _exp.Tick(_rec.Active);
        var paused = _exp.PauseSensors;
        _disk.PauseSmart = paused;
        // In the experiment's "sensors paused" blocks the last reading stays on screen and nothing new is read.
        if (!paused || _reading is null)
            using (AgentActivity.Time(AgentActivity.Sensors)) _reading = _hw.Read();
        if (_reading is { } rd) FillCcds(rd.Cpu);
        _self = _procs.Self();
        // the other programs' share of the graphics card, while a game runs
        if (_hub.TrackedPid != 0)
            using (AgentActivity.Time(AgentActivity.Scan)) _procs.Gpu(_gpuEngines.Read(), _hub.TrackedPid);
        Detect();
        try { _mem.Sample(_hub.TrackedPid, _reading?.Ram.Used); } catch (Exception e) { _log.LogDebug(e, "memory sample failed"); }
        // every metric of the live view, once a second, for the detail pages' periods (1 min to 24 h), with the longest
        // driver DPC/ISR of the second (measured only while a game runs) and every program's CPU
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        _dpcLong = _dpc.Window(now - System.Diagnostics.Stopwatch.Frequency, now)?.LongestMs;
        try { _history.Add(Current, _hub.WindowClean, _dpcLong); } catch (Exception e) { _log.LogDebug(e, "history sample failed"); }
        try { using (AgentActivity.Time(AgentActivity.Scan)) _procLog.Second(); } catch (Exception e) { _log.LogDebug(e, "program CPU sample failed"); }
        // network lags, with what was going on and where they came from
        try
        {
            var cur = Current;
            _netLags.Second(cur.Net, cur.Cpu.Cores.Length > 0 ? cur.Cpu.Cores.Average() : null, cur.Game, _net.TakeTraffic());
        }
        catch (Exception e) { _log.LogDebug(e, "network lag check failed"); }
        try { _disk.Sample(_hub.TrackedPid); } catch (Exception e) { _log.LogDebug(e, "disk sample failed"); }

        if (_rec.Active)
        {
            var s = _stats;
            var r = _reading;
            var m = _mem.Current;
            if (paused) r = null; // nothing measured: no stale values in the recording
            var (sp, ip) = _net.Pings;
            // Out of the game (alt-tab, the Start menu…) the second is marked and its FPS, frametime and lows are not kept;
            // back in it, they are again once the live window (emptied meanwhile) has a second of the game's frames.
            var away = !_hub.Focused;
            if (!_hub.WindowClean) s = null;
            _rec.Sample(s?.Fps, s?.Frametime, s?.Low1, r?.Gpu.Temp, r?.Cpu.Temp, r?.Gpu.Load, r?.Gpu.Power, _net.CurrentPing, _net.Server?.ToString(),
                m.Game?.Gb, m.Game?.HardFaults, m.Used, r?.Cpu.CcdLoad, r?.Cpu.OtherParked, r?.Cpu.GameCcd, _exp.Condition, s?.PcLatency, sp, ip, away,
                new SessionRecorder.Hw(HwLimits.GpuLimit(r?.Gpu.Limit), HwLimits.Bound(s?.Fps, s?.Frametime, s?.GpuBusy, r?.Gpu.Load),
                    r is { Cpu.Cores.Length: > 0 } ? r.Cpu.Cores.Max() : null, r?.Cpu.Clock, r?.Gpu.Clock, _dpcLong,
                    m.Commit, m.CommitLimit, m.HardFaults, m.PageFiles.Count > 0 ? m.PageFiles.Sum(f => f.Used) : null,
                    _disk.Current?.Busy, _disk.Current?.Latency, _disk.Current?.Queue, _disk.Current?.Temp, _disk.Current?.Read, r?.Cpu.Power));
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
                EndSession();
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
                _dpc.Start();
                _net.SetGame(fg);
                _gameExe = r.App;
                _gameName = _games.Learn(r.App, Win32.ImagePath(fg));
                _log.LogInformation("Candidate: {Name} ({Exe}, pid {Pid}, {Fps:0} fps)", _gameName, r.App, fg, r.Fps);
            }
            else if (now - _candidateSince >= Confirm)
            {
                _gamePid = fg;
                _lastFrames = now;
                _rec.Start(_gameExe, _gameName, GpuDriver.Current() ?? _reading?.Gpu.Driver);
                try
                {
                    var path = Win32.ImagePath(fg);
                    _rec.Describe(_mem.RamSpeed, Games.SystemInfo.GameVersion(path), Games.SystemInfo.WindowsBuild(), Games.GameSettings.Read(path), _net.Link);
                }
                catch (Exception e) { _log.LogDebug(e, "session info failed"); }
                _dpc.ResetTotals();
                _procs.Reset();
                AgentActivity.Reset();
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
        _dpc.Stop();
        lock (_pendLock) _pending.Clear();
        _net.SetGame(0);
        lock (_evLock) _events.Clear();
    }

    private static bool IsGame(string exe, bool fullscreen) =>
        Options.Forced.Contains(exe) ||
        !Win32.NotGames.Contains(exe) && (fullscreen || Win32.KnownGames.ContainsKey(exe.ToLowerInvariant()) || Options.ExtraGames.Contains(exe));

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
                Composed = _hub.Presentation is { Mode: 2 } pr ? (int)((Environment.TickCount64 - pr.Since) / 1000) : 0,
                Over = _hub.Presentation.Mode == 2 ? _over : null,
            },
            Fps = Round(s?.Fps, 1), Low1 = Round(s?.Low1, 1), Low01 = Round(s?.Low01, 1), Frametime = Round(s?.Frametime, 3),
            GpuBusy = Round(s?.GpuBusy, 3), Latency = Round(s?.Latency, 2), PcLatency = Round(s?.PcLatency, 1), Pacing = Round(s?.Pacing, 4),
            Gpu = r?.Gpu ?? new GpuInfo(), Cpu = cpu, Ram = _mem.Current, Disk = _disk.Current, Net = net,
            Agent = new AgentInfo { Ram = _self.Ram, Cpu = _self.Cpu, Elevated = HardwareMonitor.IsElevated, PawnIo = HardwareMonitor.PawnIoInstalled, PresentMon = _pm.Status,
                                    Drivers = _dpc.Status, PreciseTimes = _hub.Last.Precise },
            Experiment = new ExperimentInfo { On = _exp.On, Condition = _exp.Condition, SecondsLeft = _exp.SecondsLeft },
            Events = events,
            Stutters60 = last60,
        };
        Volatile.Write(ref _current, snap);
    }

    private static double? Round(double? v, int d) => v is null || double.IsNaN(v.Value) ? null : Math.Round(v.Value, d);
}
