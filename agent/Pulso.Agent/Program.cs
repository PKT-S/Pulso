using System.IO.Pipes;
using System.Net.WebSockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Pulso.Agent;
using Pulso.Agent.Frames;
using Pulso.Agent.Games;
using Pulso.Agent.Live;
using Pulso.Agent.Net;
using Pulso.Agent.Sensors;
using Pulso.Agent.Sessions;
using Pulso.Agent.Storage;
using Pulso.Agent.Updates;


// As administrator, only from a folder ordinary users cannot write (see Security.cs).
if (Security.Elevated && !Security.InstallProtected)
{
    Security.EnsureDataFolder();
    File.AppendAllText(Path.Combine(Security.DataFolder, "agent.log"),
        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} ERROR Refusing to run as administrator from {AppContext.BaseDirectory}: install it with scripts\\install.cmd (Program Files).{Environment.NewLine}");
    return 2;
}
Options.Load(args);
// Off the V-Cache CCD the game runs on (PresentMon, started by the agent, inherits it).
Pulso.OffVcache.Apply();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
// No network at all: the agent listens only on a named pipe (no TCP port, no web pages). Only this user (the widget runs as
// it) and administrators may connect; never over the network, never from a sandboxed app (no AppContainer entry).
// Only administrators may create more instances of it, so an ordinary program cannot slip in as a second listener; the
// widget also checks that the process on the other end is Pulso.Agent.exe from its own folder (Security.cs).
builder.WebHost.UseNamedPipes(o =>
{
    o.CurrentUserOnly = false; // elevated, the pipe's owner is Administrators: the ACL below says who may connect instead
    o.PipeSecurity = PipeAcl();
});
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenNamedPipe(Security.PipeName);
    k.Limits.MaxRequestBodySize = 4096;
    k.AddServerHeader = false;
});
builder.Logging.SetMinimumLevel(LogLevel.Information).AddFilter("Microsoft", LogLevel.Warning);
builder.Services.AddSingleton<ILoggerProvider>(_ => new FileLoggerProvider()); // made by the container, so it is closed at the end

builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton<HardwareMonitor>();
builder.Services.AddSingleton<MemoryMonitor>();
builder.Services.AddSingleton<DiskMonitor>();
builder.Services.AddSingleton<FrameHub>();
builder.Services.AddSingleton<SessionRecorder>();
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddSingleton<NetworkMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NetworkMonitor>());
builder.Services.AddSingleton<PresentMonReader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PresentMonReader>());
builder.Services.AddSingleton<DpcMonitor>();
builder.Services.AddSingleton<Experiment>();
builder.Services.AddSingleton<LiveHistory>();
builder.Services.AddSingleton<NetIncidents>();
builder.Services.AddSingleton<PcEvents>();
builder.Services.AddSingleton<DataCare>();
builder.Services.AddSingleton<ProcessLog>();
builder.Services.AddSingleton<LiveService>();
builder.Services.AddSingleton<Updater>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LiveService>());

var app = builder.Build();
app.Services.GetRequiredService<PcEvents>(); // reads Windows' event logs from the start, not on the first request
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var liveClients = 0;

// No browser can reach a named pipe; a request that says it comes from a web page is refused all the same.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Headers.Origin.Count > 0) { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    await next();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

app.MapGet("/api/status", (LiveService live, PresentMonReader pm) =>
{
    var s = live.Current;
    return new
    {
        agent = "Pulso",
        version = typeof(Program).Assembly.GetName().Version?.ToString(3),
        elevated = HardwareMonitor.IsElevated,
        pawnIo = HardwareMonitor.PawnIoInstalled,
        presentMon = pm.Status,
        cpu = s.Cpu.Name,
        gpu = s.Gpu.Name,
        ramTotal = s.Ram.Total,
        db = Db.File,
    };
});

// «Actualizar»: the newest signed release, downloaded, checked and installed by the agent (Updates/Updater.cs).
app.MapGet("/api/update", (Updater u) => u.State);
app.MapPost("/api/update", (Updater u) => u.Start());

