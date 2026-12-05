using System.Diagnostics;

namespace Pulso.Agent.Frames;

/// <summary>
/// Receives every frame PresentMon sees. Keeps a present-rate per process (used to detect games) and,
/// for the one process being tracked, a 10-second window with the live statistics and stutter detection.
/// </summary>
public sealed class FrameHub
{
    public const double WindowS = 10;
    public const double StutterMinMs = 25;
    public const double StutterFactor = 2.5;

    private readonly object _lock = new();
    private readonly Dictionary<int, RateCounter> _rates = new();

    // Tracked process
    private int _pid;
    private double _clock; // seconds of frame time since tracking started
    private readonly Queue<WinFrame> _window = new();
    private readonly List<(long Seq, double X, double Ms)> _feed = new();
    private long _seq;
    private double _median = 0;
    private long _lastStutterQpc;

    // Black box: the tracked game's last frames with their timings, so each stutter can be saved with the 2 s around it.
    // 8192 frames ≈ 34 s at 240 FPS, 8 s at 1000; 36 bytes each (≈ 300 KB, allocated once).
    private const int RingSize = 8192;
    private readonly BoxFrame[] _ring = new BoxFrame[RingSize];
    private long _ringN;
    private long _lastQpc;
    private bool _precise;

    // Focus: while the game is not the foreground window (alt-tab) many games throttle themselves on purpose
    // (Source 2 sleeps ~20 ms a frame), and the switch itself drops a few frames. Those are not stutters of the game:
    // they are not raised as stutters and not counted in the session's figures. Checked at most every 100 ms.
    private const long RefocusGraceMs = 2500;
    private long _focusCheck, _unfocusedAt = long.MinValue / 2;
    private bool _focused = true;

    /// <summary>The tracked game is in the foreground (and has been for a moment).</summary>
    public bool Focused => _focused && Environment.TickCount64 - _unfocusedAt > RefocusGraceMs;

    /// <summary>The live window holds only frames in focus (it starts empty on every return) and a second of them at
    /// least: its FPS and lows are the game's own.</summary>
    public bool WindowClean => _focused && Environment.TickCount64 - _unfocusedAt > RefocusGraceMs + 1000;

    /// <summary>Raised (on the PresentMon thread) for every frame of the tracked process.</summary>
    public event Action<double, byte>? TrackedFrame;
    /// <summary>Raised (on the PresentMon thread) when the game's presentation settles on another mode for 30 frames
    /// (1 the game alone on the screen, 2 composed by Windows), with the start of the first of them; also for the first mode seen.</summary>
    public event Action<byte, long>? ModeChanged;
    private byte _runMode, _stableMode;
    private long _stableSince;

    /// <summary>How Windows shows the game now (0 not known yet, 1 alone on the screen, 2 composed) and since when (TickCount64).</summary>
    public (byte Mode, long Since) Presentation { get { lock (_lock) return (_stableMode, _stableSince); } }
    private int _runN;
    private long _runQpc;

    /// <summary>Raised when a tracked frame is a stutter (at most one a second), with the frame and the median frame time.</summary>
    public event Action<BoxFrame, double>? Stutter;

    /// <summary>A frame of the tracked game. Qpc = when the CPU started it (Stopwatch ticks); NaN = not measured.</summary>
    public readonly record struct BoxFrame(long Qpc, float Ms, float CpuBusy, float CpuWait, float GpuBusy, float GpuWait, byte Mode)
    {
        public long EndQpc => Qpc + (long)(Ms / 1000.0 * Stopwatch.Frequency);
    }

    private readonly record struct WinFrame(double X, double Ms, double? Gpu, double? Lat, double? Pcl);

    private sealed class RateCounter
    {
        public string App = "";
        public readonly int[] Buckets = new int[3];
        public long Second;
    }

    private static float F(double? v) => v is { } x ? (float)x : float.NaN;

