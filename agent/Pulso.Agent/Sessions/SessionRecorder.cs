using System.Diagnostics;
using System.IO.Compression;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Sessions;

/// <summary>
/// Writes one play session: a row in `sessions`, one `samples` row per second, `events` for stutters and
/// Brotli-compressed frametimes every 10 s. Session lows come from a frametime histogram, so memory stays
/// constant however long you play.
/// </summary>
public sealed class SessionRecorder(Db db, ILogger<SessionRecorder> log)
{
    private const double BinMs = 0.05;
    private const int Bins = 4000; // 0–200 ms; slower frames go to the overflow list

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
    private int _stutters;
    private double? _gpuMax, _cpuMax, _gameRamMax, _ramMax;
    private double _pingSum, _pclSum;
    private int _pclN;
    private int _pingN;
    private string? _server, _driver;

    public long SessionId { get { lock (_lock) return _id; } }
    public long StartMs { get { lock (_lock) return _startMs; } }
    /// <summary>Session start on the Stopwatch clock (stutter times are placed with it).</summary>
    public long StartQpc { get { lock (_lock) return _startQpc; } }
    public bool Active { get { lock (_lock) return _id != 0; } }

    public void Start(string exe, string name, string? driver)
    {
        lock (_lock)
        {
            if (_id != 0) return;
            _startMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _startQpc = Stopwatch.GetTimestamp();
            _composed = 0;
            _id = db.Insert("INSERT INTO sessions(exe, game, start_ms, driver) VALUES ($e, $g, $s, $d)",
                ("$e", exe), ("$g", name), ("$s", _startMs), ("$d", driver));
            Array.Clear(_hist);
            _overflow.Clear();
            _frames = 0; _ftSum = 0; _stutters = 0; _boxes = 0; _covers = 0; _chunk.Clear(); _chunkT0 = 0;
            _gpuMax = _cpuMax = _gameRamMax = _ramMax = null; _pingSum = 0; _pingN = 0; _pclSum = 0; _pclN = 0; _server = null; _driver = driver;
        }
        log.LogInformation("Session started: {Name} ({Exe})", name, exe);
    }

