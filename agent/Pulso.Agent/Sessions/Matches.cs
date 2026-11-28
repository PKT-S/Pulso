using System.IO.Compression;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Sessions;

/// <summary>
/// A session cut into matches: at every loading screen (a frame of half a second or more) and wherever the game was
/// out of focus for two minutes or more. Pieces under three minutes (menus, a lobby, a quick reload) join the one before them.
/// Each match gets its exact FPS and 1% low from the saved frametimes, and its stutters. Computed on request and kept
/// in memory (a finished session never changes).
/// </summary>
public static class Matches
{
    public sealed record Match(int N, double From, double To, double Minutes, double? Fps, double? Low1, int Stutters, double PerMinute);

    private const double LoadMs = 500, GapS = 120, MinS = 180;
    private static readonly Dictionary<long, List<Match>> Cache = [];

    public static List<Match> Of(Db db, long session)
    {
        lock (Cache) if (Cache.TryGetValue(session, out var hit)) return hit;
        var end = db.Query("SELECT (end_ms - start_ms) / 1000.0 FROM sessions WHERE id=$id AND end_ms IS NOT NULL", r => r.GetDouble(0), ("$id", session));
        if (end.Count == 0) return [];
        var length = end[0];
        var events = db.Query("SELECT t, ms FROM events WHERE session_id=$id ORDER BY t", r => (T: r.GetDouble(0), Ms: r.GetDouble(1)), ("$id", session));

        // pass 1: where each chunk's frames end (they follow one another from its start); a long hole is time out of focus
        var chunks = db.Query("SELECT t0, data FROM frame_chunks WHERE session_id=$id ORDER BY t0", r => (T0: r.GetDouble(0), Data: (byte[])r.GetValue(1)), ("$id", session));
        var cuts = new List<double>();
        double lastEnd = 0;
        var first = true;
        foreach (var (t0, data) in chunks)
        {
            if (!first && t0 - lastEnd >= GapS) cuts.Add((lastEnd + t0) / 2);
            first = false;
            double sum = 0;
            foreach (var ms in Decode(data)) sum += ms;
            lastEnd = t0 + sum / 1000;
        }
        foreach (var e in events) if (e.Ms >= LoadMs) cuts.Add(e.T + e.Ms / 2000);
        cuts.Sort();

        // pieces between the cuts, the short ones joined to the one before
        var bounds = new List<(double From, double To)>();
        var from = 0.0;
        foreach (var c in cuts.Append(length))
        {
            if (c <= from) continue;
            if (bounds.Count > 0 && c - from < MinS) bounds[^1] = (bounds[^1].From, c);
            else bounds.Add((from, c));
            from = c;
        }
        if (bounds.Count >= 2 && bounds[0].To - bounds[0].From < MinS) { bounds[1] = (bounds[0].From, bounds[1].To); bounds.RemoveAt(0); }

        // pass 2: each match's frames into its own histogram (constant memory however long the session)
        var list = new List<Match>();
        if (bounds.Count >= 2)
        {
            var hists = bounds.Select(_ => new Hist()).ToArray();
            foreach (var (t0, data) in chunks)
            {
                var t = t0;
                var k = 0;
                foreach (var ms in Decode(data))
                {
                    while (k < bounds.Count - 1 && t >= bounds[k].To) k++;
                    if (ms < LoadMs && t >= bounds[k].From) hists[k].Add(ms); // the loading screen itself belongs to neither match
                    t += ms / 1000.0;
                }
            }
            for (var i = 0; i < bounds.Count; i++)
            {
                var (a, b) = bounds[i];
                var stutters = events.Count(e => e.T >= a && e.T < b && e.Ms < LoadMs);
                var minutes = (b - a) / 60;
                list.Add(new Match(i + 1, Math.Round(a, 1), Math.Round(b, 1), Math.Round(minutes, 1), hists[i].Fps, hists[i].Low1, stutters,
                    minutes > 0 ? Math.Round(stutters / minutes, 2) : 0));
            }
        }
        lock (Cache)
        {
            if (Cache.Count > 64) Cache.Clear();
            Cache[session] = list;
        }
        return list;
    }

    /// <summary>Frametimes in 0.05 ms bins up to 500 ms (like the recorder's): FPS, and the same 1% low as the session's.</summary>
    private sealed class Hist
    {
        private const double Bin = 0.05;
        private readonly int[] _n = new int[(int)(LoadMs / Bin) + 1];
        private long _count;
        private double _sum;

        public void Add(float ms) { _n[Math.Min(_n.Length - 1, (int)(ms / Bin))]++; _count++; _sum += ms; }

        public double? Fps => _count > 0 && _sum > 0 ? Math.Round(_count / (_sum / 1000), 1) : null;

        /// <summary>1000 over the average of the slowest 1% of frames.</summary>
        public double? Low1
        {
            get
            {
                if (_count < 100) return null;
                long need = Math.Max(1, _count / 100), taken = 0;
                double t = 0;
                for (var b = _n.Length - 1; b >= 0 && taken < need; b--)
                {
                    var k = Math.Min(_n[b], need - taken);
                    t += k * (b + 0.5) * Bin;
                    taken += k;
                }
                return Math.Round(1000 / (t / taken), 1);
            }
        }
    }

    private static IEnumerable<float> Decode(byte[] data)
    {
        using var input = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
        using var buf = new MemoryStream();
        input.CopyTo(buf);
        var raw = buf.GetBuffer();
        var len = (int)buf.Length / 2;
        var result = new float[len];
        for (var i = 0; i < len; i++) result[i] = BitConverter.ToUInt16(raw, i * 2) / 100f;
        return result;
    }
}