    public void Add(in Frame f)
    {
        var nowSec = Environment.TickCount64 / 1000;
        var tick = Environment.TickCount64;
        // focus first: the frames out of it (and just back) stay out of the live window, so its FPS and lows never mix
        // the game's own frames with the throttled ones from the background
        var tracked = f.Pid == _pid && _pid != 0;
        if (tracked && tick - _focusCheck >= 100)
        {
            _focusCheck = tick;
            _focused = Games.Win32.Foreground().Pid == f.Pid;
        }
        if (tracked && !_focused) _unfocusedAt = tick;
        var counted = tick - _unfocusedAt > RefocusGraceMs; // not in the background, nor just back from it
        BoxFrame box;
        lock (_lock)
        {
            if (!_rates.TryGetValue(f.Pid, out var r)) _rates[f.Pid] = r = new RateCounter { Second = nowSec };
            r.App = f.App;
            Roll(r, nowSec);
            r.Buckets[nowSec % 3]++;

            if (f.Pid != _pid || _pid == 0) return;
            _clock += f.Ms / 1000;
            // Without PresentMon's own time, the arrival time (up to ~1 s late) is the best there is.
            _precise = f.Qpc > 0;
            var qpc = f.Qpc > 0 ? f.Qpc : Stopwatch.GetTimestamp() - (long)(f.Ms / 1000 * Stopwatch.Frequency);
            box = new BoxFrame(qpc, (float)f.Ms, F(f.CpuBusy), F(f.CpuWait), F(f.GpuBusy), F(f.GpuWait), f.Mode);
            _ring[_ringN++ % RingSize] = box;
            _lastQpc = qpc;
            if (counted) _window.Enqueue(new WinFrame(_clock, f.Ms, f.GpuBusy, f.Latency, f.PcLatency));
            else _window.Clear();
            while (_window.Count > 0 && _window.Peek().X < _clock - WindowS) _window.Dequeue();
            _feed.Add((++_seq, _clock, f.Ms));
            if (_feed.Count > 12000) _feed.RemoveRange(0, _feed.Count - 10000);
        }
        if (!counted) return; // in the background, or just back from it

        TrackedFrame?.Invoke(f.Ms, f.Mode);
        if (f.Mode != 0)
        {
            if (f.Mode != _runMode) { _runMode = f.Mode; _runN = 0; _runQpc = box.Qpc; }
            if (++_runN == 30 && _runMode != _stableMode)
            {
                lock (_lock) { _stableMode = _runMode; _stableSince = Environment.TickCount64; }
                ModeChanged?.Invoke(_runMode, _runQpc);
            }
        }
        if (_median > 0 && f.Ms >= StutterMinMs && f.Ms >= StutterFactor * _median && box.Qpc - _lastStutterQpc > Stopwatch.Frequency)
        {
            _lastStutterQpc = box.Qpc;
            Stutter?.Invoke(box, _median);
        }
    }

    private static void Roll(RateCounter r, long nowSec)
    {
        if (nowSec - r.Second >= 3) Array.Clear(r.Buckets);
        else for (var s = r.Second + 1; s <= nowSec; s++) r.Buckets[s % 3] = 0;
        r.Second = nowSec;
    }

    /// <summary>Presents per second over the last ~2 full seconds, by process.</summary>
    public Dictionary<int, (string App, double Fps)> Rates()
    {
        var nowSec = Environment.TickCount64 / 1000;
        lock (_lock)
        {
            var dead = new List<int>();
            var result = new Dictionary<int, (string, double)>();
            foreach (var (pid, r) in _rates)
            {
                Roll(r, nowSec);
                var fps = (r.Buckets[(nowSec + 2) % 3] + r.Buckets[(nowSec + 1) % 3]) / 2.0; // the two completed seconds
                if (fps == 0 && r.Buckets[nowSec % 3] == 0) { dead.Add(pid); continue; }
                result[pid] = (r.App, fps);
            }
            foreach (var d in dead) _rates.Remove(d);
            return result;
        }
    }