    /// <summary>The RAM's speed (MT/s), the game's version and Windows' build at this session, for the before/after markers.</summary>
    public void Describe(int? ramSpeed, string? gameVersion, string? osBuild, string? gameSettings = null, string? netLink = null)
    {
        lock (_lock)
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
                       double? serverPing = null, double? internetPing = null)
    {
        lock (_lock)
        {
            if (_id == 0) return;
            var t = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _startMs) / 1000;
            if (gpuTemp is { } g) _gpuMax = Math.Max(_gpuMax ?? g, g);
            if (cpuTemp is { } c) _cpuMax = Math.Max(_cpuMax ?? c, c);
            if (gameRam is { } gr) _gameRamMax = Math.Max(_gameRamMax ?? gr, gr);
            if (ramUsed is { } ru) _ramMax = Math.Max(_ramMax ?? ru, ru);
            if (server is not null && ping is { } p) { _pingSum += p; _pingN++; _server = server; }
            if (pcLat is { } pl) { _pclSum += pl; _pclN++; }
            db.Exec("""
                INSERT OR REPLACE INTO samples(session_id, t, fps, ft, low1, gpu_temp, cpu_temp, gpu_load, gpu_power, ping, game_ram, game_hf, ram_used,
                                               ccd0_load, ccd1_load, other_parked, game_ccd, cond, pc_lat, srv_ping, inet_ping)
                VALUES ($id, $t, $fps, $ft, $low, $gt, $ct, $gl, $gp, $ping, $gr, $hf, $ru, $c0, $c1, $op, $gc, $cond, $pcl, $sp, $ip)
                """,
                ("$id", _id), ("$t", t), ("$fps", R(fps)), ("$ft", R(ft)), ("$low", R(low1)), ("$gt", R(gpuTemp)), ("$ct", R(cpuTemp)),
                ("$gl", R(gpuLoad)), ("$gp", R(gpuPower)), ("$ping", server is null ? null : R(ping)),
                ("$gr", R(gameRam)), ("$hf", R(gameHf)), ("$ru", R(ramUsed)),
                ("$c0", R(ccdLoad is { Length: 2 } ? ccdLoad[0] : null)), ("$c1", R(ccdLoad is { Length: 2 } ? ccdLoad[1] : null)),
                ("$op", R(otherParked)), ("$gc", gameCcd), ("$cond", cond), ("$pcl", R(pcLat)), ("$sp", R(serverPing)), ("$ip", R(internetPing)));
            if (_chunk.Count > 0 && t - _chunkT0 >= 10) FlushChunk(t);
        }
    }

    private static double? R(double? v) => v is null ? null : Math.Round(v.Value, 2);

    private void FlushChunk(double t)
    {
        var bytes = new byte[_chunk.Count * 2];
        Buffer.BlockCopy(_chunk.ToArray(), 0, bytes, 0, bytes.Length);
        using var ms = new MemoryStream();
        using (var br = new BrotliStream(ms, CompressionLevel.Optimal)) br.Write(bytes);
        db.Exec("INSERT INTO frame_chunks VALUES ($id, $t0, $data)", ("$id", _id), ("$t0", _chunkT0), ("$data", ms.ToArray()));
        _chunk.Clear();
        _chunkT0 = t;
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
        lock (_lock)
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
        lock (_lock)
        {
            if (_id == 0 || r.Qpc < _startQpc) return;
            _stutters++;
            if (r.Box is not null) _boxes++;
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

    /// <summary>What drivers and other programs did over the session; written once, when it ends.</summary>
    public void SaveCauses(List<(string Driver, Sensors.DpcMonitor.Agg Agg)> drivers, List<Games.ProcessCpu.ProcStat> procs, double? sensorDuty)
    {
        lock (_lock)
        {
            if (_id == 0) return;
            var id = _id;
            db.Batch(exec =>
            {
                foreach (var (d, a) in drivers.Take(40))
                    exec("INSERT INTO drivers VALUES ($id, $n, $c, $t, $m, $o1, $o4)",
                        [("$id", id), ("$n", d), ("$c", a.Count), ("$t", Math.Round(a.TotalMs, 1)), ("$m", Math.Round(a.MaxMs, 3)), ("$o1", a.Over1), ("$o4", a.Over4)]);
                foreach (var p in procs)
                    exec("INSERT INTO procs VALUES ($id, $n, $nm, $a, $f, $s)",
                        [("$id", id), ("$n", p.Name), ("$nm", p.Normal), ("$a", p.AtStutters), ("$f", p.Flagged), ("$s", p.Stutters)]);
                exec("UPDATE sessions SET composed=$c, sensor_duty=$d WHERE id=$id",
                    [("$c", _frames > 0 ? Math.Round((double)_composed / _frames, 4) : null), ("$d", sensorDuty), ("$id", id)]);
            });
        }
    }

    public void End()
    {
        long id;
        lock (_lock)
        {
            if (_id == 0) return;
            id = _id;
            var endMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_chunk.Count > 0) FlushChunk((endMs - _startMs) / 1000.0);
            var minutes = (endMs - _startMs) / 60000.0;
            if (minutes < Options.MinMinutes || _frames < 100)
            {
                Delete(id);
                log.LogInformation("Session {Id} discarded ({Minutes:0.0} min)", id, minutes);
            }
            else
            {
                db.Exec("""
                    UPDATE sessions SET end_ms=$end, frames=$f, fps=$fps, low1=$l1, low01=$l01, gpu_max=$g, cpu_max=$c,
                      ping_avg=$p, stutters=$s, server=$srv, game_ram_max=$grm, ram_max=$rm, pc_latency=$pcl WHERE id=$id
                    """,
                    ("$end", endMs), ("$f", _frames), ("$fps", Math.Round(1000 / (_ftSum / _frames), 1)),
                    ("$l1", Math.Round(Low(0.01), 1)), ("$l01", Math.Round(Low(0.001), 1)), ("$g", _gpuMax), ("$c", _cpuMax),
                    ("$p", _pingN > 0 ? Math.Round(_pingSum / _pingN, 1) : null), ("$s", _stutters), ("$srv", _server),
                    ("$grm", R(_gameRamMax)), ("$rm", R(_ramMax)), ("$pcl", _pclN >= 30 ? Math.Round(_pclSum / _pclN, 1) : null), ("$id", id));
                db.Exec("""
                    UPDATE sessions SET gpu_hot = COALESCE((SELECT AVG(sa.gpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.gpu_temp IS NOT NULL), -1),
                                        cpu_hot = COALESCE((SELECT AVG(sa.cpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.cpu_temp IS NOT NULL), -1)
                    WHERE id = $id
                    """, ("$id", id));
                log.LogInformation("Session {Id} saved: {Minutes:0.0} min", id, minutes);
            }
            _id = 0;
        }
    }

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
