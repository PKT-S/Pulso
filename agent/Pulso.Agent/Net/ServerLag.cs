namespace Pulso.Agent.Net;

/// <summary>
/// Telling the game server's lag apart from your own connection's: the server's ping shoots up while the internet's
/// (1.1.1.1, same moment, same line) stays as usual. One rule, used live (the in-game alert) and on a recorded session
/// (its marks), so both say the same thing.
/// </summary>
public static class ServerLag
{
    /// <summary>A ping well above its usual: 30 ms over it, or half as much again over a high one. A lost ping is not
    /// counted (many servers drop pings on purpose; lost packets have their own alert).</summary>
    public static bool High(double? ping, double usual) => ping is { } p && p >= usual + Math.Max(30, usual * 0.5);

    /// <summary>The server lags and the internet does not (it answered, as usual).</summary>
    public static bool Lagging(double? server, double serverUsual, double? internet, double internetUsual) =>
        High(server, serverUsual) && internet is { } i && !High(i, internetUsual);

    /// <summary>The usual value: the median, once there are at least 10 readings.</summary>
    public static double? Usual(IEnumerable<double?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x!.Value).Order().ToArray();
        return v.Length < 10 ? null : v[v.Length / 2];
    }

    /// <summary>A stretch of server lag: from <see cref="Start"/> to <see cref="End"/> (s), its worst ping, the server's
    /// usual one and the internet's at that worst moment.</summary>
    public sealed record Episode(long Start, long End, double Peak, double Usual, double? Internet);

    /// <summary>Seconds lagging in a row before it counts: one late ping is not a lag.</summary>
    public const int MinSeconds = 2;

    /// <summary>How many readings the usual is taken from: the last minute, as live (NetworkMonitor).</summary>
    public const int Window = 60;

    /// <summary>
    /// The server's lags in a session, from its readings once a second (time in s, oldest first). Each reading is
    /// compared with the usual of the minute before it, as the live alert does, and the server's usual starts again at
    /// every <paramref name="cuts"/> (the start of each match, in s): a new match may be on a farther server, and its
    /// higher ping is not a lag (2026-12-16: one went from 17 to 52 ms and counted as a 34-minute lag).
    /// </summary>
    public static List<Episode> Find(IReadOnlyList<(long T, double? Server, double? Internet)> rows, IReadOnlyList<double>? cuts = null)
    {
        var list = new List<Episode>();
        var srv = new Queue<double?>();
        var inet = new Queue<double?>();
        int k = 0, from = -1, worst = -1;
        double usual = 0;
        void Close(int end)
        {
            if (from >= 0 && end - from >= MinSeconds) list.Add(new Episode(rows[from].T, rows[end - 1].T, rows[worst].Server!.Value, usual, rows[worst].Internet));
            from = -1;
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var fresh = false;
            while (cuts is not null && k < cuts.Count && r.T >= cuts[k]) { k++; fresh = true; }
            if (fresh) srv.Clear();
            Push(srv, r.Server);
            Push(inet, r.Internet);
            double? su = Usual(srv), iu = Usual(inet);
            var lag = su is not null && iu is not null && Lagging(r.Server, su.Value, r.Internet, iu.Value);
            // a stretch ends where the lag does, at a new match, or at a gap in the readings
            if (from >= 0 && (!lag || fresh || r.T - rows[i - 1].T > 2)) Close(i);
            if (!lag) continue;
            if (from < 0) { from = i; worst = i; usual = su!.Value; }
            else if (r.Server > rows[worst].Server) worst = i;
        }
        Close(rows.Count);
        return list;
    }

    private static void Push(Queue<double?> q, double? v)
    {
        q.Enqueue(v);
        while (q.Count > Window) q.Dequeue();
    }
}
