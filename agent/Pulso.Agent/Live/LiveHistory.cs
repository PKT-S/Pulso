using Pulso.Agent.Storage;

namespace Pulso.Agent.Live;

/// <summary>
/// Every metric of the live view, once a second, with or without a game: the last hour in memory and 24 h in the
/// database (written in batches every 30 s, older rows dropped), for the detail pages' periods (1 min to 24 h).
/// A row is the <see cref="Keys"/> in order as 32-bit floats (NaN = not measured); new keys only ever go at the end,
/// so older rows read as «not measured» for them.
/// </summary>
public sealed class LiveHistory
{
    public static readonly string[] Keys =
    [
        // frames (only with a game in focus; away = 1 while it is out of focus)
        "fps", "low1", "ft", "away",
        // GPU
        "gpu_temp", "gpu_hot", "gpu_load", "gpu_clock", "gpu_power", "vram", "gpu_fan",
        // CPU
        "cpu_temp", "cpu_load", "cpu_clock", "cpu_power", "ccd0", "ccd1",
        // memory (GB); hard_faults is no longer written: it held pages read a second, not faults (see «faults»)
        "ram_used", "commit", "commit_limit", "hard_faults", "standby", "modified", "free", "game_ram",
        // disk (MB/s, %, ms, °C)
        "disk_read", "disk_write", "disk_busy", "disk_lat", "disk_temp",
        // network (ms, %, Mb/s)
        "ping_gw", "ping_inet", "ping_srv", "loss_inet", "loss_srv", "jitter_inet", "down", "up",
        // what holds the hardware back (codes of HwLimits), the GPU's time per frame, the busiest core, the longest
        // driver DPC/ISR of the second (ms; only while a game runs)
        "gpu_limit", "gpu_busy", "bound", "core_max", "dpc_long",
        // the paging files (GB in use, size), compressed RAM (GB), the disk's read and write latency (ms) and queue
        "pf_used", "pf_size", "compressed", "disk_rlat", "disk_wlat", "disk_queue",
        // hard faults a second of the whole PC, and those with RAM running short (0 while there is enough)
        "faults", "paging",
    ];

    /// <summary>Metrics that are codes: the query counts the seconds of each instead of averaging them.</summary>
    private static readonly string[] Coded = ["gpu_limit", "bound"];

    public const int Day = 86400, MemoryS = 3600;
    private readonly Db _db;
    private readonly object _lock = new();
    private readonly object _flushing = new(); // taken before _lock
    private readonly LinkedList<(long T, float[] V)> _recent = new();
    private readonly List<(long T, float[] V)> _pending = [];
    private long _lastFlush, _lastPrune;

