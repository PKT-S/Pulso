using Microsoft.Data.Sqlite;

namespace Pulso.Agent.Storage;

/// <summary>
/// SQLite store in Security.DataFolder (%ProgramData%\Pulso as administrator, %LOCALAPPDATA%\Pulso otherwise). One connection, serialised by a lock (writes are tiny and ~1/s).
/// ~1 sample row per second of play (≈ 15 MB per 100 h) plus compressed frametimes.
/// </summary>
public sealed class Db : IDisposable
{
    public static readonly string Folder = Security.DataFolder;
    public static readonly string File = Path.Combine(Folder, "pulso.db");

    private readonly SqliteConnection _c;
    private readonly object _lock = new();

    public Db() : this(File, ensureFolder: true) { }

    /// <summary>A database at another path (the tests use a temporary one).</summary>
    internal Db(string file, bool ensureFolder = false)
    {
        if (ensureFolder) Security.EnsureDataFolder();
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        _c.Open();
        Exec("""
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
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
        var cols = Query($"PRAGMA table_info({table})", r => r.GetString(1));
        if (!cols.Contains(column, StringComparer.OrdinalIgnoreCase)) Exec($"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    public void Exec(string sql, params (string, object?)[] p)
    {
        lock (_lock)
        {
            using var cmd = Cmd(sql, p);
            cmd.ExecuteNonQuery();
        }
    }

    public long Insert(string sql, params (string, object?)[] p)
    {
        lock (_lock)
        {
            using var cmd = Cmd(sql + "; SELECT last_insert_rowid();", p);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p)
    {
        lock (_lock)
        {
            using var cmd = Cmd(sql, p);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    /// <summary>Runs several writes as one transaction.</summary>
    public void Batch(Action<Func<string, (string, object?)[], int>> body)
    {
        lock (_lock)
        {
            using var tx = _c.BeginTransaction();
            body((sql, p) =>
            {
                using var cmd = Cmd(sql, p);
                cmd.Transaction = tx;
                return cmd.ExecuteNonQuery();
            });
            tx.Commit();
        }
    }

    private SqliteCommand Cmd(string sql, (string, object?)[] p)
    {
        var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public static double? D(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDouble(i);

    public void Dispose()
    {
        lock (_lock) _c.Dispose();
    }
}
