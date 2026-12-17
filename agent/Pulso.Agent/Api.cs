using System.IO.Compression;
using System.Text.Json;
using Pulso.Agent.Live;
using Pulso.Agent.Storage;

namespace Pulso.Agent;

/// <summary>Stutter analysis endpoints: a stutter's black box, a session's drivers and programs, the experiment.</summary>
public static class Api
{
    public static void MapStutters(WebApplication app)
    {
        // The 2 s before and after one stutter, frame by frame, with the drivers' lane.
        app.MapGet("/api/sessions/{id:long}/events/{ev:long}/box", (long id, long ev, Db db) =>
        {
            var blob = db.Query("SELECT box FROM events WHERE rowid=$ev AND session_id=$id AND box IS NOT NULL",
                r => (byte[])r.GetValue(0), ("$ev", ev), ("$id", id));
            if (blob.Count == 0) return Results.NotFound();
            try { return Results.Ok(DecodeBox(blob[0])); }
            catch (Exception) { return Results.NotFound(); }
        });

        // Where a game's graphics settings changed from one session to the next, and what changed (at most 12 keys each).
        app.MapGet("/api/settings-changes", (Db db) =>
        {
            var rows = db.Query("SELECT id, lower(exe), start_ms, game_settings FROM sessions WHERE end_ms IS NOT NULL AND game_settings IS NOT NULL ORDER BY start_ms",
                r => (Id: r.GetInt64(0), Exe: r.GetString(1), Start: r.GetInt64(2), Settings: r.GetString(3)));
            var list = new List<object>();
            foreach (var g in rows.GroupBy(r => r.Exe))
            {
                Dictionary<string, string>? prev = null;
                foreach (var s in g)
                {
                    var cur = s.Settings.Split('\n').Select(l => l.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(x => x.Key, x => x.Last()[1]);
                    if (prev is not null)
                    {
                        var diff = cur.Keys.Union(prev.Keys).Where(k => cur.GetValueOrDefault(k) != prev.GetValueOrDefault(k)).OrderBy(k => k).Take(12)
                            .Select(k => new { key = k, from = prev.GetValueOrDefault(k), to = cur.GetValueOrDefault(k) }).ToList();
                        if (diff.Count > 0) list.Add(new { exe = g.Key, sessionId = s.Id, start = s.Start, changes = diff });
                    }
                    prev = cur;
                }
            }
            return Results.Ok(list);
        });

        // The clips saved during a session (from the Videos folder): when they end, how long they are, where they are.
        app.MapGet("/api/sessions/{id:long}/clips", (long id, Db db) =>
        {
            var s = db.Query("SELECT start_ms, end_ms FROM sessions WHERE id=$id AND end_ms IS NOT NULL", r => (r.GetInt64(0), r.GetInt64(1)), ("$id", id));
            if (s.Count == 0) return Results.NotFound();
            return Results.Ok(Sessions.Clips.During(DateTimeOffset.FromUnixTimeMilliseconds(s[0].Item1), DateTimeOffset.FromUnixTimeMilliseconds(s[0].Item2)));
        });

        // Every stutter of every session, for the widget's CSV export (at most 200 000).
        app.MapGet("/api/export/events", (Db db) => Results.Ok(db.Query("""
            SELECT session_id, t, ms, cause, COALESCE(detail, '') FROM events ORDER BY session_id, t LIMIT 200000
            """, r => new { s = r.GetInt64(0), t = r.GetDouble(1), ms = r.GetDouble(2), cause = r.GetString(3), detail = r.GetString(4) })));

        // The session cut into matches (loading screens and time out of the game), each with its exact FPS and 1% low.
        app.MapGet("/api/sessions/{id:long}/matches", (long id, Db db) => Results.Ok(Sessions.Matches.Of(db, id)));

        // Drivers (DPC/ISR) and other programs over a session, and how often Pulso's own reads coincided with stutters.
        app.MapGet("/api/sessions/{id:long}/causes", (long id, Db db) =>
        {
            var drivers = db.Query("SELECT name, count, total_ms, max_ms, over1, over4 FROM drivers WHERE session_id=$id ORDER BY total_ms DESC",
                r => new { name = r.GetString(0), count = r.GetInt64(1), totalMs = r.GetDouble(2), maxMs = r.GetDouble(3), over1 = r.GetInt64(4), over4 = r.GetInt64(5) },
                ("$id", id));
            var procs = db.Query("SELECT name, normal, at_stutters, flagged, stutters, gpu_normal, gpu_at FROM procs WHERE session_id=$id ORDER BY at_stutters - normal DESC",
                r => new { name = r.GetString(0), normal = r.GetDouble(1), atStutters = r.GetDouble(2), flagged = r.GetInt32(3), stutters = r.GetInt32(4), gpuNormal = Db.D(r, 5), gpuAt = Db.D(r, 6) },
                ("$id", id));
            var s = db.Query("SELECT composed, sensor_duty, (end_ms - start_ms) / 1000.0 FROM sessions WHERE id=$id",
                r => new { composed = Db.D(r, 0), sensorDuty = Db.D(r, 1), seconds = Db.D(r, 2) }, ("$id", id));
            if (s.Count == 0) return Results.NotFound();
            var ov = db.Query("""
                SELECT COUNT(*), SUM(CASE WHEN overlap & 1 THEN 1 ELSE 0 END), SUM(CASE WHEN dpc_ms IS NOT NULL THEN 1 ELSE 0 END)
                FROM events WHERE session_id=$id AND precise = 1 AND ms < 500
                """, r => new { stutters = r.GetInt32(0), duringSensors = r.IsDBNull(1) ? 0 : r.GetInt32(1), withDrivers = r.IsDBNull(2) ? 0 : r.GetInt32(2) }, ("$id", id))[0];
            var covers = db.Query("SELECT t, mode, fills, windows FROM covers WHERE session_id=$id ORDER BY t",
                r => new { t = r.GetDouble(0), mode = r.GetInt32(1), fills = r.GetInt32(2) == 1, above = JsonDocument.Parse(r.GetString(3)).RootElement.Clone() },
                ("$id", id));
            return Results.Ok(new { drivers, procs, s[0].composed, s[0].sensorDuty, s[0].seconds, precise = ov, covers });
        });

        // What caused the stutters over a period (only those analysed with exact times), and the drivers' totals.
        app.MapGet("/api/causes", (int? days, string? exe, Db db) =>
        {
            var from = DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days ?? 30, 1, 3660)).ToUnixTimeMilliseconds();
            var x = string.IsNullOrEmpty(exe) ? null : exe.ToLowerInvariant();
            (string, object?)[] P() => [("$f", from), ("$x", x)];
            const string Where = "s.start_ms >= $f AND ($x IS NULL OR lower(s.exe) = $x)";
            var causes = db.Query($"""
                SELECT e.cause, COUNT(*) FROM events e JOIN sessions s ON s.id = e.session_id
                WHERE {Where} AND e.ms < 500 AND e.precise = 1 GROUP BY e.cause ORDER BY COUNT(*) DESC
                """, r => new { cause = r.GetString(0), n = r.GetInt32(1) }, P());
            var older = db.Query($"""
                SELECT COUNT(*) FROM events e JOIN sessions s ON s.id = e.session_id WHERE {Where} AND e.ms < 500 AND e.precise IS NULL
                """, r => r.GetInt32(0), P())[0];
            var minutes = db.Query($"""
                SELECT SUM((s.end_ms - s.start_ms) / 60000.0) FROM sessions s WHERE {Where} AND s.end_ms IS NOT NULL
                  AND EXISTS (SELECT 1 FROM drivers d WHERE d.session_id = s.id)
                """, r => Db.D(r, 0), P())[0] ?? 0;
            var drivers = db.Query($"""
                SELECT d.name, SUM(d.total_ms), MAX(d.max_ms), SUM(d.over1) FROM drivers d JOIN sessions s ON s.id = d.session_id
                WHERE {Where} GROUP BY d.name ORDER BY SUM(d.total_ms) DESC LIMIT 8
                """, r => new { name = r.GetString(0), msPerMin = minutes > 0 ? Math.Round(r.GetDouble(1) / minutes, 2) : 0, maxMs = r.GetDouble(2), over1 = r.GetInt64(3) }, P());
            return Results.Ok(new { causes, older, drivers, minutes = Math.Round(minutes, 1) });
        });