app.MapGet("/api/sessions", (Db db) => db.Query("""
    SELECT s.id, s.exe, COALESCE(g.name, s.game), s.start_ms, s.end_ms, s.fps, s.low1, s.low01, s.gpu_max, s.cpu_max, s.ping_avg, s.stutters,
           s.server, s.driver, s.game_ram_max, s.ram_max, g.icon IS NOT NULL, s.ram_speed, s.game_version, s.os_build, s.pc_latency, s.gpu_hot, s.cpu_hot, s.net_link, s.away_s, s.note, s.overlays, s.gpu_wh, s.cpu_wh, s.trimmed
    FROM sessions s LEFT JOIN games g ON g.exe = lower(s.exe) WHERE s.end_ms IS NOT NULL ORDER BY s.start_ms
    """, r => new SessionSummary
{
    Id = r.GetInt64(0), Exe = r.GetString(1), Name = r.GetString(2), Start = r.GetInt64(3),
    Minutes = Math.Round((r.GetInt64(4) - r.GetInt64(3)) / 60000.0, 1),
    Fps = Db.D(r, 5), Low = Db.D(r, 6), Low01 = Db.D(r, 7), GpuMax = Db.D(r, 8), CpuMax = Db.D(r, 9), Ping = Db.D(r, 10),
    Stutters = r.GetInt32(11), Server = r.IsDBNull(12) ? null : r.GetString(12), Driver = r.IsDBNull(13) ? null : r.GetString(13),
    GameRamMax = Db.D(r, 14), RamMax = Db.D(r, 15), Icon = r.GetBoolean(16),
    RamSpeed = r.IsDBNull(17) ? null : r.GetInt32(17), GameVersion = r.IsDBNull(18) ? null : r.GetString(18), OsBuild = r.IsDBNull(19) ? null : r.GetString(19), PcLatency = Db.D(r, 20), GpuHot = Db.D(r, 21) is double gh && gh > 0 ? Math.Round(gh, 1) : null, CpuHot = Db.D(r, 22) is double ch && ch > 0 ? Math.Round(ch, 1) : null,
    NetLink = r.IsDBNull(23) ? null : r.GetString(23), AwayMinutes = Db.D(r, 24) is double aw ? Math.Round(aw / 60.0, 1) : null,
    Note = r.IsDBNull(25) ? null : r.GetString(25), Overlays = r.IsDBNull(26) ? null : r.GetString(26),
    GpuWh = Db.D(r, 27) is double gw && gw >= 0 ? Math.Round(gw, 1) : null, CpuWh = Db.D(r, 28) is double cw ? Math.Round(cw, 1) : null,
    Trimmed = !r.IsDBNull(29) && r.GetInt32(29) == 1,
}));

// Your note on a session: up to 200 characters of plain text, or empty to remove it. The custom header cannot be sent
// by a website without a CORS preflight, which this agent never answers.
app.MapPost("/api/sessions/{id:long}/note", async (long id, HttpContext ctx, Db db) =>
{
    if (ctx.Request.Headers["X-Pulso"] != "1") return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (ctx.Request.ContentLength is null or > 2048) return Results.BadRequest();
    try
    {
        using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
        if (!doc.RootElement.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) return Results.BadRequest();
        var text = SessionNote.Clean(t.GetString());
        db.Exec("UPDATE sessions SET note = $n WHERE id = $id", ("$n", text), ("$id", id));
        return Results.Ok(new { note = text });
    }
    catch (JsonException) { return Results.BadRequest(); }
});

// «Tus datos»: the database's size, a copy of it streamed to the widget (which saves it in your Documents), and slimming
// the sessions older than N months. Neither heavy one is started with a game being recorded, for the disk's sake; a game
// that starts meanwhile does not wait for them to end (the copy only reads, and slimming gives way to it).
app.MapGet("/api/data", (int? months, DataCare care) => Results.Ok(care.Read(months ?? 6)));
app.MapPost("/api/data/copy", (HttpContext ctx, DataCare care, SessionRecorder rec) =>
{
    if (ctx.Request.Headers["X-Pulso"] != "1") return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (rec.Active) return Results.Conflict(new { error = "game" });
    var file = care.Copy();
    var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, 1 << 16, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    return Results.Stream(stream, "application/vnd.sqlite3");
});
app.MapPost("/api/data/trim", (int? months, HttpContext ctx, DataCare care, SessionRecorder rec) =>
{
    if (ctx.Request.Headers["X-Pulso"] != "1") return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (months is null or < 1 or > 120) return Results.BadRequest();
    if (rec.Active) return Results.Conflict(new { error = "game" });
    var (n, freed) = care.Trim(months.Value);
    return Results.Ok(new { sessions = n, freed });
});

