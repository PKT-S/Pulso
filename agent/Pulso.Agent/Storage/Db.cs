using Microsoft.Data.Sqlite;

namespace Pulso.Agent.Storage;

/// <summary>
/// SQLite store in Security.DataFolder (%ProgramData%\Pulso as administrator, %LOCALAPPDATA%\Pulso otherwise).
/// ~1 sample row per second of play (≈ 15 MB per 100 h) plus compressed frametimes.
/// <para>One connection writes, serialised by a lock (writes are tiny and ~1/s). <see cref="Query"/> never uses it nor its
/// lock: it reads on connections of its own, read-only, which in WAL mode neither wait for a write nor hold one up,
/// however long «Análisis» takes. Each read sees everything committed before it started.</para>
/// </summary>
public sealed class Db : IDisposable
{
    public static readonly string Folder = Security.DataFolder;
    public static readonly string File = Path.Combine(Folder, "pulso.db");

    /// <summary>Reads at once; one more waits its turn (each brings its rows into memory). A <see cref="Query"/> cannot be
    /// made from within another's map.</summary>
    internal const int MaxReaders = 4;
    /// <summary>SQLite's own, in pages.</summary>
    private const int AutoCheckpoint = 1000;

    private readonly SqliteConnection _c;
    private readonly object _lock = new();
    private readonly string _readers;
    private readonly SemaphoreSlim _slots = new(MaxReaders);
    private int _waiting; // writes waiting for _lock
    private volatile bool _paused, _disposed;

    /// <summary>This database's file.</summary>
    internal string FilePath { get; }

    public Db() : this(File, ensureFolder: true) { }