    public LiveHistory(Db db)
    {
        _db = db;
        _db.Exec("CREATE TABLE IF NOT EXISTS history(t INTEGER PRIMARY KEY, v BLOB NOT NULL)");
        // the last hour back into memory after a restart
        var since = Now() - MemoryS;
        foreach (var row in _db.Query("SELECT t, v FROM history WHERE t >= $f ORDER BY t", r => (r.GetInt64(0), Decode((byte[])r.GetValue(1))), ("$f", since)))
            _recent.AddLast(row);
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>This second's reading, from the live snapshot. <paramref name="framesOk"/>: its FPS and lows are the
    /// game's own (in focus, the live window clean).</summary>
    public void Add(LiveSnapshot s, bool framesOk, double? dpcLong = null)
    {
        var v = new float[Keys.Length];
        Array.Fill(v, float.NaN);
        void Put(string key, double? x) { if (x is { } d && double.IsFinite(d)) v[Array.IndexOf(Keys, key)] = (float)d; }
        var game = s.Game is not null;
        if (game && framesOk)
        {
            Put("fps", s.Fps); Put("low1", s.Low1); Put("ft", s.Frametime); Put("gpu_busy", s.GpuBusy);
            Put("bound", HwLimits.Bound(s.Fps, s.Frametime, s.GpuBusy, s.Gpu.Load));
        }
        if (game) Put("dpc_long", dpcLong);
        if (game) Put("away", s.Game!.Background ? 1 : 0);
        var g = s.Gpu;
        Put("gpu_limit", HwLimits.GpuLimit(g.Limit));
        Put("gpu_temp", g.Temp); Put("gpu_hot", g.Hotspot); Put("gpu_load", g.Load); Put("gpu_clock", g.Clock); Put("gpu_power", g.Power); Put("vram", g.Vram); Put("gpu_fan", g.FanRpm);
        var c = s.Cpu;
        Put("cpu_temp", c.Temp); Put("cpu_load", c.Cores.Length > 0 ? c.Cores.Average() : null); Put("core_max", c.Cores.Length > 0 ? c.Cores.Max() : null); Put("cpu_clock", c.Clock); Put("cpu_power", c.Power);
        if (c.CcdLoad is { Length: 2 } cl) { Put("ccd0", cl[0]); Put("ccd1", cl[1]); }
        var m = s.Ram;
        Put("ram_used", m.Used); Put("commit", m.Commit); Put("commit_limit", m.CommitLimit);
        Put("faults", m.HardFaults); Put("paging", m.HardFaults is null ? null : m.Tight ? m.HardFaults : 0);
        Put("standby", m.Standby); Put("modified", m.Modified); Put("free", m.Free); Put("game_ram", m.Game?.Gb);
        if (m.PageFiles.Count > 0) { Put("pf_used", m.PageFiles.Sum(f => f.Used)); Put("pf_size", m.PageFiles.Sum(f => f.Size)); }
        Put("compressed", m.Compressed);
        if (s.Disk is { } d)
        {
            Put("disk_read", d.Read); Put("disk_write", d.Write); Put("disk_busy", d.Busy); Put("disk_lat", d.Latency); Put("disk_temp", d.Temp);
            Put("disk_rlat", d.ReadLatency); Put("disk_wlat", d.WriteLatency); Put("disk_queue", d.Queue);
        }
        var n = s.Net;
        Put("ping_gw", n.GatewayPing); Put("ping_inet", n.InternetPing); Put("ping_srv", n.ServerPing);
        Put("loss_inet", n.InternetLoss); Put("loss_srv", n.ServerLoss); Put("jitter_inet", n.InternetJitter); Put("down", n.Down); Put("up", n.Up);

        var t = Now();
        lock (_lock)
        {
            if (_recent.Last is { } last && last.Value.T == t) _recent.RemoveLast();
            _recent.AddLast((t, v));
            while (_recent.First is { } first && first.Value.T < t - MemoryS) _recent.RemoveFirst();
            _pending.Add((t, v));
        }
        if (t - _lastFlush >= 30) Flush();
        if (t - _lastPrune >= 600) { _lastPrune = t; try { _db.Exec("DELETE FROM history WHERE t < $f", ("$f", t - Day)); } catch { /* next time */ } }
    }

    /// <summary>Writes what is waiting (also when the agent stops). When it returns, what another thread was writing is
    /// written too: a query made next reads it.</summary>
    public void Flush()
    {
        lock (_flushing) WritePending();
    }

    private void WritePending()
    {
        List<(long T, float[] V)> rows;
        lock (_lock) { rows = [.. _pending]; _pending.Clear(); _lastFlush = Now(); }
        if (rows.Count == 0) return;
        try
        {
            _db.Batch(exec =>
            {
                foreach (var (t, v) in rows) exec("INSERT OR REPLACE INTO history(t, v) VALUES ($t, $v)", [("$t", t), ("$v", Encode(v))]);
            });
        }
        catch
        {
            // kept for the next try, but at most an hour: with the database failing for good, the oldest go
            lock (_lock)
            {
                _pending.InsertRange(0, rows);
                if (_pending.Count > MemoryS) _pending.RemoveRange(0, _pending.Count - MemoryS);
            }
        }
    }

    private static byte[] Encode(float[] v)
    {
        var b = new byte[v.Length * 4];
        Buffer.BlockCopy(v, 0, b, 0, b.Length);
        return b;
    }

    private static float[] Decode(byte[] b)
    {
        var v = new float[Keys.Length];
        Array.Fill(v, float.NaN);
        Buffer.BlockCopy(b, 0, v, 0, Math.Min(b.Length, v.Length * 4));
        return v;
    }

    /// <summary>The last <paramref name="seconds"/>: averages and peaks in at most ~300 buckets, and each metric's
    /// figures over every second of the period.</summary>
    public HistoryDto Query(int seconds)
    {
        seconds = Math.Clamp(seconds, 30, Day);
        var to = Now();
        var from = to - seconds;
        List<(long T, float[] V)> rows;
        if (seconds <= MemoryS) lock (_lock) rows = _recent.Where(r => r.T > from).ToList();
        else
        {
            Flush();
            rows = _db.Query("SELECT t, v FROM history WHERE t > $f ORDER BY t", r => (r.GetInt64(0), Decode((byte[])r.GetValue(1))), ("$f", from));
        }
        var step = Math.Max(1, (int)Math.Ceiling(seconds / 300.0));
        var buckets = (seconds + step - 1) / step;
        var dto = new HistoryDto { From = from, To = to, Step = step, Seconds = seconds };
        // the coded ones: seconds of each code (the GPU's limit only under load: idle, it always reads «none»)
        var load = Array.IndexOf(Keys, "gpu_load");
        foreach (var key in Coded)
        {
            var k = Array.IndexOf(Keys, key);
            var counts = new Dictionary<string, int>();
            foreach (var (_, v) in rows)
            {
                if (float.IsNaN(v[k]) || key == "gpu_limit" && !(v[load] >= 60)) continue;
                var code = ((int)v[k]).ToString(System.Globalization.CultureInfo.InvariantCulture);
                counts[code] = counts.GetValueOrDefault(code) + 1;
            }
            if (counts.Count > 0) dto.Counts[key] = counts;
        }
        for (var i = 0; i < buckets; i++) dto.T.Add(i * step);
        for (var k = 0; k < Keys.Length; k++)
        {
            var sum = new double[buckets]; var cnt = new int[buckets]; var max = new double[buckets];
            Array.Fill(max, double.NaN);
            var all = new List<double>(rows.Count);
            foreach (var (t, v) in rows)
            {
                var x = v[k];
                if (float.IsNaN(x)) continue;
                var b = (int)Math.Clamp((t - from - 1) / step, 0, buckets - 1);
                sum[b] += x; cnt[b]++;
                max[b] = double.IsNaN(max[b]) ? x : Math.Max(max[b], x);
                all.Add(x);
            }
            if (all.Count == 0) continue;
            dto.Avg[Keys[k]] = [.. Enumerable.Range(0, buckets).Select(i => cnt[i] > 0 ? Math.Round(sum[i] / cnt[i], 2) : (double?)null)];
            dto.Max[Keys[k]] = [.. Enumerable.Range(0, buckets).Select(i => double.IsNaN(max[i]) ? (double?)null : Math.Round(max[i], 2))];
            all.Sort();
            double P(double q) => Math.Round(all[Math.Clamp((int)Math.Round(q * (all.Count - 1)), 0, all.Count - 1)], 2);
            dto.Stats[Keys[k]] = new HistoryStat(Math.Round(all.Average(), 2), Math.Round(all[0], 2), Math.Round(all[^1], 2), P(0.01), P(0.05), P(0.5), P(0.95), P(0.99), all.Count);
        }
        return dto;
    }
}

public sealed record HistoryStat(double Avg, double Min, double Max, double P1, double P5, double P50, double P95, double P99, int N);

public sealed class HistoryDto
{
    public long From { get; set; }
    public long To { get; set; }
    public int Step { get; set; }
    public int Seconds { get; set; }
    public List<double> T { get; set; } = [];
    public Dictionary<string, double?[]> Avg { get; set; } = [];
    public Dictionary<string, double?[]> Max { get; set; } = [];
    public Dictionary<string, HistoryStat> Stats { get; set; } = [];
    /// <summary>Seconds of each code of the coded metrics (who set the FPS, the GPU's limit).</summary>
    public Dictionary<string, Dictionary<string, int>> Counts { get; set; } = [];
    /// <summary>What the hardware can reach (clock ceilings, power limit, VRAM, cores), to read the figures against.</summary>
    public Dictionary<string, double> Info { get; set; } = [];
    /// <summary>The same in words: how the paging file is set and where, the disk's model and kind.</summary>
    public Dictionary<string, string> Notes { get; set; } = [];
    /// <summary>The programs that used the CPU in the period, busiest first.</summary>
    public List<ProcUse> Procs { get; set; } = [];
}
