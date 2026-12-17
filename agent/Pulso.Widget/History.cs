using System.IO;
using System.Net.Http;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>One recorded session, as /api/sessions gives it.</summary>
public sealed class SessionRow
{
    public long Id { get; init; }
    public string Game { get; init; } = "";   // the exe in lower case: the game's id
    public string Name { get; init; } = "";
    /// <summary>The agent has the game's icon (/api/icons/{exe}).</summary>
    public bool Icon { get; init; }
    public DateTime Start { get; init; }
    public double Minutes { get; init; }
    public double? Fps { get; init; }
    public double? Low { get; init; }
    public double? Low01 { get; init; }
    public double? GpuMax { get; init; }
    public double? CpuMax { get; init; }
    public double? Ping { get; init; }
    public int Stutters { get; init; }
    public string? Server { get; init; }
    public string? Driver { get; init; }
    public double? GameRamMax { get; init; }
    public double? RamMax { get; init; }
    public int? RamSpeed { get; init; }
    public string? GameVersion { get; init; }
    public string? OsBuild { get; init; }
    /// <summary>Average PC latency (NVIDIA Reflex games only), ms.</summary>
    public double? PcLatency { get; init; }
    /// <summary>GPU and CPU temperature while the GPU was at 90 % or more.</summary>
    public double? GpuHot { get; init; }
    public double? CpuHot { get; init; }
    /// <summary>"cable" or "wifi" (null: not known).</summary>
    public string? NetLink { get; init; }
    /// <summary>Minutes out of the game (alt-tab, the Start menu, another window in front): they do not count in the FPS,
    /// the lows or the stutters. Null: recorded before Pulso kept it.</summary>
    public double? AwayMinutes { get; init; }
    /// <summary>«3 min fuera del juego» (under a minute: «menos de 1 min»), or "" when it was never out of it or it is not known.</summary>
    public string AwayText => AwayMinutes is not { } a || a < 0.1 ? "" : (a < 1 ? "menos de 1 min" : Ui.Duration(a)) + " fuera del juego";
    /// <summary>Your note on it («ratón nuevo», «con amigos»), saved by the agent; set here too when you change it.</summary>
    public string? Note { get; set; }
    /// <summary>The overlays that hooked into the game («Discord, Steam»); null when not traced (before 2026-12-17).</summary>
    public string? Overlays { get; init; }
    /// <summary>Energy the graphics card and the CPU used (Wh); the CPU's only since 2026-12-17.</summary>
    public double? GpuWh { get; init; }
    public double? CpuWh { get; init; }
    /// <summary>Its second-by-second detail was removed in «Tus datos»: it cannot be replayed.</summary>
    public bool Trimmed { get; init; }
    public DateTime End => Start.AddMinutes(Minutes);
    public DateTime Day => Start.Date;
    public double StuttersPerHour => Minutes > 0 ? Stutters / (Minutes / 60) : 0;
}

public sealed record StutterEvent(int I, double T, double Ms, string Cause, string Detail)
{
    /// <summary>Since 2026-11-27 (null/0 before): the agent's id, the frame's timings, drivers, Pulso's reads, the experiment.</summary>
    public long Id { get; init; }
    public bool Precise { get; init; }
    public double? CpuBusy { get; init; }
    public double? CpuWait { get; init; }
    public double? GpuBusy { get; init; }
    public double? DpcMs { get; init; }
    public string? DpcDriver { get; init; }
    public int Overlap { get; init; }
    public int? Cond { get; init; }
    public bool HasBox { get; init; }
    /// <summary>How Windows showed the stutter's frame: 1 the game alone on the screen, 2 composed (something over it).</summary>
    public int Mode { get; init; }
    /// <summary>DpcMs is the time above that CPU's usual from 2026-11-28; before, the raw time (which includes the usual).</summary>
    public static readonly DateTime DpcExcessSince = new(2026, 11, 28);
}

/// <summary>One frame of a stutter's black box: ms from the stutter's start, its time and what took it (NaN = not measured).</summary>
public readonly record struct BoxFrame(double T, double Ms, double CpuBusy, double CpuWait, double GpuBusy, int Mode);

/// <summary>The 2 s before and after a stutter, and how long drivers held the busiest CPU in each 10 ms.</summary>
public sealed record BoxData(List<BoxFrame> Frames, double LaneFrom, double LaneSlot, double[] Lane);

/// <summary>A clip saved during a session: when it ends (seconds into the session), how long it is, its file.</summary>
public sealed record ClipRow(double End, double? Seconds, string Name, string Path)
{
    public double Start => Math.Max(0, End - (Seconds ?? 90));
}

/// <summary>One match of a session (cut at loading screens): from/to in seconds into the session.</summary>
public sealed record MatchRow(int N, double From, double To, double Minutes, double? Fps, double? Low1, int Stutters, double PerMinute);

/// <summary>What drivers and other programs did over a session (/api/sessions/{id}/causes).</summary>
public sealed record CausesData(List<(string Name, long Count, double TotalMs, double MaxMs, long Over1)> Drivers,
                                List<(string Name, double Normal, double AtStutters, int Flagged)> Procs,
                                double? Composed, double? SensorDuty, double Seconds, int Precise, int DuringSensors, List<CoverEvent>? Covers = null)
{
    /// <summary>Other programs' share of the graphics card (%), usually and at the stutters; empty before 2026-12-17.</summary>
    public List<(string Name, double Normal, double At)> Gpu { get; init; } = [];
}

/// <summary>A change in how Windows showed the game (1 alone on the screen, 2 composed) and the windows over it then.</summary>
public sealed record CoverEvent(double T, int Mode, bool Fills, List<CoverWin> Above);
public sealed record CoverWin(string Exe, string Class, bool Topmost, double Cover, bool New);

/// <summary>The causes of the stutters analysed in a period, the older ones (not analysed), and the drivers' totals.</summary>
public sealed record PeriodCauses(List<(string Cause, int N)> Causes, int Older, List<(string Name, double MsPerMin, double MaxMs)> Drivers)
{
    /// <summary>Minutes of play analysed so (null: an older agent, or the demo).</summary>
    public double? Minutes { get; init; }
}

/// <summary>The experiment: whether it runs, the block now, and per game the minutes and stutters of each condition.</summary>
public sealed record ExperimentData(bool On, int? Condition, int SecondsLeft, List<(string Exe, string Name, List<(int Cond, double Minutes, int Stutters)> Conds)> Games);

/// <summary>A session's samples in 10-second steps (/api/sessions/{id}/series).</summary>
/// <summary>A metric over a period of the live history: average, extremes and percentiles over every second.</summary>
public sealed record HStat(double Avg, double Min, double Max, double P1, double P5, double P50, double P95, double P99, int N);