// What went wrong on the PC (Windows' event logs, PcEvents): the last N days, or one session's.
app.MapGet("/api/pc-events", (int? days, long? session, PcEvents ev) =>
    Results.Ok(ev.Since(DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days ?? 30, 1, 365)).ToUnixTimeSeconds(), session)));

// How the graphics card is connected, for «Revisión del PC» (the rest of the review the widget reads itself).
app.MapGet("/api/pc-check", (HardwareMonitor hw) => Results.Ok(new { gpu = hw.GpuBus() }));

// A game's icon, as read from its exe when it was recorded (PNG, a one-image .ico or Steam's JPEG). Only bytes from the
// games table are ever sent, under the type stored with them; the agent never decodes them.
app.MapGet("/api/icons/{exe}", (string exe, GameCatalog games, HttpContext ctx) =>
{
    if (exe.Length is 0 or > 128 || exe.IndexOfAny(['/', '\\', ':']) >= 0) return Results.NotFound();
    if (games.IconOf(exe) is not { } icon) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.Bytes(icon.Data, icon.Type);
});

app.MapGet("/api/sessions/{id:long}/series", (long id, Db db, LiveService live) =>
{
    const int step = 10;
    var dto = new SessionSeriesDto { Step = step };
    foreach (var row in db.Query($"""
        SELECT t / 10 AS b, AVG(fps), AVG(gpu_temp), AVG(cpu_temp), AVG(ping), MAX(game_ram), MAX(ram_used), MAX(game_hf),
               AVG(ccd0_load), AVG(ccd1_load), AVG(other_parked), AVG(game_ccd), AVG(srv_ping), AVG(inet_ping), AVG(away),
               MAX(CASE WHEN {RamInfo.TightSql} THEN game_hf WHEN game_hf IS NOT NULL THEN 0 END)
        FROM samples x WHERE session_id=$id GROUP BY b ORDER BY b
        """, r => (B: r.GetInt64(0), Fps: Db.D(r, 1), Gpu: Db.D(r, 2), Cpu: Db.D(r, 3), Ping: Db.D(r, 4), Gr: Db.D(r, 5), Ru: Db.D(r, 6), Hf: Db.D(r, 7),
                   C0: Db.D(r, 8), C1: Db.D(r, 9), Op: Db.D(r, 10), Gc: Db.D(r, 11), Sp: Db.D(r, 12), Ip: Db.D(r, 13), Aw: Db.D(r, 14), Pg: Db.D(r, 15)), ("$id", id), ("$rt", live.Current.Ram.Total ?? 0)))
    {
        dto.T.Add(row.B * step);
        dto.Fps.Add(row.Fps is null ? null : Math.Round(row.Fps.Value, 1));
        dto.Gpu.Add(row.Gpu is null ? null : Math.Round(row.Gpu.Value, 1));
        dto.Cpu.Add(row.Cpu is null ? null : Math.Round(row.Cpu.Value, 1));
        dto.Ping.Add(row.Ping is null ? null : Math.Round(row.Ping.Value, 1));
        dto.GameRam.Add(row.Gr is null ? null : Math.Round(row.Gr.Value, 2));
        dto.Ram.Add(row.Ru is null ? null : Math.Round(row.Ru.Value, 1));
        dto.HardFaults.Add(row.Hf is null ? null : Math.Round(row.Hf.Value));
        dto.Paging.Add(row.Pg is null ? null : Math.Round(row.Pg.Value));
        dto.Ccd0.Add(row.C0 is null ? null : Math.Round(row.C0.Value, 1));
        dto.Ccd1.Add(row.C1 is null ? null : Math.Round(row.C1.Value, 1));
        dto.OtherParked.Add(row.Op is null ? null : Math.Round(row.Op.Value, 2));
        dto.GameCcd.Add(row.Gc is null ? null : Math.Round(row.Gc.Value, 2));
        dto.Server.Add(row.Sp is null ? null : Math.Round(row.Sp.Value, 1));
        dto.Internet.Add(row.Ip is null ? null : Math.Round(row.Ip.Value, 1));
        dto.Away.Add(row.Aw is null ? null : Math.Round(row.Aw.Value, 2));
    }
    if (dto.Away.All(v => v is null)) dto.Away.Clear();
    // the server's lags, second by second (a 10 s average would hide them)
    var pings = db.Query("SELECT t, srv_ping, inet_ping FROM samples WHERE session_id=$id AND inet_ping IS NOT NULL ORDER BY t",
        r => (T: r.GetInt64(0), Server: Db.D(r, 1), Internet: Db.D(r, 2)), ("$id", id));
    dto.ServerLags = Pulso.Agent.Net.ServerLag.Find(pings, Pulso.Agent.Sessions.Matches.Of(db, id).Skip(1).Select(m => m.From).ToList());
    if (dto.Server.All(v => v is null)) dto.Server.Clear();
    if (dto.Internet.All(v => v is null)) dto.Internet.Clear();
    dto.Events = db.Query("""
        SELECT rowid, t, ms, cause, detail, precise, cpu_busy, cpu_wait, gpu_busy, gpu_wait, mode, dpc_ms, dpc_driver, overlap, cond, box IS NOT NULL
        FROM events WHERE session_id=$id ORDER BY t
        """,
        r => new SeriesEvent
        {
            Id = r.GetInt64(0), T = r.GetDouble(1), Ms = r.GetDouble(2), Cause = r.GetString(3), Detail = r.IsDBNull(4) ? "" : r.GetString(4),
            Precise = r.IsDBNull(5) ? null : r.GetInt32(5) == 1, CpuBusy = Db.D(r, 6), CpuWait = Db.D(r, 7), GpuBusy = Db.D(r, 8), GpuWait = Db.D(r, 9),
            Mode = r.IsDBNull(10) ? null : r.GetInt32(10), DpcMs = Db.D(r, 11), DpcDriver = r.IsDBNull(12) ? null : r.GetString(12),
            Overlap = r.IsDBNull(13) ? null : r.GetInt32(13), Cond = r.IsDBNull(14) ? null : r.GetInt32(14), Box = r.GetBoolean(15),
        }, ("$id", id));
    return dto.T.Count == 0 ? Results.NotFound() : Results.Ok(dto);
});

