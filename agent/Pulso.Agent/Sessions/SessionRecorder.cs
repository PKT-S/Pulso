using System.Diagnostics;
using System.IO.Compression;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Sessions;

/// <summary>
/// Writes one play session: a row in `sessions`, one `samples` row per second, `events` for stutters and
/// Brotli-compressed frametimes every 10 s. Session lows come from a frametime histogram, so memory stays
/// constant however long you play.
/// <para>Two locks: <c>_lock</c> guards what is in memory and is only ever held for an instant, never while writing to the
/// database or compressing, so <see cref="Frame"/> (PresentMon's thread) does not wait for the disk. <c>_io</c> keeps the
/// writes in order, one at a time: it is taken before <c>_lock</c>, never while holding it, and the session (<c>_id</c>,
/// its start) only changes with both held, so holding either is enough to read it.</para>
/// </summary>
public sealed class SessionRecorder(Db db, ILogger<SessionRecorder> log)
{
    private const double BinMs = 0.05;
    private const int Bins = 4000; // 0–200 ms; slower frames go to the overflow list

    private readonly object _io = new();
    private readonly object _lock = new();
    private long _id;
    private long _startMs, _startQpc;
    private long _composed;
    private readonly long[] _hist = new long[Bins];
    private readonly List<double> _overflow = [];
    private long _frames;
    private double _ftSum;
    private readonly List<ushort> _chunk = [];
    private double _chunkT0;
    // full chunks, not saved yet, oldest first (only touched with _io held)
    private readonly Queue<(double T0, ushort[] Frames)> _sealed = new();
    private int _stutters;
    private double? _gpuMax, _cpuMax, _gameRamMax, _ramMax;
    private double _pingSum, _pclSum;
    private int _pclN;
    private int _pingN;
    private string? _server, _driver;
    // seconds out of the game (alt-tab and the like), counted once each
    private long _awayS, _awayLastT = -1;

    public long SessionId { get { lock (_lock) return _id; } }
    public long StartMs { get { lock (_lock) return _startMs; } }
    /// <summary>Session start on the Stopwatch clock (stutter times are placed with it).</summary>
    public long StartQpc { get { lock (_lock) return _startQpc; } }
    public bool Active { get { lock (_lock) return _id != 0; } }

    public void Start(string exe, string name, string? driver)
    {
        lock (_io)
        {
            if (_id != 0) return;
            var startMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var startQpc = Stopwatch.GetTimestamp();
            db.PauseMaintenance(); // before the insert: it would wait for a compaction
            long id;
            try
            {
                id = db.Insert("INSERT INTO sessions(exe, game, start_ms, driver) VALUES ($e, $g, $s, $d)",
                    ("$e", exe), ("$g", name), ("$s", startMs), ("$d", driver));
            }
            catch { db.ResumeMaintenance(); throw; }
            _sealed.Clear();
            lock (_lock)
            {
                _startMs = startMs; _startQpc = startQpc;
                _composed = 0;
                Array.Clear(_hist);
                _overflow.Clear();
                _frames = 0; _ftSum = 0; _stutters = 0; _boxes = 0; _covers = 0; _chunk.Clear();
                _chunkT0 = Elapsed(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); // the frames count from here, usually 0
                _awayS = 0; _awayLastT = -1;
                _gpuMax = _cpuMax = _gameRamMax = _ramMax = null; _pingSum = 0; _pingN = 0; _pclSum = 0; _pclN = 0; _server = null; _driver = driver;
                _id = id;
            }
        }
        log.LogInformation("Session started: {Name} ({Exe})", name, exe);
    }

    /// <summary>Whole seconds of session at that time.</summary>
    private long Elapsed(long nowMs) => (nowMs - _startMs) / 1000;

    /// <summary>The RAM's speed (MT/s), the game's version and Windows' build at this session, for the before/after markers.</summary>
    public void Describe(int? ramSpeed, string? gameVersion, string? osBuild, string? gameSettings = null, string? netLink = null)
    {
        lock (_io)
        {
            if (_id == 0) return;
            db.Exec("UPDATE sessions SET ram_speed=$r, game_version=$g, os_build=$o, game_settings=$gs, net_link=$nl WHERE id=$id",
                ("$r", ramSpeed), ("$g", gameVersion), ("$o", osBuild), ("$gs", gameSettings), ("$nl", netLink), ("$id", _id));
        }
    }