/// <summary>A program's CPU over a period: average and worst second (% of the whole CPU), and seconds it ran.</summary>
public sealed record ProcUse(string Name, double Avg, double Max, int Seconds, double Ram = 0, double RamMax = 0, double Commit = 0, double Read = 0, double Write = 0);

/// <summary>A paging file: where, its size, in use and peak (GB).</summary>
public sealed record PageFile(string Path, double Size, double Used, double Peak);

/// <summary>Who held the frames back and the hardware's limits over a period of games (Análisis «GPU» and «CPU»).</summary>
public sealed class HwLimitsData
{
    public Dictionary<int, int> Bound { get; init; } = [];
    public Dictionary<string, Dictionary<int, int>> ByGame { get; init; } = [];
    public Dictionary<int, int> GpuLimit { get; init; } = [];
    public int CpuSeconds { get; init; }
    public int DpcSeconds { get; init; }
    public Dictionary<string, int> Cpu { get; init; } = [];
    public Dictionary<string, double> Figures { get; init; } = [];
    public DateTime? Since { get; init; }
    public List<(string Name, double Normal, double AtStutters, int Flagged, int Sessions)> Procs { get; init; } = [];
    public double? Fig(string k) => Figures.TryGetValue(k, out var v) ? v : null;
    /// <summary>Memory and disk: seconds measured, with each limit, since when; and both as they are now.</summary>
    public int MemSeconds { get; init; }
    /// <summary>Of those, the ones with the whole PC's hard faults counted.</summary>
    public int FaultSeconds { get; init; }
    public int DiskSeconds { get; init; }
    public Dictionary<string, int> Mem { get; init; } = [];
    public Dictionary<string, int> Disk { get; init; } = [];
    public DateTime? MemSince { get; init; }
    public double? RamTotal { get; init; }
    public double? CommitLimit { get; init; }
    public double? CommitPeak { get; init; }
    public double? Compressed { get; init; }
    public List<PageFile> PageFiles { get; init; } = [];
    public string? PageFileMode { get; init; }
    public string? DiskName { get; init; }
    public string? DiskKind { get; init; }
    public string? DiskLetters { get; init; }
    public double? DiskFree { get; init; }
    public double? DiskTotal { get; init; }
    public double? DiskTemp { get; init; }
    public double? DiskTempWarn { get; init; }
    public double? DiskLife { get; init; }
    public double? DiskWritten { get; init; }
    public double? DiskHours { get; init; }
}

/// <summary>The live view's metrics over the last minutes or hours (the detail pages): per stretch of
/// <see cref="Step"/> seconds, their average and their worst, and their figures over the whole period.</summary>
public sealed class LiveHistoryData
{
    public DateTime From { get; init; }
    public int Step { get; init; } = 1;
    public int Seconds { get; init; }
    public double[] T { get; init; } = [];
    public Dictionary<string, double?[]> Avg { get; init; } = [];
    public Dictionary<string, double?[]> Max { get; init; } = [];
    public Dictionary<string, HStat> Stats { get; init; } = [];
    /// <summary>Seconds of each code of the coded metrics («bound»: who set the FPS; «gpu_limit»: the GPU's limit).</summary>
    public Dictionary<string, Dictionary<int, int>> Counts { get; init; } = [];
    /// <summary>What the hardware can reach: gpu_clock_max, gpu_power_limit, vram_total, cpu_clock_max, cpu_threads, ram_total.</summary>
    public Dictionary<string, double> Info { get; init; } = [];
    /// <summary>pf_mode, pf_path, disk_name, disk_kind, disk_letters.</summary>
    public Dictionary<string, string> Notes { get; init; } = [];
    /// <summary>The programs that used the CPU in the period (% of the whole CPU), busiest first.</summary>
    public List<ProcUse> Procs { get; init; } = [];
    public int Count(string key, int code) => Counts.TryGetValue(key, out var c) ? c.GetValueOrDefault(code) : 0;
    public int Total(string key) => Counts.TryGetValue(key, out var c) ? c.Values.Sum() : 0;
    public double? InfoOf(string key) => Info.TryGetValue(key, out var v) ? v : null;
    public double?[] Mean(string key) => Avg.TryGetValue(key, out var v) ? v : new double?[T.Length];
    public double?[] Peak(string key) => Max.TryGetValue(key, out var v) ? v : new double?[T.Length];
}

public sealed class SeriesData
{
    public int Step { get; init; } = 10;
    public double[] T { get; init; } = [];
    public double?[] Fps { get; init; } = [];
    public double?[] Gpu { get; init; } = [];
    public double?[] Cpu { get; init; } = [];
    public double?[] Ping { get; init; } = [];
    public double?[] GameRam { get; init; } = [];
    public double?[] Ram { get; init; } = [];
    /// <summary>The game's hard faults per second, and only those with RAM running short (the rest: reading its files).</summary>
    public double?[] HardFaults { get; init; } = [];
    public double?[] Paging { get; init; } = [];
    public double?[] Ccd0 { get; init; } = [];
    public double?[] Ccd1 { get; init; } = [];
    public double?[] OtherParked { get; init; } = [];
    public double?[] GameCcd { get; init; } = [];
    /// <summary>The game server's and the internet's pings each on its own (empty before 2026-11-29), and the server's
    /// lags with the internet fine, found second by second by the agent.</summary>
    public double?[] Server { get; init; } = [];
    public double?[] Internet { get; init; } = [];
    public List<ServerLagSpan> ServerLags { get; init; } = [];
    public bool SplitPing => Server.Any(v => v is not null) && Internet.Any(v => v is not null);
    public List<StutterEvent> Events { get; init; } = [];
    /// <summary>Share of each bucket out of the game (0–1); empty for sessions recorded before Pulso kept it.</summary>
    public double?[] Away { get; init; } = [];
    public bool AwayAt(int i) => i < Away.Length && Away[i] >= 0.5;
    /// <summary>The stretches (s) spent mostly out of the game, consecutive buckets joined.</summary>
    public List<(double From, double To)> AwaySpans()
    {
        var spans = new List<(double From, double To)>();
        for (var i = 0; i < N; i++)
        {
            if (!AwayAt(i)) continue;
            double from = T[i], to = Math.Min(T[i] + Step, Math.Max(Total, T[i] + Step));
            if (spans.Count > 0 && Math.Abs(spans[^1].To - from) < 0.5) spans[^1] = (spans[^1].From, to); else spans.Add((from, to));
        }
        return spans;
    }
    public int N => T.Length;
    public double Total => T.Length == 0 ? 0 : T[^1];
    public int IndexAt(double seconds) => N == 0 ? 0 : Math.Clamp((int)Math.Round(seconds / Step), 0, N - 1);
}

/// <summary>A stretch of the server lagging while the internet was fine: when (s), its worst ping, the server's usual,
/// the internet's at that moment.</summary>
public sealed record ServerLagSpan(double Start, double End, double Peak, double Usual, double? Internet);