        app.MapGet("/api/experiment", (Experiment exp, Db db) => Results.Ok(new
        {
            on = exp.On, condition = exp.Condition, secondsLeft = exp.SecondsLeft,
            games = ExperimentResults(db),
        }));

        // Switching it on or off; the custom header cannot be sent by other websites without a CORS preflight, which
        // this agent never answers. Nothing else can be changed through it.
        app.MapPost("/api/experiment", async (HttpContext ctx, Experiment exp) =>
        {
            if (ctx.Request.Headers["X-Pulso"] != "1") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (ctx.Request.ContentLength is null or > 256) return Results.BadRequest();
            try
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                if (!doc.RootElement.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Results.BadRequest();
                exp.Set(on.GetBoolean());
                return Results.Ok(new { on = exp.On });
            }
            catch (JsonException) { return Results.BadRequest(); }
        });
    }

    /// <summary>Minutes of play and stutters per game and condition (only time with the game running above 30 FPS).</summary>
    private static List<object> ExperimentResults(Db db)
    {
        var mins = db.Query("""
            SELECT lower(s.exe), COALESCE(g.name, s.game), sa.cond, COUNT(*) / 60.0
            FROM samples sa JOIN sessions s ON s.id = sa.session_id LEFT JOIN games g ON g.exe = lower(s.exe)
            WHERE sa.cond IS NOT NULL AND sa.fps > 30 GROUP BY lower(s.exe), sa.cond
            """, r => (Exe: r.GetString(0), Name: r.GetString(1), Cond: r.GetInt32(2), Minutes: r.GetDouble(3)));
        var evs = db.Query("""
            SELECT lower(s.exe), e.cond, COUNT(*) FROM events e JOIN sessions s ON s.id = e.session_id
            WHERE e.cond IS NOT NULL AND e.ms < 500 GROUP BY lower(s.exe), e.cond
            """, r => (Exe: r.GetString(0), Cond: r.GetInt32(1), N: r.GetInt32(2)));
        return mins.GroupBy(m => m.Exe).Select(g => (object)new
        {
            exe = g.Key, name = g.First().Name,
            conditions = g.OrderBy(m => m.Cond).Select(m =>
            {
                var n = evs.FirstOrDefault(e => e.Exe == g.Key && e.Cond == m.Cond).N;
                return new { cond = m.Cond, minutes = Math.Round(m.Minutes, 1), stutters = n, perMinute = m.Minutes > 0 ? Math.Round(n / m.Minutes, 3) : 0 };
            }).ToList(),
        }).ToList();
    }

    private static object DecodeBox(byte[] blob)
    {
        using var input = new BrotliStream(new MemoryStream(blob), CompressionMode.Decompress);
        using var r = new BinaryReader(input);
        if (r.ReadByte() != 1) throw new InvalidDataException();
        var n = r.ReadUInt16();
        var frames = new List<double?[]>(n);
        for (var i = 0; i < n; i++)
        {
            var t = r.ReadInt32() / 1000.0;
            double? V(ushort u) => u == ushort.MaxValue ? null : u / 100.0;
            var ms = V(r.ReadUInt16()); var cb = V(r.ReadUInt16()); var cw = V(r.ReadUInt16()); var gb = V(r.ReadUInt16()); var gw = V(r.ReadUInt16());
            frames.Add([Math.Round(t, 2), ms, cb, cw, gb, gw, r.ReadByte()]);
        }
        var laneFrom = r.ReadInt32() / 1000.0;
        var slots = r.ReadUInt16();
        var lane = new double[slots];
        for (var i = 0; i < slots; i++) lane[i] = r.ReadUInt16() / 100.0;
        return new { frames, lane = new { fromMs = laneFrom, slotMs = 10, v = lane } };
    }
}
