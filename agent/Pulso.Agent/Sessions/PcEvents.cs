using System.Diagnostics.Eventing.Reader;
using Pulso.Agent.Storage;

namespace Pulso.Agent.Sessions;

/// <summary>
/// What went wrong on the PC, from Windows' own event logs (read-only): the graphics driver reset (TDR, the screen
/// going black for a second), the NVIDIA driver's errors (Xid), hardware errors (WHEA: an unstable EXPO, undervolt or
/// overclock usually shows up here first, as corrected errors), the PC switching off without shutting down, and a
/// game seen by Pulso closing with an error or hanging. Kept in pc_events (once each, by log and record id) and tied to
/// the session it happened in. The last 90 days at start, then every two minutes.
/// </summary>
public sealed class PcEvents
{
    public sealed record Item(long T, string Kind, string? Detail, string? Exe, long? Session, string? Driver);

    private readonly Db _db;
    private readonly ILogger<PcEvents> _log;
    private DateTime _since = DateTime.UtcNow.AddDays(-90);

    public PcEvents(Db db, ILogger<PcEvents> log)
    {
        _db = db; _log = log;
        _db.Exec("""
            CREATE TABLE IF NOT EXISTS pc_events(t INTEGER NOT NULL, kind TEXT NOT NULL, detail TEXT, exe TEXT, log TEXT NOT NULL, record INTEGER NOT NULL,
              UNIQUE(log, record))
            """);
        _db.Exec("CREATE INDEX IF NOT EXISTS pc_events_t ON pc_events(t)");
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20)); // after the agent has settled
            while (true)
            {
                try { Read(); } catch (Exception e) { _log.LogDebug(e, "event log"); }
                await Task.Delay(TimeSpan.FromMinutes(2));
            }
        });
    }

    /// <summary>The kinds, in the order they are shown.</summary>
    public static readonly string[] Kinds = ["gpu_reset", "gpu_error", "whea", "power_loss", "game_crash", "game_hang"];

    private const string SystemQuery = """
        (Provider[@Name='Display'] and EventID=4101) or (Provider[@Name='nvlddmkm'] and (EventID=13 or EventID=14 or EventID=153))
        or Provider[@Name='Microsoft-Windows-WHEA-Logger'] or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)
        """;
    private const string AppQuery = "(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)";

    private void Read()
    {
        var from = _since.AddMinutes(-5); // a little overlap: the same records are skipped by (log, record)
        var now = DateTime.UtcNow;
        var games = _db.Query("SELECT DISTINCT lower(exe) FROM sessions", r => r.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var (log, filter) in new[] { ("System", SystemQuery), ("Application", AppQuery) })
        {
            var xpath = $"*[System[({filter.ReplaceLineEndings(" ")}) and TimeCreated[@SystemTime>='{from:yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath));
            for (var n = 0; n < 5000 && reader.ReadEvent() is { } e; n++)
                using (e)
                {
                    if (e.RecordId is not { } record || e.TimeCreated is not { } when) continue;
                    if (Classify(e.ProviderName ?? "", e.Id, Props(e)) is not { } c) continue;
                    if (c.Exe is { } exe && !games.Contains(exe)) continue; // a crash of a program that is not one of your games
                    _db.Exec("INSERT OR IGNORE INTO pc_events(t, kind, detail, exe, log, record) VALUES ($t, $k, $d, $x, $l, $r)",
                        ("$t", new DateTimeOffset(when.ToUniversalTime()).ToUnixTimeSeconds()), ("$k", c.Kind), ("$d", c.Detail), ("$x", c.Exe), ("$l", log), ("$r", record));
                    added++;
                }
        }
        _since = now;
        if (added > 0) _log.LogDebug("{N} PC events read", added);
    }

    private static List<string> Props(EventRecord e)
    {
        try { return e.Properties.Take(4).Select(p => p.Value?.ToString() ?? "").ToList(); }
        catch { return []; }
    }

    /// <summary>What an event means, or null to leave it out: the kind, a few words on it, and the program for a crash.</summary>
    public static (string Kind, string? Detail, string? Exe)? Classify(string provider, int id, IReadOnlyList<string> props)
    {
        switch (provider)
        {
            case "Display" when id == 4101:
                return ("gpu_reset", props.Count > 0 && props[0].Length is > 0 and <= 40 ? props[0] : null, null);
            case "nvlddmkm":
                return ("gpu_error", $"error {id} del driver de NVIDIA", null);
            case "Microsoft-Windows-WHEA-Logger":
                return id switch
                {
                    1 or 18 => ("whea", "error de hardware grave (el PC se reinició)", null),
                    17 => ("whea", "error corregido en PCIe", null),
                    19 => ("whea", "error corregido en la CPU", null),
                    47 => ("whea", "error corregido en la memoria", null),
                    _ => ("whea", $"error de hardware ({id})", null),
                };
            case "Microsoft-Windows-Kernel-Power" when id == 41:
                return ("power_loss", null, null);
            case "Application Error" when id == 1000:
            case "Application Hang" when id == 1002:
                if (props.Count == 0 || props[0] is not { Length: > 4 and <= 128 } exe || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
                return (id == 1000 ? "game_crash" : "game_hang", null, exe.ToLowerInvariant());
        }
        return null;
    }

    /// <summary>The events from <paramref name="from"/> (unix s), newest first, each with the session it happened in
    /// (or the two minutes after it ended) and the graphics driver of the last session before it.</summary>
    public List<Item> Since(long from, long? session = null) => _db.Query("""
        SELECT e.t, e.kind, e.detail, e.exe,
               (SELECT s.id FROM sessions s WHERE e.t * 1000 >= s.start_ms - 60000 AND e.t * 1000 <= COALESCE(s.end_ms, s.start_ms) + 120000 ORDER BY s.start_ms DESC LIMIT 1),
               (SELECT s.driver FROM sessions s WHERE s.start_ms <= e.t * 1000 AND s.driver IS NOT NULL ORDER BY s.start_ms DESC LIMIT 1)
        FROM pc_events e WHERE e.t >= $f ORDER BY e.t DESC LIMIT 500
        """, r => new Item(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetString(5)), ("$f", from))
        .Where(i => session is null || i.Session == session).ToList();
}