/// <summary>A game as the history knows it: its name, initials and its colour (by order of first appearance, as on the dashboard).</summary>
public sealed record GameInfo(string Id, string Name, string Short, Color Color, bool HasIcon = false);

/// <summary>The play history, read from the agent (only GETs: the widget never writes to it), and what the analysis
/// page works out from it. (Once mirrored the web dashboard's history.ts.)</summary>
public static class History
{
    private static readonly HttpClient Http = new(AgentPipe.Handler, disposeHandler: false) { BaseAddress = AgentPipe.Base, Timeout = TimeSpan.FromSeconds(8) };
    public const int DaysOfHistory = 182;
    public static readonly Color[] GamePalette = new[] { "#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#2f9e2f", "#9085e9", "#e66767" }.Select(Palette.Hex).ToArray();

    public static List<SessionRow> Sessions { get; private set; } = [];
    public static Dictionary<string, GameInfo> Games { get; private set; } = [];
    public static Dictionary<DateTime, double> MinutesByDay { get; private set; } = [];
    public static DateTime? DriverDay { get; private set; }
    public static DateTime Today => DateTime.Today;
    public static bool Loaded { get; private set; }
    private static readonly Dictionary<long, SeriesData> SeriesCache = [];

    public static GameInfo Game(string id) => Games.TryGetValue(id, out var g) ? g : new GameInfo(id, id, Initials(id), GamePalette[0]);
    public static SessionRow? ById(long id) => Sessions.FirstOrDefault(s => s.Id == id);

    private static readonly Dictionary<string, Task<ImageSource?>> Icons = [];