// The live view's metrics over the last N seconds (30 s to 24 h), for the detail pages.
// Every live metric over the last N seconds, with what the hardware can reach and the programs that used the CPU.
app.MapGet("/api/history", (int? seconds, LiveHistory history, ProcessLog procs, LiveService live) =>
{
    var d = history.Query(seconds ?? 300);
    var c = live.Current;
    void Info(string k, double? v) { if (v is > 0) d.Info[k] = v.Value; }
    Info("gpu_clock_max", c.Gpu.ClockMax); Info("gpu_power_limit", c.Gpu.PowerLimit); Info("vram_total", c.Gpu.VramTotal);
    Info("cpu_clock_max", c.Cpu.ClockMax); Info("cpu_threads", Environment.ProcessorCount); Info("ram_total", c.Ram.Total);
    Info("commit_peak", c.Ram.CommitPeak); Info("commit_limit", c.Ram.CommitLimit);
    Info("disk_free", c.Disk?.Free); Info("disk_total", c.Disk?.Total); Info("disk_temp_warn", c.Disk?.TempWarn); Info("disk_life", c.Disk?.Life);
    void Note(string k, string? v) { if (!string.IsNullOrEmpty(v)) d.Notes[k] = v; }
    Note("pf_mode", c.Ram.PageFileMode); Note("pf_path", string.Join(", ", c.Ram.PageFiles.Select(f => f.Path)));
    Note("disk_name", c.Disk?.Name); Note("disk_kind", c.Disk?.Kind); Note("disk_letters", c.Disk?.Letters);
    try { d.Procs = procs.Query(d.Seconds); } catch { /* without the programs */ }
    return Results.Ok(d);
});

