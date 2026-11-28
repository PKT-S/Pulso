using System.Net.WebSockets;
using System.Text.Json;
using Pulso.Agent;
using Pulso.Agent.Frames;
using Pulso.Agent.Games;
using Pulso.Agent.Live;
using Pulso.Agent.Net;
using Pulso.Agent.Sensors;
using Pulso.Agent.Sessions;
using Pulso.Agent.Storage;

const int Port = 7461;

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
// Localhost only. Nothing on the network can reach the agent unless that is enabled on purpose later.
builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
builder.Logging.SetMinimumLevel(LogLevel.Information).AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddProvider(new FileLoggerProvider());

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
builder.Services.AddSingleton<LiveService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LiveService>());

var app = builder.Build();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var liveClients = 0;

// Only this machine's own pages may talk to the agent: blocks other websites (Origin) and DNS rebinding (Host).
static bool LocalHost(string host) => host is "127.0.0.1" or "localhost" or "[::1]";
app.Use(async (ctx, next) =>
{
    var origin = ctx.Request.Headers.Origin.ToString();
    if (!LocalHost(ctx.Request.Host.Host) || origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && LocalHost(o.Host)))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    // The dashboard only runs its own scripts and only talks to this agent; nothing may frame it.
    var h = ctx.Response.Headers;
    h.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; " +
                              $"connect-src 'self' ws://127.0.0.1:{Port} ws://localhost:{Port}; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Cross-Origin-Resource-Policy"] = "same-origin";
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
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

app.MapGet("/api/sessions", (Db db) => db.Query("""
    SELECT s.id, s.exe, COALESCE(g.name, s.game), s.start_ms, s.end_ms, s.fps, s.low1, s.low01, s.gpu_max, s.cpu_max, s.ping_avg, s.stutters,
           s.server, s.driver, s.game_ram_max, s.ram_max, g.icon IS NOT NULL
    FROM sessions s LEFT JOIN games g ON g.exe = lower(s.exe) WHERE s.end_ms IS NOT NULL ORDER BY s.start_ms
    """, r => new SessionSummary
{
    Id = r.GetInt64(0), Exe = r.GetString(1), Name = r.GetString(2), Start = r.GetInt64(3),
    Minutes = Math.Round((r.GetInt64(4) - r.GetInt64(3)) / 60000.0, 1),
    Fps = Db.D(r, 5), Low = Db.D(r, 6), Low01 = Db.D(r, 7), GpuMax = Db.D(r, 8), CpuMax = Db.D(r, 9), Ping = Db.D(r, 10),
    Stutters = r.GetInt32(11), Server = r.IsDBNull(12) ? null : r.GetString(12), Driver = r.IsDBNull(13) ? null : r.GetString(13),
    GameRamMax = Db.D(r, 14), RamMax = Db.D(r, 15), Icon = r.GetBoolean(16),
}));

// A game's icon, as read from its exe when it was recorded (PNG, a one-image .ico or Steam's JPEG). Only bytes from the
// games table are ever sent, under the type stored with them; the agent never decodes them.
app.MapGet("/api/icons/{exe}", (string exe, GameCatalog games, HttpContext ctx) =>
{
    if (exe.Length is 0 or > 128 || exe.IndexOfAny(['/', '\\', ':']) >= 0) return Results.NotFound();
    if (games.IconOf(exe) is not { } icon) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.Bytes(icon.Data, icon.Type);
});

app.MapGet("/api/sessions/{id:long}/series", (long id, Db db) =>
{
    const int step = 10;
    var dto = new SessionSeriesDto { Step = step };
    foreach (var row in db.Query("""
        SELECT t / 10 AS b, AVG(fps), AVG(gpu_temp), AVG(cpu_temp), AVG(ping), MAX(game_ram), MAX(ram_used), MAX(game_hf),
               AVG(ccd0_load), AVG(ccd1_load), AVG(other_parked), AVG(game_ccd)
        FROM samples WHERE session_id=$id GROUP BY b ORDER BY b
        """, r => (B: r.GetInt64(0), Fps: Db.D(r, 1), Gpu: Db.D(r, 2), Cpu: Db.D(r, 3), Ping: Db.D(r, 4), Gr: Db.D(r, 5), Ru: Db.D(r, 6), Hf: Db.D(r, 7),
                   C0: Db.D(r, 8), C1: Db.D(r, 9), Op: Db.D(r, 10), Gc: Db.D(r, 11)), ("$id", id)))
    {
        dto.T.Add(row.B * step);
        dto.Fps.Add(row.Fps is null ? null : Math.Round(row.Fps.Value, 1));
        dto.Gpu.Add(row.Gpu is null ? null : Math.Round(row.Gpu.Value, 1));
        dto.Cpu.Add(row.Cpu is null ? null : Math.Round(row.Cpu.Value, 1));
        dto.Ping.Add(row.Ping is null ? null : Math.Round(row.Ping.Value, 1));
        dto.GameRam.Add(row.Gr is null ? null : Math.Round(row.Gr.Value, 2));
        dto.Ram.Add(row.Ru is null ? null : Math.Round(row.Ru.Value, 1));
        dto.HardFaults.Add(row.Hf is null ? null : Math.Round(row.Hf.Value));
        dto.Ccd0.Add(row.C0 is null ? null : Math.Round(row.C0.Value, 1));
        dto.Ccd1.Add(row.C1 is null ? null : Math.Round(row.C1.Value, 1));
        dto.OtherParked.Add(row.Op is null ? null : Math.Round(row.Op.Value, 2));
        dto.GameCcd.Add(row.Gc is null ? null : Math.Round(row.Gc.Value, 2));
    }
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

Api.MapStutters(app);

// Opens the native widget (Pulso.Widget.exe, next to the agent) as the normal user: when the agent is elevated it is
// started through explorer.exe, so it never inherits administrator. Nothing else can be launched; the custom header
// cannot be sent by other websites without a CORS preflight, which this agent never answers.
app.MapPost("/api/widget", (HttpContext ctx) =>
{
    if (ctx.Request.Headers["X-Pulso"] != "1") return Results.StatusCode(StatusCodes.Status403Forbidden);
    var exe = Path.Combine(AppContext.BaseDirectory, "Pulso.Widget.exe");
    if (!File.Exists(exe)) return Results.NotFound();
    var running = System.Diagnostics.Process.GetProcessesByName("Pulso.Widget");
    var already = running.Length > 0;
    foreach (var p in running) p.Dispose();
    if (already) return Results.Ok(new { opened = false, running = true });
    var psi = Security.Elevated
        ? new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { exe } }
        : new System.Diagnostics.ProcessStartInfo(exe);
    psi.UseShellExecute = false;
    System.Diagnostics.Process.Start(psi)?.Dispose();
    return Results.Ok(new { opened = true, running = true });
});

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
    app.Logger.LogInformation("Pulso agent on http://127.0.0.1:{Port} · admin={Admin} · PawnIO={Pawn} · db={Db}",
        Port, HardwareMonitor.IsElevated, HardwareMonitor.PawnIoInstalled, Db.File));

app.Run();
return 0;