    /// <summary>The game's icon, decoded here (the widget is not elevated; the agent only passes the bytes on): the
    /// largest image in it, frozen. Null if it has none or it cannot be read.</summary>
    public static Task<ImageSource?> Icon(GameInfo g)
    {
        if (!g.HasIcon) return Task.FromResult<ImageSource?>(null);
        lock (Icons)
        {
            if (Icons.TryGetValue(g.Id, out var t)) return t;
            return Icons[g.Id] = Task.Run(async () =>
            {
                try
                {
                    using var res = await Http.GetAsync("api/icons/" + Uri.EscapeDataString(g.Id), HttpCompletionOption.ResponseHeadersRead);
                    if (!res.IsSuccessStatusCode || res.Content.Headers.ContentLength is null or > 2 << 20) return null;
                    var bytes = await res.Content.ReadAsByteArrayAsync();
                    var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(bytes), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    var best = dec.Frames.MaxBy(f => f.PixelWidth);
                    if (best is null || best.PixelWidth > 512 || best.PixelHeight > 512) return null;
                    // a decoder's frame stays bound to this thread even frozen: its pixels are copied into a plain
                    // bitmap that any thread (the interface's) can draw
                    var conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(best, PixelFormats.Pbgra32, null, 0);
                    int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
                    var px = new byte[stride * h];
                    conv.CopyPixels(px, stride, 0);
                    var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, stride);
                    bmp.Freeze();
                    return (ImageSource?)bmp;
                }
                catch { return null; }
            });
        }
    }

    public static async Task<bool> Load()
    {
        try
        {
            var rows = Synthetic.On ? Synthetic.Sessions() : await LoadRows();
            Set(rows);
            // the games' own settings changes, worked out by the agent (it keeps the settings of each session)
            var settings = Synthetic.On ? Synthetic.SettingsChanges() : await LoadSettingsChanges();
            Changes = [.. Changes, .. settings.Where(c => rows.Any(r => r.Game == c.Game))];
            return true;
        }
        catch { return false; }
    }

    private static async Task<List<SessionRow>> LoadRows()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("api/sessions"));
        var list = new List<SessionRow>();
        foreach (var r in doc.RootElement.EnumerateArray())
            list.Add(new SessionRow
            {
                Id = (long)(r.N("id") ?? 0), Game = (r.S("exe") ?? "?").ToLowerInvariant(), Name = r.S("name") ?? r.S("exe") ?? "?", Icon = r.B("icon") == true,
                Start = DateTimeOffset.FromUnixTimeMilliseconds((long)(r.N("start") ?? 0)).LocalDateTime, Minutes = r.N("minutes") ?? 0,
                Fps = r.N("fps"), Low = r.N("low"), Low01 = r.N("low01"), GpuMax = r.N("gpuMax"), CpuMax = r.N("cpuMax"), Ping = r.N("ping"),
                Stutters = (int)(r.N("stutters") ?? 0), Server = r.S("server"), Driver = r.S("driver"), GameRamMax = r.N("gameRamMax"), RamMax = r.N("ramMax"),
                RamSpeed = r.N("ramSpeed") is { } rs ? (int)rs : null, GameVersion = r.S("gameVersion"), OsBuild = r.S("osBuild"), PcLatency = r.N("pcLatency"), GpuHot = r.N("gpuHot"), CpuHot = r.N("cpuHot"), NetLink = r.S("netLink"), AwayMinutes = r.N("awayMinutes"), Note = r.S("note"),
                Overlays = r.S("overlays"), GpuWh = r.N("gpuWh"), CpuWh = r.N("cpuWh"), Trimmed = r.B("trimmed") == true,
            });
        return list;
    }

    private static void Set(List<SessionRow> rows)
    {
        rows.Sort((a, b) => a.Start.CompareTo(b.Start));
        Sessions = rows;
        var games = new Dictionary<string, GameInfo>();
        foreach (var r in rows)
            if (!games.ContainsKey(r.Game)) games[r.Game] = new GameInfo(r.Game, r.Name, Initials(r.Name), GamePalette[games.Count % GamePalette.Length], r.Icon);
        Games = games;
        var m = new Dictionary<DateTime, double>();
        for (var i = 0; i < DaysOfHistory; i++) m[Today.AddDays(-i)] = 0;
        foreach (var s in rows) if (m.ContainsKey(s.Day)) m[s.Day] += s.Minutes;
        MinutesByDay = m;
        DriverDay = null;
        string? prev = null;
        foreach (var s in rows)
        {
            if (s.Driver is null) continue;
            if (prev is not null && s.Driver != prev) DriverDay = s.Day;
            prev = s.Driver;
        }
        Changes = FindChanges(rows);
        Loaded = true;
    }

    public static async Task<SeriesData?> Series(SessionRow s)
    {
        if (SeriesCache.TryGetValue(s.Id, out var c)) return c;
        try
        {
            SeriesData? d;
            if (Synthetic.On) d = Synthetic.Series(s);
            else
            {
                using var resp = await Http.GetAsync($"api/sessions/{s.Id}/series");
                if (!resp.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var r = doc.RootElement;
                var step = (int)(r.N("step") ?? 10);
                var t = r.Nums("t").Select(x => x ?? 0).ToArray();
                double?[] Col(string n) { var a = r.Nums(n); return a.Length == t.Length ? a : new double?[t.Length]; }
                var events = r.A("events").Select(e =>
                {
                    var et = e.N("t") ?? 0;
                    return new StutterEvent(Math.Clamp((int)Math.Round(et / step), 0, Math.Max(0, t.Length - 1)), et, Math.Round(e.N("ms") ?? 0), e.S("cause") ?? "", e.S("detail") ?? "")
                    {
                        Id = (long)(e.N("id") ?? 0), Precise = e.B("precise"), CpuBusy = e.N("cpuBusy"), CpuWait = e.N("cpuWait"), GpuBusy = e.N("gpuBusy"),
                        DpcMs = e.N("dpcMs"), DpcDriver = e.S("dpcDriver"), Overlap = (int)(e.N("overlap") ?? 0), Cond = e.N("cond") is { } c ? (int)c : null, HasBox = e.B("box"), Mode = (int)(e.N("mode") ?? 0),
                    };
                }).ToList();
                d = new SeriesData
                {
                    Step = step, T = t, Fps = Col("fps"), Gpu = Col("gpu"), Cpu = Col("cpu"), Ping = Col("ping"), GameRam = Col("gameRam"), Ram = Col("ram"),
                    HardFaults = Col("hardFaults"), Paging = Col("paging"), Ccd0 = Col("ccd0"), Ccd1 = Col("ccd1"), OtherParked = Col("otherParked"), GameCcd = Col("gameCcd"), Events = events,
                    Server = Col("server"), Internet = Col("internet"), Away = Col("away"),
                    ServerLags = r.A("serverLags").Select(e => new ServerLagSpan(e.N("start") ?? 0, e.N("end") ?? 0, e.N("peak") ?? 0, e.N("usual") ?? 0, e.N("internet"))).ToList(),
                };
            }
            if (d is null || d.N == 0) return null;
            SeriesCache[s.Id] = d;
            return d;
        }
        catch { return null; }
    }

    /// <summary>Network lags with their cause: the last <paramref name="seconds"/>, or else the last <paramref name="days"/>
    /// (optionally one game's); null without the agent.</summary>
    public static async Task<List<NetLag>?> NetLags(int? seconds = null, int? days = null, string? exe = null)
    {
        try
        {
            var q = seconds is { } s ? $"seconds={s}" : $"days={days ?? 30}";
            if (exe is not null) q += "&exe=" + Uri.EscapeDataString(exe);
            using var resp = await Http.GetAsync("api/net/events?" + q);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return NetLag.Parse(doc.RootElement);
        }
        catch { return null; }
    }

    /// <summary>The last <paramref name="seconds"/> of the live history (with or without a game), or null without the agent.</summary>
    public static async Task<LiveHistoryData?> LiveHistory(int seconds)
    {
        try
        {
            using var resp = await Http.GetAsync($"api/history?seconds={seconds}");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            static Dictionary<string, double?[]> Cols(JsonElement o) => o.ValueKind != JsonValueKind.Object ? [] :
                o.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null).ToArray());
            var stats = new Dictionary<string, HStat>();
            if (r.O("stats") is { ValueKind: JsonValueKind.Object } so)
                foreach (var p in so.EnumerateObject())
                {
                    var s = p.Value;
                    stats[p.Name] = new HStat(s.N("avg") ?? 0, s.N("min") ?? 0, s.N("max") ?? 0, s.N("p1") ?? 0, s.N("p5") ?? 0, s.N("p50") ?? 0, s.N("p95") ?? 0, s.N("p99") ?? 0, (int)(s.N("n") ?? 0));
                }
            return new LiveHistoryData
            {
                From = DateTimeOffset.FromUnixTimeSeconds((long)(r.N("from") ?? 0)).LocalDateTime, Step = (int)(r.N("step") ?? 1), Seconds = (int)(r.N("seconds") ?? 0),
                T = r.A("t").Select(v => v.GetDouble()).ToArray(), Avg = Cols(r.O("avg")), Max = Cols(r.O("max")), Stats = stats,
                Counts = r.O("counts") is { ValueKind: JsonValueKind.Object } co ? co.EnumerateObject().ToDictionary(p => p.Name, p => Codes(p.Value)) : [],
                Info = r.O("info") is { ValueKind: JsonValueKind.Object } io ? io.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => p.Name, p => p.Value.GetDouble()) : [],
                Procs = r.A("procs").Select(p => new ProcUse(p.S("name") ?? "?", p.N("avg") ?? 0, p.N("max") ?? 0, (int)(p.N("seconds") ?? 0),
                    p.N("ram") ?? 0, p.N("ramMax") ?? 0, p.N("commit") ?? 0, p.N("read") ?? 0, p.N("write") ?? 0)).ToList(),
                Notes = r.O("notes") is { ValueKind: JsonValueKind.Object } no ? no.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!) : [],
            };
        }
        catch { return null; }
    }

    private static Dictionary<string, int> Ints(JsonElement o) => o.ValueKind != JsonValueKind.Object ? [] :
        o.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => p.Name, p => (int)p.Value.GetDouble());

    /// <summary>{"1": 30, "2": 5} → code → seconds.</summary>
    private static Dictionary<int, int> Codes(JsonElement o) => o.ValueKind != JsonValueKind.Object ? [] :
        o.EnumerateObject().Where(p => int.TryParse(p.Name, out _) && p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => int.Parse(p.Name), p => (int)p.Value.GetDouble());

    /// <summary>Who held the frames back and the hardware's limits over the last <paramref name="days"/> of games (one or
    /// all), or null without the agent.</summary>
    public static async Task<HwLimitsData?> HwLimits(int days, string? exe)
    {
        if (Synthetic.On) return null;
        try
        {
            using var resp = await Http.GetAsync($"api/hw/limits?days={days}" + (exe is null ? "" : $"&exe={Uri.EscapeDataString(exe)}"));
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            return new HwLimitsData
            {
                Bound = Codes(r.O("bound")), GpuLimit = Codes(r.O("gpuLimit")),
                ByGame = r.O("byGame") is { ValueKind: JsonValueKind.Object } bg ? bg.EnumerateObject().ToDictionary(p => p.Name.ToLowerInvariant(), p => Codes(p.Value)) : [],
                CpuSeconds = (int)(r.N("cpuSeconds") ?? 0), DpcSeconds = (int)(r.N("dpcSeconds") ?? 0),
                Cpu = Ints(r.O("cpu")),
                Figures = r.O("figures") is { ValueKind: JsonValueKind.Object } f ? f.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => p.Name, p => p.Value.GetDouble()) : [],
                Since = r.N("since") is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime : null,
                Procs = r.A("procs").Select(p => (p.S("name") ?? "?", p.N("normal") ?? 0, p.N("atStutters") ?? 0, (int)(p.N("flagged") ?? 0), (int)(p.N("sessions") ?? 0))).ToList(),
                MemSeconds = (int)(r.N("memSeconds") ?? 0), FaultSeconds = (int)(r.N("faultSeconds") ?? 0), DiskSeconds = (int)(r.N("diskSeconds") ?? 0),
                Mem = Ints(r.O("mem")), Disk = Ints(r.O("disk")),
                MemSince = r.N("memSince") is { } ms2 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms2).LocalDateTime : null,
                RamTotal = r.O("ram").N("total"), CommitLimit = r.O("ram").N("commitLimit"), CommitPeak = r.O("ram").N("commitPeak"), Compressed = r.O("ram").N("compressed"),
                PageFiles = r.O("ram").A("pageFiles").Select(f => new PageFile(f.S("path") ?? "", f.N("size") ?? 0, f.N("used") ?? 0, f.N("peak") ?? 0)).ToList(),
                PageFileMode = r.O("ram").S("pageFileMode"),
                DiskName = r.O("diskNow").S("name"), DiskKind = r.O("diskNow").S("kind"), DiskLetters = r.O("diskNow").S("letters"),
                DiskFree = r.O("diskNow").N("free"), DiskTotal = r.O("diskNow").N("total"), DiskTemp = r.O("diskNow").N("temp"), DiskTempWarn = r.O("diskNow").N("tempWarn"),
                DiskLife = r.O("diskNow").N("life"), DiskWritten = r.O("diskNow").N("written"), DiskHours = r.O("diskNow").N("hours"),
            };
        }
        catch { return null; }
    }

    public static async Task<BoxData?> Box(long session, long ev)
    {
        if (Synthetic.On) return Synthetic.Box(session, ev);
        try
        {
            using var resp = await Http.GetAsync($"api/sessions/{session}/events/{ev}/box");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            var frames = new List<BoxFrame>();
            foreach (var f in r.O("frames").EnumerateArray())
            {
                double At(int i) { var x = f[i]; return x.ValueKind == JsonValueKind.Number ? x.GetDouble() : double.NaN; }
                frames.Add(new BoxFrame(At(0), At(1), At(2), At(3), At(4), (int)(f[6].ValueKind == JsonValueKind.Number ? f[6].GetDouble() : 0)));
            }
            var lane = r.O("lane");
            return new BoxData(frames, lane.N("fromMs") ?? -2000, lane.N("slotMs") ?? 10, lane.Nums("v").Select(x => x ?? 0).ToArray());
        }
        catch { return null; }
    }

    /// <summary>Every stutter of every session (for the CSV export).</summary>
    public static async Task<List<(long Session, double T, double Ms, string Cause, string Detail)>> AllEvents()
    {
        if (Synthetic.On) return [.. Sessions.Take(3).SelectMany(s => Enumerable.Range(0, 5).Select(i => (s.Id, i * 60.0, 30.0 + i, "Pico de CPU", "el juego tardó en preparar el frame")))];
        using var doc = JsonDocument.Parse(await Http.GetStringAsync("api/export/events"));
        return [.. doc.RootElement.EnumerateArray().Select(e => ((long)(e.N("s") ?? 0), e.N("t") ?? 0, e.N("ms") ?? 0, e.S("cause") ?? "", e.S("detail") ?? ""))];
    }

    /// <summary>The clips saved during the session (from the Videos folder).</summary>
    public static async Task<List<ClipRow>> Clips(long session)
    {
        if (Synthetic.On) return Synthetic.Clips(Sessions.First(x => x.Id == session));
        try
        {
            using var resp = await Http.GetAsync($"api/sessions/{session}/clips");
            if (!resp.IsSuccessStatusCode) return [];
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray().Select(c => new ClipRow(c.N("end") ?? 0, c.N("seconds"), c.S("name") ?? "", c.S("path") ?? "")).ToList();
        }
        catch { return []; }
    }

    /// <summary>The session's matches (empty when it was one stretch of play).</summary>
    public static async Task<List<MatchRow>> Matches(long session)
    {
        if (Synthetic.On) return Synthetic.Matches(Sessions.First(x => x.Id == session));
        try
        {
            using var resp = await Http.GetAsync($"api/sessions/{session}/matches");
            if (!resp.IsSuccessStatusCode) return [];
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray().Select(m => new MatchRow((int)(m.N("n") ?? 0), m.N("from") ?? 0, m.N("to") ?? 0, m.N("minutes") ?? 0,
                m.N("fps"), m.N("low1"), (int)(m.N("stutters") ?? 0), m.N("perMinute") ?? 0)).ToList();
        }
        catch { return []; }
    }

    public static async Task<CausesData?> Causes(long session)
    {
        if (Synthetic.On) return Synthetic.Causes(Sessions.First(x => x.Id == session));
        try
        {
            using var resp = await Http.GetAsync($"api/sessions/{session}/causes");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            var drivers = r.A("drivers").Select(d => (d.S("name") ?? "?", (long)(d.N("count") ?? 0), d.N("totalMs") ?? 0, d.N("maxMs") ?? 0, (long)(d.N("over1") ?? 0))).ToList();
            var procs = r.A("procs").Select(p => (p.S("name") ?? "?", p.N("normal") ?? 0, p.N("atStutters") ?? 0, (int)(p.N("flagged") ?? 0))).ToList();
            var pr = r.O("precise");
            if (drivers.Count == 0 && procs.Count == 0 && r.N("composed") is null) return null; // recorded before the analysis existed
            var covers = r.A("covers").Select(c => new CoverEvent(c.N("t") ?? 0, (int)(c.N("mode") ?? 0), c.B("fills"),
                c.A("above").Select(w => new CoverWin(w.S("exe") ?? "?", w.S("class") ?? "", w.B("topmost"), w.N("cover") ?? 0, w.B("new"))).ToList())).ToList();
            var gpu = r.A("procs").Where(p => p.N("gpuNormal") is not null).Select(p => (p.S("name") ?? "?", p.N("gpuNormal") ?? 0, p.N("gpuAt") ?? 0)).ToList();
            return new CausesData(drivers, procs, r.N("composed"), r.N("sensorDuty"), r.N("seconds") ?? 0, (int)(pr.N("stutters") ?? 0), (int)(pr.N("duringSensors") ?? 0), covers) { Gpu = gpu };
        }
        catch { return null; }
    }

    public static async Task<PeriodCauses?> CausesFor(int days, string? exe)
    {
        if (Synthetic.On) return Synthetic.CausesFor(days, exe);
        try
        {
            using var resp = await Http.GetAsync($"api/causes?days={days}" + (exe is null ? "" : $"&exe={Uri.EscapeDataString(exe)}"));
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            return new PeriodCauses(r.A("causes").Select(c => (c.S("cause") ?? "", (int)(c.N("n") ?? 0))).ToList(), (int)(r.N("older") ?? 0),
                r.A("drivers").Select(d => (d.S("name") ?? "?", d.N("msPerMin") ?? 0, d.N("maxMs") ?? 0)).ToList()) { Minutes = r.N("minutes") };
        }
        catch { return null; }
    }

    public static async Task<ExperimentData?> Experiment()
    {
        if (Synthetic.On) return Synthetic.Experiment();
        try
        {
            using var resp = await Http.GetAsync("api/experiment");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            var games = r.A("games").Select(g => (g.S("exe") ?? "", g.S("name") ?? "",
                g.A("conditions").Select(c => ((int)(c.N("cond") ?? 0), c.N("minutes") ?? 0, (int)(c.N("stutters") ?? 0))).ToList())).ToList();
            return new ExperimentData(r.B("on"), r.N("condition") is { } c ? (int)c : null, (int)(r.N("secondsLeft") ?? 0), games);
        }
        catch { return null; }
    }

    /// <summary>Saves your note on a session (empty: removes it); true if the agent kept it.</summary>
    public static async Task<bool> SaveNote(SessionRow s, string text)
    {
        if (Synthetic.On) { s.Note = text.Trim().Length > 0 ? text.Trim() : null; Changes = FindChanges(Sessions); return true; }
        try
        {
            var body = JsonSerializer.Serialize(new { text });
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"api/sessions/{s.Id}/note") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            msg.Headers.Add("X-Pulso", "1");
            using var resp = await Http.SendAsync(msg);
            if (!resp.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            s.Note = doc.RootElement.S("note");
            Changes = [.. FindChanges(Sessions), .. Changes.Where(c => c.Kind == "settings")];
            return true;
        }
        catch { return false; }
    }

    /// <summary>«Tus datos»: the database's size, its sessions and those older than <paramref name="months"/> that still
    /// keep their detail (how many, about how many bytes).</summary>
    public sealed record DataInfo(long Bytes, int Sessions, DateTime? Oldest, int Old, long OldBytes);
    public static async Task<DataInfo?> Data(int months)
    {
        if (Synthetic.On) return new DataInfo(412_000_000, Sessions.Count, Sessions.FirstOrDefault()?.Start, 23, 180_000_000);
        try
        {
            using var resp = await Http.GetAsync($"api/data?months={months}");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            return new DataInfo((long)(r.N("bytes") ?? 0), (int)(r.N("sessions") ?? 0),
                r.N("oldestMs") is { } o ? DateTimeOffset.FromUnixTimeMilliseconds((long)o).LocalDateTime : null, (int)(r.N("old") ?? 0), (long)(r.N("oldBytes") ?? 0));
        }
        catch { return null; }
    }

    /// <summary>A copy of the database, saved in Documents\Pulso\Copias. Null and why when it could not.</summary>
    public static async Task<(string? File, string? Error)> CopyData()
    {
        if (Synthetic.On) return (null, "En la demostración no hay base de datos que copiar.");
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pulso", "Copias");
            System.IO.Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"pulso-{DateTime.Now:yyyy-MM-dd-HHmm}.db");
            using var msg = new HttpRequestMessage(HttpMethod.Post, "api/data/copy");
            msg.Headers.Add("X-Pulso", "1");
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var resp = await Slow.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.Conflict) return (null, "Ahora se está grabando una partida: prueba cuando acabe.");
            if (!resp.IsSuccessStatusCode) return (null, "El agente no ha podido hacer la copia.");
            var part = file + ".part";
            await using (var fs = System.IO.File.Create(part))
                await (await resp.Content.ReadAsStreamAsync(cts.Token)).CopyToAsync(fs, cts.Token);
            System.IO.File.Move(part, file, true);
            return (file, null);
        }
        catch (Exception e) { return (null, $"No se ha podido copiar: {e.Message}"); }
    }

    /// <summary>Removes the detail of the sessions older than <paramref name="months"/>: (sessions, bytes freed), or the error.</summary>
    public static async Task<(int Sessions, long Freed, string? Error)> TrimData(int months)
    {
        if (Synthetic.On) return (0, 0, "En la demostración no se borra nada.");
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"api/data/trim?months={months}");
            msg.Headers.Add("X-Pulso", "1");
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var resp = await Slow.SendAsync(msg, cts.Token);
            if (resp.StatusCode == System.Net.HttpStatusCode.Conflict) return (0, 0, "Ahora se está grabando una partida: prueba cuando acabe.");
            if (!resp.IsSuccessStatusCode) return (0, 0, "El agente no ha podido hacerlo.");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            await Load();
            return ((int)(doc.RootElement.N("sessions") ?? 0), (long)(doc.RootElement.N("freed") ?? 0), null);
        }
        catch (Exception e) { return (0, 0, $"No se ha podido: {e.Message}"); }
    }

    /// <summary>For the long ones (a copy of the database, compacting it): no timeout of its own, each call brings one.</summary>
    private static readonly HttpClient Slow = new(AgentPipe.Handler, disposeHandler: false) { BaseAddress = AgentPipe.Base, Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>What went wrong on the PC (Windows' event logs, read by the agent): the last N days, or one session's.
    /// Null if the agent does not answer (or is older than this).</summary>
    public static async Task<List<PcEvent>?> PcEvents(int days = 30, long? session = null)
    {
        if (Synthetic.On) return Synthetic.PcEvents(session);
        try
        {
            using var resp = await Http.GetAsync($"api/pc-events?days={days}" + (session is { } id ? $"&session={id}" : ""));
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            return doc.RootElement.EnumerateArray().Select(e => new PcEvent(
                DateTimeOffset.FromUnixTimeSeconds((long)(e.N("t") ?? 0)).LocalDateTime, e.S("kind") ?? "", e.S("detail"), e.S("exe")?.ToLowerInvariant(),
                e.N("session") is { } sid ? (long)sid : null, e.S("driver"))).ToList();
        }
        catch { return null; }
    }

    public static async Task<bool> SetExperiment(bool on)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, "api/experiment") { Content = new StringContent(on ? "{\"on\":true}" : "{\"on\":false}", System.Text.Encoding.UTF8, "application/json") };
            msg.Headers.Add("X-Pulso", "1");
            using var resp = await Http.SendAsync(msg);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public static string Initials(string name)
    {
        var words = new string(name.Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var s = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}" : (words.FirstOrDefault() ?? "?")[..Math.Min(2, (words.FirstOrDefault() ?? "?").Length)];
        return s.ToUpperInvariant();
    }

    // ------------------------------------------------------------------ summaries (history.ts)
    public sealed record GameShare(GameInfo Game, double Minutes, int Count, double Share);
    public sealed class Summary
    {
        public int Days; public DateTime From;
        public string? Game;                // the game the page is filtered to, or null for all
        public List<SessionRow> Sessions = [];
        public double Total; public double? PrevTotal; public int? PrevCount; public double Avg;
        public List<GameShare> PerGame = [];
        public double[,] DayHour = new double[7, 24]; // Monday = 0
        public SessionRow? Longest;
    }

    /// <summary>The last <paramref name="days"/> days, of one game or of all.</summary>
    public static Summary Summarize(int days, string? game = null)
    {
        var from = Today.AddDays(-(days - 1));
        var prevFrom = from.AddDays(-days);
        var mine = game is null ? Sessions : Sessions.Where(s => s.Game == game).ToList();
        var sessions = mine.Where(s => s.Start >= from).ToList();
        var prevAvailable = prevFrom >= Today.AddDays(-(DaysOfHistory - 1));
        var prev = mine.Where(s => s.Start >= prevFrom && s.Start < from).ToList();
        var sum = new Summary
        {
            Days = days, From = from, Game = game, Sessions = sessions, Total = sessions.Sum(s => s.Minutes),
            PrevTotal = prevAvailable ? prev.Sum(s => s.Minutes) : null, PrevCount = prevAvailable ? prev.Count : null,
        };
        sum.Avg = sessions.Count > 0 ? sum.Total / sessions.Count : 0;
        // the share of each game is of all the play in the period, also when the page shows one
        var all = Sessions.Where(s => s.Start >= from).ToList();
        var allTotal = all.Sum(s => s.Minutes);
        sum.PerGame = all.GroupBy(s => s.Game)
            .Select(g => new GameShare(Game(g.Key), g.Sum(s => s.Minutes), g.Count(), allTotal > 0 ? g.Sum(s => s.Minutes) / allTotal : 0))
            .OrderByDescending(g => g.Minutes).ToList();
        foreach (var s in sessions)
        {
            var t = s.Start; var left = s.Minutes;
            while (left > 0.001)
            {
                var chunk = Math.Min(left, 60 - t.Minute - t.Second / 60.0);
                sum.DayHour[((int)t.DayOfWeek + 6) % 7, t.Hour] += chunk;
                left -= chunk; t = t.AddMinutes(chunk);
            }
        }
        sum.Longest = sessions.MaxBy(s => s.Minutes);
        return sum;
    }

    /// <summary>Minutes played each day (of one game or all), for the last six months.</summary>
    public static Dictionary<DateTime, double> DayMinutes(string? game)
    {
        if (game is null) return MinutesByDay;
        var m = new Dictionary<DateTime, double>();
        foreach (var s in Sessions) if (s.Game == game) m[s.Day] = m.GetValueOrDefault(s.Day) + s.Minutes;
        return m;
    }

    /// <summary>Consecutive days with play, ending today (or yesterday if nothing yet today).</summary>
    public static int Streak(string? game = null)
    {
        var days = DayMinutes(game);
        var n = 0;
        for (var i = days.GetValueOrDefault(Today) > 0 ? 0 : 1; i < DaysOfHistory; i++)
        {
            if (days.GetValueOrDefault(Today.AddDays(-i)) > 0) n++; else break;
        }
        return n;
    }

    /// <summary>The longest run of consecutive days with play in the history.</summary>
    public static int BestStreak(string? game = null)
    {
        var days = DayMinutes(game);
        int best = 0, run = 0;
        for (var i = DaysOfHistory - 1; i >= 0; i--)
        {
            if (days.GetValueOrDefault(Today.AddDays(-i)) > 0) best = Math.Max(best, ++run); else run = 0;
        }
        return best;
    }

    /// <summary>Something that changed between two sessions: the driver, the RAM's speed, Windows, or one game's version
    /// (Game set). Day is the first session with the new value.</summary>
    public sealed record Change(DateTime Day, string Kind, string? Game, string From, string To)
    {
        public string Label => Kind switch
        {
            "driver" => "Driver nuevo",
            "ram" => $"RAM a {To}",
            "windows" => "Windows actualizado",
            "settings" => "Ajustes cambiados",
            "note" => To.Length > 22 ? $"«{To[..21].TrimEnd()}…»" : $"«{To}»",
            _ => "Juego actualizado",
        };
        public string Long => Kind switch
        {
            "driver" => $"el driver {To}",
            "ram" => $"poner la RAM a {To} MT/s",
            "windows" => $"la actualización de Windows ({To})",
            "settings" => $"cambiar los ajustes gráficos ({To})",
            "note" => $"tu nota «{To}»",
            _ => $"la versión {To} del juego",
        };
    }

    public static List<Change> Changes { get; private set; } = [];

    private static async Task<List<Change>> LoadSettingsChanges()
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync("api/settings-changes"));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            return doc.RootElement.EnumerateArray().Select(c =>
            {
                var diffs = c.A("changes").Select(d => (Key: d.S("key") ?? "", From: d.S("from"), To: d.S("to"))).ToList();
                var day = DateTimeOffset.FromUnixTimeMilliseconds((long)(c.N("start") ?? 0)).LocalDateTime.Date;
                return new Change(day, "settings", c.S("exe") ?? "", "", SettingsText(diffs));
            }).ToList();
        }
        catch { return []; }
    }

    /// <summary>"sombras 3→1, bloom true→false" from the changed keys (their last part, without the usual prefixes).</summary>
    public static string SettingsText(List<(string Key, string? From, string? To)> diffs)
    {
        static string Name(string k)
        {
            var n = k;
            foreach (var p in new[] { "setting.", "sg.", "r_citadel_", "r_" }) if (n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) n = n[p.Length..];
            var dot = n.LastIndexOf('.');
            return (dot >= 0 ? n[(dot + 1)..] : n).Replace('_', ' ');
        }
        var shown = diffs.Take(3).Select(d => $"{Name(d.Key)} {d.From ?? "—"}→{d.To ?? "—"}");
        return string.Join(", ", shown) + (diffs.Count > 3 ? $" y {diffs.Count - 3} más" : "");
    }

    private static List<Change> FindChanges(List<SessionRow> rows)
    {
        var list = new List<Change>();
        void Track(string kind, Func<SessionRow, string?> of, IEnumerable<SessionRow> rs, string? game = null)
        {
            string? prev = null;
            foreach (var s in rs)
            {
                if (of(s) is not { } v) continue;
                if (prev is not null && v != prev) list.Add(new Change(s.Day, kind, game, prev, v));
                prev = v;
            }
        }
        Track("driver", s => s.Driver, rows);
        Track("ram", s => s.RamSpeed?.ToString(), rows);
        Track("windows", s => s.OsBuild, rows);
        foreach (var g in rows.GroupBy(s => s.Game)) Track("game", s => s.GameVersion, g, g.Key);
        // your notes, on the day of their session, for that game
        foreach (var s in rows) if (s.Note is { Length: > 0 } n) list.Add(new Change(s.Day, "note", s.Game, "", n));
        return list;
    }

    /// <summary>The changes to mark for one game (or for all of them): the PC's, and that game's own updates.</summary>
    public static List<Change> ChangesFor(string? game) => Changes.Where(c => c.Game is null || c.Game == game).ToList();

    /// <summary>
    /// One game's average before and after a change (3 sessions or more on each side), and whether the difference is
    /// real: only the sessions between the change before it and the one after it count (up to 15 on each side, the
    /// nearest), so two changes are not mixed up, and the difference gets its 95 % interval (Welch). If the interval
    /// does not cross zero, it is real; if it does, it fits within how much the sessions vary anyway.
    /// </summary>
    public static DriverChange? EffectSince(string game, bool low, DateTime day)
    {
        var marks = ChangesFor(game).Where(c => c.Kind != "note").Select(c => c.Day).Distinct().ToList();
        var prev = marks.Where(d => d < day).DefaultIfEmpty(DateTime.MinValue).Max();
        var next = marks.Where(d => d > day).DefaultIfEmpty(DateTime.MaxValue).Min();
        double V(SessionRow s) => (low ? s.Low : s.Fps) ?? 0;
        var rows = Sessions.Where(s => s.Game == game && (low ? s.Low : s.Fps) is not null).ToList();
        var before = rows.Where(s => s.Start >= prev && s.Start < day).OrderByDescending(s => s.Start).Take(15).Select(V).ToList();
        var after = rows.Where(s => s.Start >= day && s.Start < next).OrderBy(s => s.Start).Take(15).Select(V).ToList();
        if (before.Count < 3 || after.Count < 3) return null;
        double b = before.Average(), a = after.Average();
        var ci = Stats.DiffInterval(before, after);
        return new DriverChange(Math.Round(b), Math.Round(a), (a - b) / b)
        {
            Lo = ci is { } c ? c.Lo / b : null, Hi = ci is { } c2 ? c2.Hi / b : null, NBefore = before.Count, NAfter = after.Count,
        };
    }

    /// <summary>A before/after: the averages and the change; with its 95 % interval (as a fraction of before), whether
    /// it is <see cref="Real"/>.</summary>
    public sealed record DriverChange(double Before, double After, double Change)
    {
        public double? Lo { get; init; }
        public double? Hi { get; init; }
        public int NBefore { get; init; }
        public int NAfter { get; init; }
        /// <summary>True: the interval does not cross zero; false: it fits in how much sessions vary; null: not known.</summary>
        public bool? Real => Lo is { } l && Hi is { } h ? l > 0 || h < 0 : null;
    }
    public static DriverChange? DriverEffect(string game, bool low)
    {
        if (DriverDay is not { } day) return null;
        var rows = Sessions.Where(s => s.Game == game && (low ? s.Low : s.Fps) is not null).ToList();
        var before = rows.Where(s => s.Start < day).ToList();
        var after = rows.Where(s => s.Start >= day).ToList();
        if (before.Count < 3 || after.Count < 3) return null;
        double b = Math.Round(before.Average(s => (low ? s.Low : s.Fps) ?? 0)), a = Math.Round(after.Average(s => (low ? s.Low : s.Fps) ?? 0));
        return new DriverChange(b, a, (a - b) / b);
    }

    public sealed record Averages(int Count, double? Fps, double? Low, double? Low01, double? GpuMax, double? CpuMax, double? Ping, double StuttersPerHour);
    /// <summary>This game's averages over every other session.</summary>
    public static Averages? GameAverages(string game, long excludeId)
    {
        var rows = Sessions.Where(s => s.Game == game && s.Id != excludeId).ToList();
        if (rows.Count == 0) return null;
        static double? Mean(IEnumerable<double?> xs) { var v = xs.Where(x => x is not null).Select(x => x!.Value).ToList(); return v.Count > 0 ? v.Average() : null; }
        var minutes = rows.Sum(s => s.Minutes);
        return new Averages(rows.Count, Mean(rows.Select(s => s.Fps)), Mean(rows.Select(s => s.Low)), Mean(rows.Select(s => s.Low01)),
            Mean(rows.Select(s => s.GpuMax)), Mean(rows.Select(s => s.CpuMax)), Mean(rows.Select(s => s.Ping)),
            minutes > 0 ? rows.Sum(s => s.Stutters) / (minutes / 60) : 0);
    }
}

