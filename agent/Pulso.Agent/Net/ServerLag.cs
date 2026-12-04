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

    /// <summary>The server's lags in a session, from its readings once a second (time in s, oldest first).</summary>
    public static List<Episode> Find(IReadOnlyList<(long T, double? Server, double? Internet)> rows)
    {
        var list = new List<Episode>();
        if (Usual(rows.Select(r => r.Server)) is not { } su || Usual(rows.Select(r => r.Internet)) is not { } iu) return list;
        int from = -1;
        for (var i = 0; i <= rows.Count; i++)
        {
            var on = i < rows.Count && Lagging(rows[i].Server, su, rows[i].Internet, iu) && (from < 0 || rows[i].T - rows[i - 1].T <= 2);
            if (on) { if (from < 0) from = i; continue; }
            if (from >= 0 && i - from >= MinSeconds)
            {
                var worst = Enumerable.Range(from, i - from).MaxBy(k => rows[k].Server!.Value);
                list.Add(new Episode(rows[from].T, rows[i - 1].T, rows[worst].Server!.Value, su, rows[worst].Internet));
            }
            from = -1;
            // this reading may start the next stretch (it broke the last one only by a gap in time)
            if (i < rows.Count && Lagging(rows[i].Server, su, rows[i].Internet, iu)) from = i;
        }
        return list;
    }
}