    /// <summary>A database at another path (the tests use a temporary one).</summary>
    internal Db(string file, bool ensureFolder = false)
    {
        if (ensureFolder) Security.EnsureDataFolder();
        FilePath = file;
        _readers = new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = true }.ToString();
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _c.Open();
        Exec("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA journal_size_limit = 16777216;
            CREATE TABLE IF NOT EXISTS sessions(
              id INTEGER PRIMARY KEY, exe TEXT NOT NULL, game TEXT NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER,
              frames INTEGER, fps REAL, low1 REAL, low01 REAL, gpu_max REAL, cpu_max REAL, ping_avg REAL,
              stutters INTEGER NOT NULL DEFAULT 0, server TEXT, driver TEXT);
            CREATE TABLE IF NOT EXISTS samples(
              session_id INTEGER NOT NULL, t INTEGER NOT NULL, fps REAL, ft REAL, low1 REAL, gpu_temp REAL, cpu_temp REAL,
              gpu_load REAL, gpu_power REAL, ping REAL, PRIMARY KEY(session_id, t)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS events(session_id INTEGER NOT NULL, t REAL NOT NULL, ms REAL NOT NULL, cause TEXT NOT NULL, detail TEXT);
            CREATE INDEX IF NOT EXISTS events_session ON events(session_id);
            CREATE TABLE IF NOT EXISTS frame_chunks(session_id INTEGER NOT NULL, t0 REAL NOT NULL, data BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS chunks_session ON frame_chunks(session_id);
            """);
        // Added later (memory while playing). Old databases get the columns, empty for past sessions.
        AddColumn("samples", "game_ram", "REAL");
        AddColumn("samples", "game_hf", "REAL");
        AddColumn("samples", "ram_used", "REAL");
        AddColumn("samples", "ccd0_load", "REAL");
        AddColumn("samples", "ccd1_load", "REAL");
        AddColumn("samples", "other_parked", "REAL");
        AddColumn("samples", "game_ccd", "INTEGER");
        AddColumn("sessions", "game_ram_max", "REAL");
        AddColumn("sessions", "ram_max", "REAL");
        // Stutter analysis v2 (2026-11-27): exact frame timings, drivers, other programs, the experiment.
        foreach (var (c, t) in new[] { ("precise", "INTEGER"), ("cpu_busy", "REAL"), ("cpu_wait", "REAL"), ("gpu_busy", "REAL"), ("gpu_wait", "REAL"),
                     ("mode", "INTEGER"), ("dpc_ms", "REAL"), ("dpc_driver", "TEXT"), ("overlap", "INTEGER"), ("cond", "INTEGER"), ("box", "BLOB") })
            AddColumn("events", c, t);
        AddColumn("samples", "cond", "INTEGER");
        AddColumn("sessions", "composed", "REAL");
        AddColumn("sessions", "sensor_duty", "REAL");
        // Before/after markers (2026-11-28): RAM speed, the game's own version, Windows' build.
        AddColumn("sessions", "ram_speed", "INTEGER");
        AddColumn("sessions", "game_version", "TEXT");
        AddColumn("sessions", "os_build", "TEXT");
        // PC latency of NVIDIA Reflex games (2026-11-28).
        AddColumn("samples", "pc_lat", "REAL");
        AddColumn("sessions", "pc_latency", "REAL");
        // The game's graphics settings at the start ("key=value" lines), for the before/after markers (2026-11-28).
        AddColumn("sessions", "game_settings", "TEXT");
        // Temperatures under the same load (GPU at 90 % or more), to see them creep up over months: dust, old thermal paste
        // or a warmer room. -1 = the session never had that load. Worked out once for older sessions.
        AddColumn("sessions", "gpu_hot", "REAL");
        AddColumn("sessions", "cpu_hot", "REAL");
        AddColumn("sessions", "net_link", "TEXT");
        // The game server's and the internet's pings each on its own (2026-11-29), to tell the server's lag from the line's.
        AddColumn("samples", "srv_ping", "REAL");
        AddColumn("samples", "inet_ping", "REAL");
        // Time out of the game (alt-tab, the Start menu, another window in front) (2026-12-05): 1 on those seconds, whose
        // FPS is not kept, and the session's total. Null on older sessions: not known.
        AddColumn("samples", "away", "INTEGER");
        AddColumn("sessions", "away_s", "REAL");
        // what held the hardware back, each second (Live.HwLimits)
        foreach (var (c, t) in new[] { ("gpu_limit", "INTEGER"), ("bound", "INTEGER"), ("core_max", "REAL"), ("cpu_clock", "REAL"), ("gpu_clock", "REAL"), ("dpc_long", "REAL") })
            AddColumn("samples", c, t);
        // memory and disk, each second (Análisis «Memoria» and «Disco»)
        foreach (var c in new[] { "mem_commit", "mem_limit", "hard_faults", "pf_used", "disk_busy", "disk_lat", "disk_queue", "disk_temp", "disk_read" })
            AddColumn("samples", c, "REAL");
        // The whole PC's hard faults a second (2026-12-11). hard_faults, no longer written, held the pages read from disk
        // instead, some 16 per fault when a program reads files in order: never add the two together.
        AddColumn("samples", "faults", "REAL");
        // Your own note on a session («ratón nuevo», «con amigos») (2026-12-17), written from the widget.
        AddColumn("sessions", "note", "TEXT");
        // The overlays hooked into the game, the energy used, the CPU's power each second, the other programs' use of the
        // graphics card (2026-12-17). The GPU's energy is worked out once for older sessions from their samples.
        AddColumn("sessions", "overlays", "TEXT");
        AddColumn("sessions", "gpu_wh", "REAL");
        AddColumn("sessions", "cpu_wh", "REAL");
        AddColumn("samples", "cpu_power", "REAL");
        // 1: its samples and frame times were removed in «Tus datos» (Storage.DataCare); its figures stay.
        AddColumn("sessions", "trimmed", "INTEGER");
        Exec("""
            UPDATE sessions SET gpu_wh = COALESCE((SELECT SUM(sa.gpu_power) / 3600.0 FROM samples sa WHERE sa.session_id = sessions.id), -1)
            WHERE gpu_wh IS NULL AND end_ms IS NOT NULL
            """);
        Exec("""
            UPDATE sessions SET gpu_hot = COALESCE((SELECT AVG(sa.gpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.gpu_temp IS NOT NULL), -1),
                                cpu_hot = COALESCE((SELECT AVG(sa.cpu_temp) FROM samples sa WHERE sa.session_id = sessions.id AND sa.gpu_load >= 90 AND sa.cpu_temp IS NOT NULL), -1)
            WHERE gpu_hot IS NULL AND end_ms IS NOT NULL
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS drivers(session_id INTEGER NOT NULL, name TEXT NOT NULL, count INTEGER, total_ms REAL, max_ms REAL, over1 INTEGER, over4 INTEGER);
            CREATE INDEX IF NOT EXISTS drivers_session ON drivers(session_id);
            CREATE TABLE IF NOT EXISTS procs(session_id INTEGER NOT NULL, name TEXT NOT NULL, normal REAL, at_stutters REAL, flagged INTEGER, stutters INTEGER);
            CREATE INDEX IF NOT EXISTS procs_session ON procs(session_id);
            CREATE TABLE IF NOT EXISTS covers(session_id INTEGER NOT NULL, t REAL NOT NULL, mode INTEGER, game_class TEXT, fills INTEGER, windows TEXT);
            CREATE INDEX IF NOT EXISTS covers_session ON covers(session_id);
            """);
        // the other programs' share of the graphics card, usually and at stutters (2026-12-17)
        AddColumn("procs", "gpu_normal", "REAL");
        AddColumn("procs", "gpu_at", "REAL");
        // Until 2026-11-28 a stutter was put on a driver from the busiest CPU's whole DPC time, which on CPU 0 is never
        // small: every such "Driver" was a false positive (no driver held a CPU more than 1.5 ms). Relabelled once.
        Exec("""
            UPDATE events SET cause = 'Pico de CPU',
              detail = 'el juego tardó ' || replace(printf('%.1f', COALESCE(cpu_busy, ms)), '.', ',') || ' ms en preparar el frame (antes se atribuyó por error a un driver)'
            WHERE cause = 'Driver' AND session_id IN (SELECT id FROM sessions WHERE start_ms < 1795872000000)
            """);
    }

    public void AddColumn(string table, string column, string type)
    {
        var cols = Write(() => Rows(_c, $"PRAGMA table_info({table})", r => r.GetString(1), []));
        if (!cols.Contains(column, StringComparer.OrdinalIgnoreCase)) Exec($"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    public void Exec(string sql, params (string, object?)[] p) => Write(() => Run(_c, sql, p));

    public long Insert(string sql, params (string, object?)[] p) => Write(() =>
    {
        using var cmd = Cmd(_c, sql + "; SELECT last_insert_rowid();", p);
        return (long)cmd.ExecuteScalar()!;
    });

    /// <summary>Reads, on a connection that cannot write.</summary>
    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _slots.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this); // closed while this waited
            using var c = new SqliteConnection(_readers);
            c.Open();
            Run(c, "PRAGMA busy_timeout = 5000; PRAGMA query_only = ON", []);
            return Rows(c, sql, map, p);
        }
        finally { _slots.Release(); }
    }

    /// <summary>Runs several writes as one transaction.</summary>
    public void Batch(Action<Func<string, (string, object?)[], int>> body) => Write(() =>
    {
        using var tx = _c.BeginTransaction();
        body((sql, p) =>
        {
            using var cmd = Cmd(_c, sql, p);
            cmd.Transaction = tx;
            return cmd.ExecuteNonQuery();
        });
        tx.Commit();
        return 0;
    });

    /// <summary>One write at a time. While it waits, a compaction under way gives way to it.</summary>
    private T Write<T>(Func<T> body)
    {
        Interlocked.Increment(ref _waiting);
        try { Monitor.Enter(_lock); }
        finally { Interlocked.Decrement(ref _waiting); }
        try { return body(); }
        finally { Monitor.Exit(_lock); }
    }

    // ------------------------------------------------------------------ maintenance
    /// <summary>A session is starting: no compaction from now on, and one under way is undone.</summary>
    public void PauseMaintenance() => _paused = true;

    /// <summary>The session is over.</summary>
    public void ResumeMaintenance() => _paused = false;

    public bool MaintenancePaused => _paused;

    private bool GiveWay => _paused || _disposed || Volatile.Read(ref _waiting) > 0;

    /// <summary>Bytes in use and bytes free inside the file (kept for new data until it is compacted).</summary>
    internal (long Used, long Free) Pages() => Query("""
        SELECT (c.page_count - f.freelist_count) * s.page_size, f.freelist_count * s.page_size
        FROM pragma_page_count c, pragma_freelist_count f, pragma_page_size s
        """, r => (r.GetInt64(0), r.GetInt64(1)))[0];

    /// <summary>
    /// Gives the file's free space back to the disk. False if it was left for later: during a session, or when a write came
    /// while it ran, which undoes it at once (nothing is lost). Only its last step, copying the compacted pages to the
    /// journal, cannot be interrupted; taking them to the file is done without keeping any write waiting.
    /// </summary>
    internal bool Compact()
    {
        lock (_lock)
        {
            if (GiveWay) return false;
            Run(_c, "PRAGMA wal_autocheckpoint = 0", []); // or the VACUUM would also do the checkpoint, with the lock held
            SQLitePCL.raw.sqlite3_progress_handler(_c.Handle, 1000, _ => GiveWay ? 1 : 0, null);
            var done = false;
            try { Run(_c, "VACUUM", []); done = true; }
            catch (SqliteException e) when (e.SqliteErrorCode == SQLitePCL.raw.SQLITE_INTERRUPT) { return false; }
            finally
            {
                // off again before any other write: it would be the one interrupted
                SQLitePCL.raw.sqlite3_progress_handler(_c.Handle, 0, null, null);
                if (!done) Run(_c, $"PRAGMA wal_autocheckpoint = {AutoCheckpoint}", []);
            }
        }
        try
        {
            using var c = Apart(SqliteOpenMode.ReadWrite);
            Run(c, "PRAGMA wal_checkpoint(PASSIVE)", []);
        }
        finally
        {
            // little is left to do by now; with a reading under way the journal is just emptied later
            Write(() => _disposed ? 0 : Run(_c, $"PRAGMA wal_autocheckpoint = {AutoCheckpoint}; PRAGMA wal_checkpoint(TRUNCATE)", []));
        }
        return true;
    }

    /// <summary>A consistent, compacted copy at <paramref name="file"/>, which must not exist. It only reads: writes go on
    /// meanwhile and are not in it.</summary>
    internal void CopyTo(string file)
    {
        // its own connection: the readers' query_only refuses writing the copy too
        using var c = Apart(SqliteOpenMode.ReadOnly);
        Run(c, "PRAGMA busy_timeout = 5000", []);
        Run(c, "VACUUM INTO $f", [("$f", file)]);
    }

    private SqliteConnection Apart(SqliteOpenMode mode)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = FilePath, Mode = mode, Pooling = false }.ToString());
        try { c.Open(); return c; }
        catch { c.Dispose(); throw; }
    }

    private static int Run(SqliteConnection c, string sql, (string, object?)[] p)
    {
        using var cmd = Cmd(c, sql, p);
        return cmd.ExecuteNonQuery();
    }

    private static List<T> Rows<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> map, (string, object?)[] p)
    {
        using var cmd = Cmd(c, sql, p);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private static SqliteCommand Cmd(SqliteConnection c, string sql, (string, object?)[] p)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

    /// <summary>Closes the readers first (those under way have two seconds) and the writer last: the last connection to
    /// close takes the journal into the file, and only the writer can.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var until = Environment.TickCount64 + 2000;
        var free = 0;
        while (free < MaxReaders && _slots.Wait((int)Math.Max(0, until - Environment.TickCount64))) free++;
        using (var c = new SqliteConnection(_readers)) SqliteConnection.ClearPool(c);
        lock (_lock) _c.Dispose();
        if (free > 0) _slots.Release(free); // whoever was waiting finds it closed
    }
}