    public void Frame(double ms, byte mode)
    {
        lock (_lock)
        {
            if (_id == 0) return;
            _frames++;
            if (mode == 2) _composed++;
            _ftSum += ms;
            var b = (int)(ms / BinMs);
            if (b < Bins) _hist[b]++; else _overflow.Add(ms);
            _chunk.Add((ushort)Math.Min(65535, Math.Round(ms * 100)));
        }
    }

    public void Sample(double? fps, double? ft, double? low1, double? gpuTemp, double? cpuTemp, double? gpuLoad, double? gpuPower, double? ping, string? server,
                       double? gameRam = null, double? gameHf = null, double? ramUsed = null,
                       double[]? ccdLoad = null, double? otherParked = null, int? gameCcd = null, int? cond = null, double? pcLat = null,
                       double? serverPing = null, double? internetPing = null, bool away = false, Hw? hw = null)
    {
        lock (_io)
        {
            if (_id == 0) return;
            long t;
            lock (_lock)
            {
                t = Elapsed(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                if (gpuTemp is { } g) _gpuMax = Math.Max(_gpuMax ?? g, g);
                if (cpuTemp is { } c) _cpuMax = Math.Max(_cpuMax ?? c, c);
                if (gameRam is { } gr) _gameRamMax = Math.Max(_gameRamMax ?? gr, gr);
                if (ramUsed is { } ru) _ramMax = Math.Max(_ramMax ?? ru, ru);
                if (server is not null && ping is { } p) { _pingSum += p; _pingN++; _server = server; }
                if (pcLat is { } pl) { _pclSum += pl; _pclN++; }
                if (away && t != _awayLastT) { _awayS++; _awayLastT = t; }
                if (t - _chunkT0 >= 10) Seal(t);
            }
            db.Exec("""
                INSERT OR REPLACE INTO samples(session_id, t, fps, ft, low1, gpu_temp, cpu_temp, gpu_load, gpu_power, ping, game_ram, game_hf, ram_used,
                                               ccd0_load, ccd1_load, other_parked, game_ccd, cond, pc_lat, srv_ping, inet_ping, away,
                                               gpu_limit, bound, core_max, cpu_clock, gpu_clock, dpc_long,
                                               mem_commit, mem_limit, faults, pf_used, disk_busy, disk_lat, disk_queue, disk_temp, disk_read, cpu_power)
                VALUES ($id, $t, $fps, $ft, $low, $gt, $ct, $gl, $gp, $ping, $gr, $hf, $ru, $c0, $c1, $op, $gc, $cond, $pcl, $sp, $ip, $away,
                        $glim, $bound, $cmax, $cclk, $gclk, $dpc, $cm, $cl, $hf2, $pf, $db, $dl, $dq, $dt, $dr, $cpw)
                """,
                ("$id", _id), ("$t", t), ("$fps", R(fps)), ("$ft", R(ft)), ("$low", R(low1)), ("$gt", R(gpuTemp)), ("$ct", R(cpuTemp)),
                ("$gl", R(gpuLoad)), ("$gp", R(gpuPower)), ("$ping", server is null ? null : R(ping)),
                ("$gr", R(gameRam)), ("$hf", R(gameHf)), ("$ru", R(ramUsed)),
                ("$c0", R(ccdLoad is { Length: 2 } ? ccdLoad[0] : null)), ("$c1", R(ccdLoad is { Length: 2 } ? ccdLoad[1] : null)),
                ("$op", R(otherParked)), ("$gc", gameCcd), ("$cond", cond), ("$pcl", R(pcLat)), ("$sp", R(serverPing)), ("$ip", R(internetPing)), ("$away", away ? 1 : 0),
                ("$glim", hw?.GpuLimit), ("$bound", hw?.Bound), ("$cmax", R(hw?.CoreMax)), ("$cclk", R(hw?.CpuClock)), ("$gclk", R(hw?.GpuClock)), ("$dpc", R(hw?.DpcLong)),
                ("$cm", R(hw?.Commit)), ("$cl", R(hw?.CommitLimit)), ("$hf2", R(hw?.HardFaults)), ("$pf", R(hw?.PfUsed)),
                ("$db", R(hw?.DiskBusy)), ("$dl", R(hw?.DiskLat)), ("$dq", R(hw?.DiskQueue)), ("$dt", R(hw?.DiskTemp)), ("$dr", R(hw?.DiskRead)), ("$cpw", R(hw?.CpuPower)));
            SaveChunks();
        }
    }

    private static double? R(double? v) => v is null ? null : Math.Round(v.Value, 2);

    /// <summary>Sets the frames so far aside as a chunk to save; the next one starts at <paramref name="t"/>. With both
    /// locks held.</summary>
    private void Seal(double t)
    {
        if (_chunk.Count == 0) return;
        _sealed.Enqueue((_chunkT0, _chunk.ToArray()));
        _chunk.Clear();
        _chunkT0 = t;
    }

    /// <summary>Compresses and saves the sealed chunks, with only <c>_io</c> held. One that cannot be saved stays for the
    /// next time, with those after it.</summary>
    private void SaveChunks()
    {
        while (_sealed.TryPeek(out var chunk))
        {
            using var ms = new MemoryStream();
            using (var br = new BrotliStream(ms, CompressionLevel.Optimal)) br.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<ushort>(chunk.Frames));
            db.Exec("INSERT INTO frame_chunks VALUES ($id, $t0, $data)", ("$id", _id), ("$t0", chunk.T0), ("$data", ms.ToArray()));
            _sealed.Dequeue();
        }
    }

