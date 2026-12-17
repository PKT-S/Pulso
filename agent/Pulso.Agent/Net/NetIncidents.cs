using System.Text.Json;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Net;

/// <summary>
/// Network lags, with or without a game: a second where the router's, the internet's or the game server's ping rises
/// well over its usual (the median of the last two minutes) or a ping is lost; two such seconds in a row start one, three
/// good ones end it. Each is saved with what was going on (every ping against its usual, packets lost, the traffic and
/// which programs made it, the CPU, the game) and where it came from:
/// <list type="bullet">
/// <item>busy: your own line was full (a download or an upload) and the ping rose with it;</item>
/// <item>local: your router's ping rose too: your Wi-Fi, cable or router;</item>
/// <item>isp: the router was fine and the internet's rose: your provider or the line;</item>
/// <item>server: router and internet fine, only the game server's rose: the server (or its route).</item>
/// </list>
/// </summary>
public sealed class NetIncidents
{
    public const int MinBad = 2, MinGood = 3, UsualWindow = 120;
    private readonly Db _db;
    private readonly ILogger<NetIncidents> _log;
    private readonly Queue<double> _gw = new(), _inet = new(), _srv = new(), _down = new(), _up = new(), _wifi = new();
    private Open? _open;
    private int _badRun, _goodRun;
    private long _badSince;

    private sealed class Open
    {
        public long Start, LastBad;
        public string? Exe, Server, Link;
        public long? Session;
        public double? GwUsual, InetUsual, SrvUsual, GwPeak, InetPeak, SrvPeak;
        public int LostInet, LostSrv, Seconds;
        public double DownUsual, UpUsual, DownMax, UpMax, CpuMax;
        public double? WifiUsual, WifiMin;
        public readonly Dictionary<string, (double Down, double Up)> Procs = new(StringComparer.OrdinalIgnoreCase);
    }

    public NetIncidents(Db db, ILogger<NetIncidents> log)
    {
        _db = db; _log = log;
        _db.Exec("""
            CREATE TABLE IF NOT EXISTS net_events(id INTEGER PRIMARY KEY, start INTEGER NOT NULL, end INTEGER NOT NULL, exe TEXT, session_id INTEGER,
              server TEXT, link TEXT, cause TEXT NOT NULL, gw_usual REAL, gw_peak REAL, inet_usual REAL, inet_peak REAL, srv_usual REAL, srv_peak REAL,
              lost_inet INTEGER, lost_srv INTEGER, down_usual REAL, up_usual REAL, down_max REAL, up_max REAL, cpu_max REAL, procs TEXT)
            """);
        _db.Exec("CREATE INDEX IF NOT EXISTS net_events_start ON net_events(start)");
        // 1 on lags saved since v1.2.0, whose traffic counts each network card once. Older ones (null) counted it once
        // per filter on the card too, 4 times or more: their Mb/s are wrong, only how many times over its usual holds.
        _db.AddColumn("net_events", "line", "INTEGER");
        // On Wi‑Fi (2026-12-17): the signal's usual (%) and its lowest during the lag.
        _db.AddColumn("net_events", "wifi_usual", "REAL");
        _db.AddColumn("net_events", "wifi_min", "REAL");
        try { _db.Exec("DELETE FROM net_events WHERE start < $f", ("$f", DateTimeOffset.UtcNow.AddDays(-365).ToUnixTimeSeconds())); } catch { /* next start */ }
    }

    private static double? Median(Queue<double> q)
    {
        if (q.Count < 10) return null;
        var a = q.Order().ToArray();
        return a[a.Length / 2];
    }

    private static void Keep(Queue<double> q, double? v) { if (v is { } x) { q.Enqueue(x); while (q.Count > UsualWindow) q.Dequeue(); } }

    /// <summary>How far over its usual a ping must be to count: a fixed floor, or half its usual on a high one.</summary>
    private static bool Over(double? v, double? usual, double floor) => v is { } x && usual is { } u && x - u >= Math.Max(floor, u * 0.5);

