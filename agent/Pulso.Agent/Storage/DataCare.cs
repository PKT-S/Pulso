namespace Pulso.Agent.Storage;

/// <summary>
/// «Tus datos» in the widget's settings: how big the database is, a copy of it, and slimming old sessions. Slimming
/// keeps each session's figures, stutters and causes (everything «Análisis» uses) and removes its second-by-second
/// samples and frame times, which are most of the size: those sessions can no longer be replayed.
/// </summary>
public sealed class DataCare(Db db)
{
    public sealed record Info(long Bytes, int Sessions, long? OldestMs, int Old, long OldBytes);

    private static long Size(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

    /// <summary>The database's size (with its journal), its sessions, and those older than <paramref name="months"/>
    /// still with their detail: how many and about how much they hold.</summary>
    public Info Read(int months)
    {
        var cut = Cutoff(months);
        var bytes = Size(Db.File) + Size(Db.File + "-wal");
        var (n, oldest) = db.Query("SELECT COUNT(*), MIN(start_ms) FROM sessions WHERE end_ms IS NOT NULL",
            r => (r.GetInt32(0), r.IsDBNull(1) ? (long?)null : r.GetInt64(1)))[0];
        var old = db.Query("SELECT COUNT(*) FROM sessions WHERE end_ms IS NOT NULL AND start_ms < $c AND trimmed IS NULL", r => r.GetInt32(0), ("$c", cut))[0];
        // frame times are stored compressed (their real size); a sample row is some 150 bytes with its index
        var chunks = db.Query("SELECT COALESCE(SUM(length(data)), 0) FROM frame_chunks WHERE session_id IN (SELECT id FROM sessions WHERE start_ms < $c)", r => r.GetInt64(0), ("$c", cut))[0];
        var samples = db.Query("SELECT COUNT(*) FROM samples WHERE session_id IN (SELECT id FROM sessions WHERE start_ms < $c)", r => r.GetInt64(0), ("$c", cut))[0];
        var boxes = db.Query("SELECT COALESCE(SUM(length(box)), 0) FROM events WHERE session_id IN (SELECT id FROM sessions WHERE start_ms < $c)", r => r.GetInt64(0), ("$c", cut))[0];
        return new Info(bytes, n, oldest, old, chunks + boxes + samples * 150);
    }

    internal static long Cutoff(int months) => DateTimeOffset.UtcNow.AddMonths(-Math.Clamp(months, 1, 120)).ToUnixTimeMilliseconds();

    /// <summary>Removes the detail of the sessions older than <paramref name="months"/> and compacts the file. Returns the
    /// sessions slimmed and the bytes freed.</summary>
    public (int Sessions, long Freed) Trim(int months)
    {
        var cut = Cutoff(months);
        var before = Size(Db.File) + Size(Db.File + "-wal");
        var ids = db.Query("SELECT id FROM sessions WHERE end_ms IS NOT NULL AND start_ms < $c AND trimmed IS NULL", r => r.GetInt64(0), ("$c", cut));
        if (ids.Count == 0) return (0, 0);
        db.Batch(exec =>
        {
            foreach (var id in ids)
            {
                exec("DELETE FROM samples WHERE session_id=$id", [("$id", id)]);
                exec("DELETE FROM frame_chunks WHERE session_id=$id", [("$id", id)]);
                exec("UPDATE events SET box = NULL WHERE session_id=$id", [("$id", id)]);
                exec("UPDATE sessions SET trimmed = 1 WHERE id=$id", [("$id", id)]);
            }
        });
        db.Exec("PRAGMA wal_checkpoint(TRUNCATE)");
        db.Exec("VACUUM");
        var after = Size(Db.File) + Size(Db.File + "-wal");
        return (ids.Count, Math.Max(0, before - after));
    }

    /// <summary>A consistent copy of the database in the data folder (only administrators can read it there), to be
    /// sent to the widget and deleted as it is read.</summary>
    public string Copy()
    {
        var file = Path.Combine(Db.Folder, $"copia-{Guid.NewGuid():N}.db");
        db.Exec("VACUUM INTO $f", ("$f", file));
        return file;
    }
}