    /// <summary>One analysed stutter. Qpc = when its frame started (Stopwatch clock).</summary>
    public sealed record StutterRow(long Qpc, bool Precise, double Ms, string Cause, string Detail, double? CpuBusy, double? CpuWait,
                                    double? GpuBusy, double? GpuWait, int Mode, double? DpcMs, string? DpcDriver, int Overlap, int? Cond, byte[]? Box);

    private int _boxes;
    /// <summary>At most this many black boxes per session (≈ 5 KB each).</summary>
    public const int MaxBoxes = 600;

    public bool WantsBox { get { lock (_lock) return _id != 0 && _boxes < MaxBoxes; } }

    private int _covers;

    /// <summary>A change in how Windows showed the game, with the windows over it then (at most 300 a session).</summary>
    public void Cover(long qpc, Games.Covers.Snapshot c)
    {
        lock (_io)
        {
            if (_id == 0 || qpc < _startQpc || _covers >= 300) return;
            _covers++;
            db.Exec("INSERT INTO covers(session_id, t, mode, game_class, fills, windows) VALUES ($id, $t, $m, $gc, $f, $w)",
                ("$id", _id), ("$t", Math.Round((qpc - _startQpc) / (double)Stopwatch.Frequency, 3)), ("$m", c.Mode), ("$gc", c.GameClass),
                ("$f", c.GameFillsMonitor ? 1 : 0), ("$w", System.Text.Json.JsonSerializer.Serialize(c.Above, Json)));
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public void Stutter(StutterRow r)
    {
        lock (_io)
        {
            if (_id == 0 || r.Qpc < _startQpc) return;
            lock (_lock)
            {
                _stutters++;
                if (r.Box is not null) _boxes++;
            }
            var t = (r.Qpc - _startQpc) / (double)Stopwatch.Frequency;
            db.Exec("""
                INSERT INTO events(session_id, t, ms, cause, detail, precise, cpu_busy, cpu_wait, gpu_busy, gpu_wait, mode, dpc_ms, dpc_driver, overlap, cond, box)
                VALUES ($id, $t, $ms, $c, $d, $p, $cb, $cw, $gb, $gw, $m, $dm, $dd, $o, $cond, $box)
                """,
                ("$id", _id), ("$t", Math.Round(t, 3)), ("$ms", Math.Round(r.Ms, 1)), ("$c", r.Cause), ("$d", r.Detail), ("$p", r.Precise ? 1 : 0),
                ("$cb", R(r.CpuBusy)), ("$cw", R(r.CpuWait)), ("$gb", R(r.GpuBusy)), ("$gw", R(r.GpuWait)), ("$m", r.Mode),
                ("$dm", R(r.DpcMs)), ("$dd", r.DpcDriver), ("$o", r.Overlap), ("$cond", r.Cond), ("$box", r.Box));
        }
    }

    /// <summary>A second's limits: the GPU's (<see cref="Live.HwLimits"/> codes), who set the FPS, the busiest core,
    /// the fastest core's and the GPU's clocks, the longest driver DPC/ISR (ms).</summary>
    public sealed record Hw(int? GpuLimit, int? Bound, double? CoreMax, double? CpuClock, double? GpuClock, double? DpcLong,
        double? Commit = null, double? CommitLimit = null, double? HardFaults = null, double? PfUsed = null,
        double? DiskBusy = null, double? DiskLat = null, double? DiskQueue = null, double? DiskTemp = null, double? DiskRead = null, double? CpuPower = null);

    /// <summary>
    /// Over the games since <paramref name="fromMs"/> (one or all), in focus: who set the frame rate, the GPU's limits
    /// under load, how often the CPU hit each of its own (a core at full, hot, clocks well under its top, a long driver
    /// DPC), the figures behind them, and the other programs that used the CPU in those games.
    /// </summary>
    public HwLimitsDto HwLimits(long fromMs, string? exe, double? cpuClockMax, double? ramTotal = null)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var dto = new HwLimitsDto();
        const string where = "FROM samples x JOIN sessions s ON s.id = x.session_id WHERE s.start_ms >= $f AND ($e IS NULL OR s.exe = $e COLLATE NOCASE) AND COALESCE(x.away, 0) = 0";
        (string, object?)[] p = [("$f", fromMs), ("$e", exe)];
        foreach (var (e, b, n) in db.Query($"SELECT s.exe, x.bound, COUNT(*) {where} AND x.bound IS NOT NULL GROUP BY s.exe, x.bound", r => (r.GetString(0).ToLowerInvariant(), r.GetInt32(1).ToString(inv), r.GetInt32(2)), p))
        {
            dto.Bound[b] = dto.Bound.GetValueOrDefault(b) + n;
            if (!dto.ByGame.TryGetValue(e, out var g)) dto.ByGame[e] = g = [];
            g[b] = g.GetValueOrDefault(b) + n;
        }
        foreach (var (l, n) in db.Query($"SELECT x.gpu_limit, COUNT(*) {where} AND x.gpu_limit IS NOT NULL AND x.gpu_load >= 60 GROUP BY x.gpu_limit", r => (r.GetInt32(0).ToString(inv), r.GetInt32(1)), p))
            dto.GpuLimit[l] = n;
        var clockMax = cpuClockMax ?? 0;
        var row = db.Query($"""
            SELECT COUNT(x.core_max), SUM(x.core_max >= 90), SUM(x.cpu_temp >= 85), SUM(x.cpu_clock < $cm * 0.8), SUM(x.dpc_long >= 0.5), COUNT(x.dpc_long),
                   AVG(x.gpu_temp), MAX(x.gpu_temp), AVG(x.gpu_clock), AVG(x.gpu_load), AVG(x.gpu_power), AVG(x.cpu_temp), MAX(x.cpu_temp), AVG(x.cpu_clock), AVG(x.core_max), MAX(x.dpc_long),
                   MIN(CASE WHEN x.core_max IS NOT NULL THEN s.start_ms + x.t * 1000 END)
            {where}
            """, r =>
        {
            double? D(int i) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), 1);
            int I(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
            return (Cpu: I(0), CoreFull: I(1), Hot: I(2), Slow: I(3), Dpc: I(4), DpcN: I(5),
                GpuTemp: D(6), GpuTempMax: D(7), GpuClock: D(8), GpuLoad: D(9), GpuPower: D(10), CpuTemp: D(11), CpuTempMax: D(12), CpuClock: D(13), CoreMax: D(14), DpcMax: D(15),
                Since: r.IsDBNull(16) ? (long?)null : r.GetInt64(16));
        }, [.. p, ("$cm", clockMax)]).FirstOrDefault();
        dto.CpuSeconds = row.Cpu; dto.DpcSeconds = row.DpcN;
        dto.Cpu["core_full"] = row.CoreFull; dto.Cpu["hot"] = row.Hot; dto.Cpu["slow"] = clockMax > 0 ? row.Slow : 0; dto.Cpu["dpc"] = row.Dpc;
        void Fig(string k, double? v) { if (v is { } x) dto.Figures[k] = x; }
        Fig("gpu_temp", row.GpuTemp); Fig("gpu_temp_max", row.GpuTempMax); Fig("gpu_clock", row.GpuClock); Fig("gpu_load", row.GpuLoad); Fig("gpu_power", row.GpuPower);
        Fig("cpu_temp", row.CpuTemp); Fig("cpu_temp_max", row.CpuTempMax); Fig("cpu_clock", row.CpuClock); Fig("core_max", row.CoreMax); Fig("dpc_max", row.DpcMax);
        Fig("cpu_clock_max", cpuClockMax);
        dto.Since = row.Since;

        // memory and disk: how often each was at its limit, and the figures behind
        var mem = db.Query($"""
            SELECT COUNT(x.mem_commit), SUM(x.ram_used >= $rt * 0.9), SUM(x.mem_commit >= x.mem_limit * 0.9), SUM(x.faults >= 300 AND {RamInfo.TightSql}), SUM(x.game_hf >= 50 AND {RamInfo.TightSql}),
                   COUNT(x.disk_busy), SUM(x.disk_busy >= 90), SUM(x.disk_lat >= 20), SUM(x.disk_queue >= 4), SUM(x.disk_temp >= 70),
                   AVG(x.ram_used), MAX(x.ram_used), MAX(x.mem_commit), MAX(x.mem_limit), MAX(x.pf_used), MAX(x.game_ram), AVG(x.faults), MAX(x.faults),
                   AVG(x.disk_lat), MAX(x.disk_lat), AVG(x.disk_busy), MAX(x.disk_read), MAX(x.disk_temp), MIN(CASE WHEN x.mem_commit IS NOT NULL THEN s.start_ms + x.t * 1000 END), COUNT(x.faults)
            {where}
            """, r =>
        {
            int I(int i) => r.IsDBNull(i) ? 0 : r.GetInt32(i);
            double? D(int i) => r.IsDBNull(i) ? null : Math.Round(r.GetDouble(i), 2);
            dto.MemSeconds = I(0); dto.DiskSeconds = I(5); dto.FaultSeconds = I(24);
            dto.Mem["ram_full"] = ramTotal > 0 ? I(1) : 0; dto.Mem["commit_full"] = I(2); dto.Mem["hard_faults"] = I(3); dto.Mem["game_paging"] = I(4);
            dto.Disk["busy"] = I(6); dto.Disk["slow"] = I(7); dto.Disk["queue"] = I(8); dto.Disk["hot"] = I(9);
            void G(string k, int i) { if (D(i) is { } x) dto.Figures[k] = x; }
            G("ram_used", 10); G("ram_used_max", 11); G("commit_max", 12); G("commit_limit", 13); G("pf_used_max", 14); G("game_ram_max", 15); G("faults", 16); G("faults_max", 17);
            G("disk_lat", 18); G("disk_lat_max", 19); G("disk_busy", 20); G("disk_read_max", 21); G("disk_temp_max", 22);
            return r.IsDBNull(23) ? (long?)null : r.GetInt64(23);
        }, [.. p, ("$rt", ramTotal ?? 0)]).FirstOrDefault();
        dto.MemSince = mem;
        // the other programs in those games, by their usual share (of one core, so over the whole CPU)
        var cores = Math.Max(1, Environment.ProcessorCount);
        dto.Procs = db.Query("""
            SELECT p.name, AVG(p.normal), MAX(p.at_stutters), SUM(p.flagged), COUNT(*) FROM procs p JOIN sessions s ON s.id = p.session_id
            WHERE s.start_ms >= $f AND ($e IS NULL OR s.exe = $e COLLATE NOCASE) GROUP BY p.name COLLATE NOCASE ORDER BY AVG(p.normal) DESC LIMIT 8
            """, r => new HwProc(r.GetString(0), Math.Round(r.GetDouble(1) / cores, 2), r.IsDBNull(2) ? 0 : Math.Round(r.GetDouble(2) / cores, 2), r.IsDBNull(3) ? 0 : r.GetInt32(3), r.GetInt32(4)), p);
        return dto;
    }