    /// <summary>This second's readings (from the live snapshot) and each program's traffic since the last one.</summary>
    public void Second(NetInfo n, double? cpu, LiveGame? game, List<(string Name, double Down, double Up)> traffic)
    {
        var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        double? gw = n.GatewayPing;
        double? inet = n.InternetHistory.Length > 0 ? n.InternetHistory[^1] : null;
        double? srv = n.ServerHistory.Length > 0 ? n.ServerHistory[^1] : null;
        var lostInet = n.InternetHistory.Length > 0 && inet is null;
        var lostSrv = n.ServerHistory.Length > 0 && srv is null && n.ServerAnswersPing;
        double gwU = Median(_gw) ?? double.NaN, inetU = Median(_inet) ?? double.NaN, srvU = Median(_srv) ?? double.NaN;
        double? Nz(double x) => double.IsNaN(x) ? null : x;
        var gwBad = Over(gw, Nz(gwU), 15);
        var inetBad = Over(inet, Nz(inetU), 30);
        var srvBad = Over(srv, Nz(srvU), 30);
        var bad = gwBad || inetBad || srvBad || lostInet || lostSrv;

        if (bad)
        {
            if (_badRun == 0) _badSince = t;
            _badRun++; _goodRun = 0;
            if (_open is null && _badRun >= MinBad)
                _open = new Open
                {
                    Start = _badSince, Exe = game?.Exe, Session = game is { SessionId: > 0 } ? game.SessionId : null, Server = n.Server, Link = n.Link,
                    GwUsual = Nz(gwU), InetUsual = Nz(inetU), SrvUsual = Nz(srvU),
                    DownUsual = Median(_down) ?? 0, UpUsual = Median(_up) ?? 0, WifiUsual = n.Link == "wifi" ? Median(_wifi) : null,
                };
        }
        else { _goodRun++; _badRun = 0; }

        if (_open is { } o)
        {
            o.Seconds++;
            if (bad) o.LastBad = t;
            static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
            o.GwPeak = Max(o.GwPeak, gw); o.InetPeak = Max(o.InetPeak, inet); o.SrvPeak = Max(o.SrvPeak, srv);
            if (lostInet) o.LostInet++;
            if (lostSrv) o.LostSrv++;
            o.DownMax = Math.Max(o.DownMax, n.Down ?? 0); o.UpMax = Math.Max(o.UpMax, n.Up ?? 0);
            o.CpuMax = Math.Max(o.CpuMax, cpu ?? 0);
            if (n.WifiSignal is { } ws) o.WifiMin = Math.Min(o.WifiMin ?? 100, ws);
            foreach (var (name, d, u) in traffic)
            {
                var (pd, pu) = o.Procs.GetValueOrDefault(name);
                o.Procs[name] = (pd + d, pu + u);
            }
            if (_goodRun >= MinGood) { Close(o); _open = null; }
        }
        else
        {
            // the usual values only from calm seconds, so a long lag does not become «usual»
            if (!bad) { Keep(_gw, gw); Keep(_inet, inet); Keep(_srv, srv); Keep(_down, n.Down); Keep(_up, n.Up); Keep(_wifi, n.WifiSignal); }
        }
    }

    private void Close(Open o)
    {
        var end = Math.Max(o.Start + 1, o.LastBad + 1);
        var cause = Cause(o);
        var secs = Math.Max(1, o.Seconds);
        var procs = o.Procs.Select(p => new { name = p.Key, down = Math.Round(p.Value.Down / secs, 2), up = Math.Round(p.Value.Up / secs, 2) })
            .Where(p => p.down + p.up >= 0.05).OrderByDescending(p => p.down + p.up).Take(5).ToList();
        try
        {
            _db.Exec("""
                INSERT INTO net_events(start, end, exe, session_id, server, link, cause, gw_usual, gw_peak, inet_usual, inet_peak, srv_usual, srv_peak,
                  lost_inet, lost_srv, down_usual, up_usual, down_max, up_max, cpu_max, procs, line, wifi_usual, wifi_min)
                VALUES ($s, $e, $x, $sid, $srv, $l, $c, $gu, $gp, $iu, $ip, $su, $sp, $li, $ls, $du, $uu, $dm, $um, $cpu, $pr, 1, $wu, $wm)
                """,
                ("$s", o.Start), ("$e", end), ("$x", o.Exe), ("$sid", o.Session), ("$srv", o.Server), ("$l", o.Link), ("$c", cause),
                ("$gu", R(o.GwUsual)), ("$gp", R(o.GwPeak)), ("$iu", R(o.InetUsual)), ("$ip", R(o.InetPeak)), ("$su", R(o.SrvUsual)), ("$sp", R(o.SrvPeak)),
                ("$li", o.LostInet), ("$ls", o.LostSrv), ("$du", R(o.DownUsual)), ("$uu", R(o.UpUsual)), ("$dm", R(o.DownMax)), ("$um", R(o.UpMax)),
                ("$cpu", R(o.CpuMax)), ("$pr", JsonSerializer.Serialize(procs)), ("$wu", R(o.WifiUsual)), ("$wm", R(o.WifiMin)));
            _log.LogInformation("Network lag {Cause}: {Secs} s", cause, end - o.Start);
        }
        catch (Exception e) { _log.LogDebug(e, "net event not saved"); }
    }