/// <summary>Dates and times as the dashboard writes them (lib/format.ts).</summary>
public static class Fmt
{
    public static readonly string[] Months = ["ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sept", "oct", "nov", "dic"];
    public static readonly string[] Weekdays = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
    public static readonly string[] WeekLong = ["lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"]; // Monday first
    public static string IsoDate(DateTime d) => d.ToString("yyyy-MM-dd");
    public static string Clock(DateTime d) => d.ToString("HH:mm");
    public static string ShortDate(DateTime d) => $"{d.Day} {Months[d.Month - 1]}";
    public static string LongDate(DateTime d) => $"{Weekdays[(int)d.DayOfWeek]} {d.Day} {Months[d.Month - 1]} {d.Year}";
    public static string Mmss(double seconds)
    {
        var s = Math.Max(0, (int)Math.Round(seconds));
        int h = s / 3600, m = s % 3600 / 60, r = s % 60;
        return h > 0 ? $"{h}:{m:00}:{r:00}" : $"{m}:{r:00}";
    }
    public static string Plural(int n, string one, string many) => n == 1 ? one : many;
}

/// <summary>
/// Moments marked with the hotkey during a game. Kept by the widget itself, per user, in %LOCALAPPDATA%\Pulso\marks.json
/// (the agent stays read-only for the widget): each mark is a point in time, matched to a session by its start and end.
/// </summary>
public static class Marks
{
    public sealed record Mark(long At, string? Game);
    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso", "marks.json");
    private static List<Mark>? _all;

    public static List<Mark> All
    {
        get
        {
            if (_all is not null) return _all;
            _all = [];
            if (Synthetic.On) return _all = Synthetic.Marks();
            try
            {
                var fi = new FileInfo(File);
                if (fi.Exists && fi.Length < 1 << 20 && !fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    _all = JsonSerializer.Deserialize<List<Mark>>(System.IO.File.ReadAllText(File)) ?? [];
            }
            catch { _all = []; }
            return _all;
        }
    }

    public static void Add(DateTime at, string? game)
    {
        All.Add(new Mark(new DateTimeOffset(at).ToUnixTimeMilliseconds(), game));
        if (Program.Demo) return;
        // Never write to a user folder while elevated (the widget runs as the normal user).
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(All.TakeLast(5000)));
        }
        catch { /* not important */ }
    }

    /// <summary>The session's marks, as seconds from its start.</summary>
    public static List<double> For(SessionRow s)
    {
        long a = new DateTimeOffset(s.Start).ToUnixTimeMilliseconds(), b = new DateTimeOffset(s.End).ToUnixTimeMilliseconds() + 15_000;
        return All.Where(m => m.At >= a && m.At <= b).Select(m => (m.At - a) / 1000.0).OrderBy(x => x).ToList();
    }
}