    /// <summary>What drivers and other programs did over the session; written once, when it ends.</summary>
    public void SaveCauses(List<(string Driver, Sensors.DpcMonitor.Agg Agg)> drivers, List<Games.ProcessCpu.ProcStat> procs, double? sensorDuty)
    {
        lock (_io)
        {
            if (_id == 0) return;
            var id = _id;
            double? composed;
            lock (_lock) composed = _frames > 0 ? Math.Round((double)_composed / _frames, 4) : null;
            db.Batch(exec =>
            {
                // again when the session could not be closed the first time
                exec("DELETE FROM drivers WHERE session_id=$id", [("$id", id)]);
                exec("DELETE FROM procs WHERE session_id=$id", [("$id", id)]);
                foreach (var (d, a) in drivers.Take(40))
                    exec("INSERT INTO drivers VALUES ($id, $n, $c, $t, $m, $o1, $o4)",
                        [("$id", id), ("$n", d), ("$c", a.Count), ("$t", Math.Round(a.TotalMs, 1)), ("$m", Math.Round(a.MaxMs, 3)), ("$o1", a.Over1), ("$o4", a.Over4)]);
                foreach (var p in procs)
                    exec("INSERT INTO procs(session_id, name, normal, at_stutters, flagged, stutters, gpu_normal, gpu_at) VALUES ($id, $n, $nm, $a, $f, $s, $gn, $ga)",
                        [("$id", id), ("$n", p.Name), ("$nm", p.Normal), ("$a", p.AtStutters), ("$f", p.Flagged), ("$s", p.Stutters), ("$gn", p.GpuNormal), ("$ga", p.GpuAtStutters)]);
                exec("UPDATE sessions SET composed=$c, sensor_duty=$d WHERE id=$id",
                    [("$c", composed), ("$d", sensorDuty), ("$id", id)]);
            });
        }
    }

