namespace Pulso.Agent.Storage;

/// <summary>
/// «Tus datos» in the widget's settings: how big the database is, a copy of it, and slimming old sessions. Slimming
/// keeps each session's figures, stutters and causes (everything «Análisis» uses) and removes its second-by-second
/// samples and frame times, which are most of the size: those sessions can no longer be replayed.
/// </summary>
public sealed class DataCare(Db db, ILogger<DataCare>? log = null)
{
    public sealed record Info(long Bytes, int Sessions, long? OldestMs, int Old, long OldBytes);

    private static readonly TimeSpan CompactRetry = TimeSpan.FromMinutes(5);
    private readonly object _trim = new(), _copy = new(); // one of each at a time
    private int _compacting;

    private static long Size(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

    /// <summary>The database's size (with its journal), its sessions, and those older than <paramref name="months"/>
    /// still with their detail: how many and about how much they hold.</summary>
    public Info Read(int months)
    {
        var cut = Cutoff(months);
        var bytes = Size(db.FilePath) + Size(db.FilePath + "-wal");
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
    /// sessions slimmed and the bytes freed. A game that starts meanwhile waits at most for the step under way (one
    /// session): those left are slimmed the next time, and the compaction is tried again once nobody plays.</summary>
    public (int Sessions, long Freed) Trim(int months)
    {
        lock (_trim)
        {
            var before = db.Pages().Used;
            var ids = db.Query("SELECT id FROM sessions WHERE end_ms IS NOT NULL AND start_ms < $c AND trimmed IS NULL", r => r.GetInt64(0), ("$c", Cutoff(months)));
            var done = 0;
            foreach (var id in ids)
            {
                if (db.MaintenancePaused) break;
                // each on its own, so that no other write waits for all of them
                db.Batch(exec =>
                {
                    exec("DELETE FROM samples WHERE session_id=$id", [("$id", id)]);
                    exec("DELETE FROM frame_chunks WHERE session_id=$id", [("$id", id)]);
                    exec("UPDATE events SET box = NULL WHERE session_id=$id", [("$id", id)]);
                    exec("UPDATE sessions SET trimmed = 1 WHERE id=$id", [("$id", id)]);
                });
                done++;
            }
            if (done == 0) return (0, 0);
            var freed = Math.Max(0, before - db.Pages().Used);
            // the sessions are slimmed already, whatever becomes of the compaction
            try { if (!db.Compact()) CompactLater(); }
            catch (Exception e) { log?.LogWarning(e, "compaction failed"); }
            return (done, freed);
        }
    }

    /// <summary>Compacts when nothing is being recorded. If the agent closes before, the free space stays in the file,
    /// which uses it for the next sessions.</summary>
    private void CompactLater()
    {
        if (Interlocked.Exchange(ref _compacting, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                do await Task.Delay(CompactRetry); while (!db.Compact());
            }
            catch (Exception e) { log?.LogWarning(e, "compaction failed"); }
            finally { Volatile.Write(ref _compacting, 0); }
        });
    }

    /// <summary>A consistent copy of the database in the data folder (only administrators can read it there), to be
    /// sent to the widget and deleted as it is read.</summary>
    public string Copy()
    {
        var file = Path.Combine(Path.GetDirectoryName(db.FilePath)!, $"copia-{Guid.NewGuid():N}.db");
        try { lock (_copy) db.CopyTo(file); }
        catch
        {
            // half a copy (a full disk) is of no use to anyone
            try { File.Delete(file); } catch (Exception e) { log?.LogWarning(e, "half a copy not deleted"); }
            throw;
        }
        return file;
    }
}