// Who held the frames back and the hardware's limits over the last N days of games (Análisis «GPU» and «CPU»).
app.MapGet("/api/hw/limits", (int? days, string? exe, SessionRecorder rec, LiveService live) =>
{
    var c = live.Current;
    var d = rec.HwLimits(DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days ?? 30, 1, 3660)).ToUnixTimeMilliseconds(), string.IsNullOrEmpty(exe) ? null : exe, c.Cpu.ClockMax, c.Ram.Total);
    d.Ram = new RamInfo { Total = c.Ram.Total, Commit = c.Ram.Commit, CommitLimit = c.Ram.CommitLimit, CommitPeak = c.Ram.CommitPeak, PageFiles = c.Ram.PageFiles, PageFileMode = c.Ram.PageFileMode, Compressed = c.Ram.Compressed };
    d.DiskNow = c.Disk is { } k ? new DiskInfo { Number = k.Number, Name = k.Name, Kind = k.Kind, Letters = k.Letters, Free = k.Free, Total = k.Total, Temp = k.Temp, TempWarn = k.TempWarn, Life = k.Life, Written = k.Written, Hours = k.Hours } : null;
    return Results.Ok(d);
});

// Network lags with their cause: the last N seconds (the detail page) or N days (Análisis), optionally of one game.
app.MapGet("/api/net/events", (int? seconds, int? days, string? exe, NetIncidents lags) =>
{
    var from = seconds is { } s ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Math.Clamp(s, 30, 86400)
        : DateTimeOffset.UtcNow.AddDays(-Math.Clamp(days ?? 30, 1, 3660)).ToUnixTimeSeconds();
    return Results.Ok(lags.Since(from, string.IsNullOrEmpty(exe) ? null : exe));
});

Api.MapStutters(app);

// Diagnostics only with --debug.
if (Options.Debug) app.MapGet("/api/debug/sensors", (HardwareMonitor hw) => hw.Dump());
// Which processes are presenting frames right now (to see why a game was or was not detected).
if (Options.Debug) app.MapGet("/api/debug/presenters", (FrameHub hub) => hub.Rates().Select(kv => new { pid = kv.Key, app = kv.Value.App, fps = kv.Value.Fps }).OrderByDescending(x => x.fps));

// Live feed. Each client gets the snapshot plus only the frames it has not seen yet.
// The client can slow the feed down ("Modo en partida"): {"rate": 2}.
app.Map("/ws/live", async (HttpContext ctx, LiveService live, FrameHub hub) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    if (Interlocked.Increment(ref liveClients) > 8) { Interlocked.Decrement(ref liveClients); ctx.Response.StatusCode = 429; return; }
    try {
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var rate = 10;
    long seq = 0;
    var ct = ctx.RequestAborted;
    _ = Task.Run(async () =>
    {
        var buf = new byte[256];
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                using var doc = JsonDocument.Parse(buf.AsMemory(0, r.Count));
                if (doc.RootElement.TryGetProperty("rate", out var v) && v.TryGetInt32(out var n)) rate = Math.Clamp(n, 1, 20);
            }
        }
        catch { /* client went away or sent garbage */ }
    }, ct);
    try
    {
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var (frames, s) = hub.FramesSince(seq);
            seq = s;
            var snap = live.Current with { Frames = frames };
            await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(snap, json), WebSocketMessageType.Text, true, ct);
            await Task.Delay(1000 / rate, ct);
        }
    }
    catch (Exception e) when (e is OperationCanceledException or WebSocketException) { }
    } finally { Interlocked.Decrement(ref liveClients); }
});

app.Lifetime.ApplicationStarted.Register(() =>
    app.Logger.LogInformation("Pulso agent on pipe {Pipe} · admin={Admin} · PawnIO={Pawn} · db={Db}",
        Security.PipeName, HardwareMonitor.IsElevated, HardwareMonitor.PawnIoInstalled, Db.File));

app.Run();
return 0;

// Who may use the pipe: this user to read and write (an unelevated agent also creates its instances), administrators and
// SYSTEM fully; anyone coming over the network is refused outright.
static PipeSecurity PipeAcl()
{
    var acl = new PipeSecurity();
    var me = WindowsIdentity.GetCurrent().User!;
    acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
    acl.AddAccessRule(new PipeAccessRule(me, Security.Elevated ? PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize : PipeAccessRights.FullControl, AccessControlType.Allow));
    acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
    acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
    return acl;
}