    /// <summary>The overlays that hooked into the game (names, comma-separated), written when it ends.</summary>
    public void SaveOverlays(IReadOnlyCollection<string> overlays)
    {
        lock (_io)
        {
            if (_id == 0) return;
            db.Exec("UPDATE sessions SET overlays=$o WHERE id=$id", ("$o", string.Join(", ", overlays.Order(StringComparer.OrdinalIgnoreCase))), ("$id", _id));
        }
    }

    /// <summary>Closes the session. If it cannot be saved it stays open, to be closed again; the frames that arrive while it
    /// is being saved are not in it.</summary>
    public void End()
    {
        lock (_io)
        {
            if (_id == 0) return;
            var id = _id;
            double minutes;
            (string, object?)[]? figures = null;
            lock (_lock)
            {
                var endMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                minutes = (endMs - _startMs) / 60000.0;
                if (minutes >= Options.MinMinutes && _frames >= 100)
                {
                    Seal((endMs - _startMs) / 1000.0);
                    figures = Figures(id, endMs);
                }
            }
            if (figures is null)
            {
                Delete(id);
                log.LogInformation("Session {Id} discarded ({Minutes:0.0} min)", id, minutes);
            }
            else
            {
                SaveChunks();
                Close(id, figures);
                log.LogInformation("Session {Id} saved: {Minutes:0.0} min", id, minutes);
            }
            lock (_lock) _id = 0;
            db.ResumeMaintenance();
        }
    }