    public void Track(int pid)
    {
        lock (_lock)
        {
            if (pid == _pid) return;
            _pid = pid;
            _clock = 0;
            _ringN = 0;
            _lastQpc = 0;
            _window.Clear();
            _feed.Clear();
            _median = 0;
            _runMode = _stableMode = 0;
            _runN = 0;
        }
    }

    public int TrackedPid { get { lock (_lock) return _pid; } }

    /// <summary>Start time of the newest tracked frame (Stopwatch ticks), and whether it came from PresentMon itself.</summary>
    public (long Qpc, bool Precise) Last { get { lock (_lock) return (_lastQpc, _precise); } }

    /// <summary>The tracked frames that started between the two times (oldest first); empty if they have left the buffer.</summary>
    public List<BoxFrame> Box(long fromQpc, long toQpc)
    {
        var list = new List<BoxFrame>(1024);
        lock (_lock)
        {
            var first = Math.Max(0, _ringN - RingSize);
            for (var i = _ringN - 1; i >= first; i--)
            {
                var b = _ring[i % RingSize];
                if (b.Qpc < fromQpc) break;
                if (b.Qpc <= toQpc) list.Add(b);
            }
        }
        list.Reverse();
        return list;
    }

    /// <summary>PcLatency: the PC latency NVIDIA Reflex games report (input to frame on screen, ms); null in other games.</summary>
    public sealed record Stats(double? Fps, double? Low1, double? Low01, double? Frametime, double? GpuBusy, double? Latency, double? Pacing, int Frames,
                               double? PcLatency = null);

    /// <summary>Live statistics over the window; also refreshes the median used for stutter detection.</summary>
    public Stats Compute()
    {
        WinFrame[] w;
        double clock;
        lock (_lock) { w = _window.ToArray(); clock = _clock; }
        if (w.Length < 10) { _median = 0; return new Stats(null, null, null, null, null, null, null, w.Length); }

        var sorted = new double[w.Length];
        for (var i = 0; i < w.Length; i++) sorted[i] = w[i].Ms;
        Array.Sort(sorted);
        _median = sorted[sorted.Length / 2];

        double Worst(double share)
        {
            var n = Math.Max(1, (int)(sorted.Length * share));
            double t = 0;
            for (var i = sorted.Length - n; i < sorted.Length; i++) t += sorted[i];
            return 1000 / (t / n);
        }

        int last1 = 0; double sum1 = 0, gpu = 0, gpuFt = 0, lat = 0, pcl = 0; int latN = 0, pclN = 0;
        foreach (var f in w)
        {
            if (f.X < clock - 1) continue;
            last1++; sum1 += f.Ms;
            if (f.Gpu is { } g) { gpu += g; gpuFt += f.Ms; }
            if (f.Lat is { } l && l > 0) { lat += l; latN++; }
            if (f.Pcl is { } pl) { pcl += pl; pclN++; }
        }
        var steady = 0;
        foreach (var v in sorted) if (Math.Abs(v - _median) <= _median * 0.25) steady++;

        return new Stats(
            last1 > 0 ? 1000 / (sum1 / last1) : null,
            Worst(0.01), Worst(0.001),
            last1 > 0 ? sum1 / last1 : null,
            gpuFt > 0 ? Math.Min(1, gpu / gpuFt) : null,
            latN > 0 ? lat / latN : null,
            (double)steady / sorted.Length,
            w.Length,
            pclN > 0 ? pcl / pclN : null);
    }

    /// <summary>Frames after <paramref name="sinceSeq"/> (for one WebSocket client), capped to the window.</summary>
    public (List<double[]> Frames, long Seq) FramesSince(long sinceSeq)
    {
        lock (_lock)
        {
            var list = new List<double[]>();
            var start = _feed.FindIndex(f => f.Seq > sinceSeq);
            if (start < 0) return (list, _seq);
            var minX = _clock - WindowS;
            for (var i = start; i < _feed.Count; i++)
                if (_feed[i].X >= minX) list.Add([Math.Round(_feed[i].X, 4), Math.Round(_feed[i].Ms, 3)]);
            return (list, _seq);
        }
    }
}