    private static double? R(double? v) => v is null ? null : Math.Round(v.Value, 1);

    /// <summary>Where the lag came from (see the class): your full line first, then the nearest hop that rose.</summary>
    public static string Cause(double? gwU, double? gwP, double? inetU, double? inetP, double? srvU, double? srvP, int lostInet, int lostSrv,
                               double downU, double downMax, double upU, double upMax)
    {
        bool Rose(double? u, double? p, double floor) => u is { } a && p is { } b && b - a >= Math.Max(floor, a * 0.5);
        var gw = Rose(gwU, gwP, 15);
        var inet = Rose(inetU, inetP, 30) || lostInet > 0;
        var srv = Rose(srvU, srvP, 30) || lostSrv > 0;
        var full = (downMax >= 20 && downMax >= 3 * Math.Max(1, downU)) || (upMax >= 5 && upMax >= 3 * Math.Max(0.3, upU));
        if (full && (gw || inet)) return "busy";
        if (gw) return "local";
        if (inet) return "isp";
        if (srv) return "server";
        return "unknown";
    }

    private static string Cause(Open o) => Cause(o.GwUsual, o.GwPeak, o.InetUsual, o.InetPeak, o.SrvUsual, o.SrvPeak, o.LostInet, o.LostSrv,
        o.DownUsual, o.DownMax, o.UpUsual, o.UpMax);

    /// <summary>The lags from <paramref name="from"/> (unix s), newest first, optionally of one game only.</summary>
    public List<NetEventDto> Since(long from, string? exe, int limit = 500) => _db.Query("""
        SELECT id, start, end, exe, session_id, server, link, cause, gw_usual, gw_peak, inet_usual, inet_peak, srv_usual, srv_peak,
               lost_inet, lost_srv, down_usual, up_usual, down_max, up_max, cpu_max, procs, line, wifi_usual, wifi_min
        FROM net_events WHERE start >= $f AND ($x IS NULL OR lower(exe) = $x) ORDER BY start DESC LIMIT $n
        """, r => new NetEventDto
    {
        Id = r.GetInt64(0), Start = r.GetInt64(1), End = r.GetInt64(2), Exe = r.IsDBNull(3) ? null : r.GetString(3), Session = r.IsDBNull(4) ? null : r.GetInt64(4),
        Server = r.IsDBNull(5) ? null : r.GetString(5), Link = r.IsDBNull(6) ? null : r.GetString(6), Cause = r.GetString(7),
        GwUsual = Db.D(r, 8), GwPeak = Db.D(r, 9), InetUsual = Db.D(r, 10), InetPeak = Db.D(r, 11), SrvUsual = Db.D(r, 12), SrvPeak = Db.D(r, 13),
        LostInet = r.IsDBNull(14) ? 0 : r.GetInt32(14), LostSrv = r.IsDBNull(15) ? 0 : r.GetInt32(15),
        DownUsual = Db.D(r, 16), UpUsual = Db.D(r, 17), DownMax = Db.D(r, 18), UpMax = Db.D(r, 19), CpuMax = Db.D(r, 20),
        Procs = r.IsDBNull(21) ? [] : JsonSerializer.Deserialize<List<NetProc>>(r.GetString(21), JsonOpts) ?? [],
        OldTraffic = r.IsDBNull(22), WifiUsual = Db.D(r, 23), WifiMin = Db.D(r, 24),
    }, ("$f", from), ("$x", exe?.ToLowerInvariant()), ("$n", limit));

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
}

public sealed record NetProc(string Name, double Down, double Up);

public sealed class NetEventDto
{
    public long Id { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public string? Exe { get; set; }
    public long? Session { get; set; }
    public string? Server { get; set; }
    public string? Link { get; set; }
    public string Cause { get; set; } = "";
    public double? GwUsual { get; set; }
    public double? GwPeak { get; set; }
    public double? InetUsual { get; set; }
    public double? InetPeak { get; set; }
    public double? SrvUsual { get; set; }
    public double? SrvPeak { get; set; }
    public int LostInet { get; set; }
    public int LostSrv { get; set; }
    public double? DownUsual { get; set; }
    public double? UpUsual { get; set; }
    public double? DownMax { get; set; }
    public double? UpMax { get; set; }
    public double? CpuMax { get; set; }
    public List<NetProc> Procs { get; set; } = [];
    /// <summary>Saved before v1.2.0: its Mb/s were counted several times over (see the «line» column).</summary>
    public bool OldTraffic { get; set; }
    /// <summary>On Wi‑Fi: the signal's usual and its lowest during the lag (%).</summary>
    public double? WifiUsual { get; set; }
    public double? WifiMin { get; set; }
}