    /// <summary>The session's own figures. With both locks held.</summary>
    private (string, object?)[] Figures(long id, long endMs) =>
    [
        ("$end", endMs), ("$f", _frames), ("$fps", Math.Round(1000 / (_ftSum / _frames), 1)),
        ("$l1", Math.Round(Low(0.01), 1)), ("$l01", Math.Round(Low(0.001), 1)), ("$g", _gpuMax), ("$c", _cpuMax),
        ("$p", _pingN > 0 ? Math.Round(_pingSum / _pingN, 1) : null), ("$s", _stutters), ("$srv", _server),
        ("$grm", R(_gameRamMax)), ("$rm", R(_ramMax)), ("$pcl", _pclN >= 30 ? Math.Round(_pclSum / _pclN, 1) : null), ("$aw", (double)_awayS), ("$id", id),
    ];

    /// <summary>The figures and those worked out from the samples, together: a session is never seen half closed.</summary>
    private void Close(long id, (string, object?)[] figures) => db.Batch(exec =>
    {
        exec("""
            UPDATE sessions SET end_ms=$end, frames=$f, fps=$fps, low1=$l1, low01=$l01, gpu_max=$g, cpu_max=$c,
              ping_avg=$p, stutters=$s, server=$srv, game_ram_max=$grm, ram_max=$rm, pc_latency=$pcl, away_s=$aw WHERE id=$id
            """, figures);
        exec("""
            UPDATE sessions SET gpu_hot = COALESCE((SELECT AVG(sa.gpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.gpu_temp IS NOT NULL), -1),
                                cpu_hot = COALESCE((SELECT AVG(sa.cpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.cpu_temp IS NOT NULL), -1),
                                gpu_wh = (SELECT SUM(sa.gpu_power) / 3600.0 FROM samples sa WHERE sa.session_id = sessions.id),
                                cpu_wh = (SELECT SUM(sa.cpu_power) / 3600.0 FROM samples sa WHERE sa.session_id = sessions.id)
            WHERE id = $id
            """, [("$id", id)]);
    });

    /// <summary>FPS equivalent of the mean of the slowest <paramref name="share"/> of frames.</summary>
    private double Low(double share)
    {
        var need = Math.Max(1, (long)(_frames * share));
        double sum = 0;
        long taken = 0;
        foreach (var v in _overflow.OrderDescending())
        {
            if (taken == need) break;
            sum += v; taken++;
        }
        for (var b = Bins - 1; b >= 0 && taken < need; b--)
        {
            if (_hist[b] == 0) continue;
            var k = Math.Min(_hist[b], need - taken);
            sum += k * (b + 0.5) * BinMs;
            taken += k;
        }
        return 1000 / (sum / taken);
    }

    private void Delete(long id) => db.Batch(exec =>
    {
        foreach (var t in new[] { "samples", "events", "frame_chunks", "drivers", "procs", "covers" }) exec($"DELETE FROM {t} WHERE session_id=$id", [("$id", id)]);
        exec("DELETE FROM sessions WHERE id=$id", [("$id", id)]);
    });

    /// <summary>Sessions left open by a crash or power cut: close them from what was saved.</summary>
    public void RecoverOpenSessions()
    {
        var open = db.Query("SELECT id, start_ms FROM sessions WHERE end_ms IS NULL", r => (r.GetInt64(0), r.GetInt64(1)));
        foreach (var (id, start) in open)
        {
            var agg = db.Query("""
                SELECT MAX(t), AVG(fps), MAX(gpu_temp), MAX(cpu_temp), AVG(ping), MAX(game_ram), MAX(ram_used),
                       (SELECT COUNT(*) FROM events WHERE session_id=$id)
                FROM samples WHERE session_id=$id
                """, r => (T: r.IsDBNull(0) ? 0 : r.GetInt64(0), Fps: Db.D(r, 1), G: Db.D(r, 2), C: Db.D(r, 3), P: Db.D(r, 4), Gr: Db.D(r, 5), Ru: Db.D(r, 6), S: r.GetInt32(7)), ("$id", id))[0];
            if (agg.T < Options.MinMinutes * 60) { Delete(id); continue; }
            var lows = db.Query("SELECT low1 FROM samples WHERE session_id=$id AND low1 IS NOT NULL ORDER BY low1", r => r.GetDouble(0), ("$id", id));
            double? low = lows.Count > 0 ? lows[(int)(lows.Count * 0.05)] : null; // approximate after a crash
            db.Exec("UPDATE sessions SET end_ms=$e, fps=$f, low1=$l, gpu_max=$g, cpu_max=$c, ping_avg=$p, stutters=$s, game_ram_max=$grm, ram_max=$rm WHERE id=$id",
                ("$e", start + agg.T * 1000), ("$f", agg.Fps), ("$l", low), ("$g", agg.G), ("$c", agg.C), ("$p", agg.P), ("$s", agg.S),
                ("$grm", agg.Gr), ("$rm", agg.Ru), ("$id", id));
        }
    }
}
