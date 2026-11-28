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

/// <summary>What drivers and other programs did over a session (/api/sessions/{id}/causes).</summary>
public sealed record CausesData(List<(string Name, long Count, double TotalMs, double MaxMs, long Over1)> Drivers,
                                List<(string Name, double Normal, double AtStutters, int Flagged)> Procs,
                                double? Composed, double? SensorDuty, double Seconds, int Precise, int DuringSensors);

/// <summary>The causes of the stutters analysed in a period, the older ones (not analysed), and the drivers' totals.</summary>
public sealed record PeriodCauses(List<(string Cause, int N)> Causes, int Older, List<(string Name, double MsPerMin, double MaxMs)> Drivers);

/// <summary>The experiment: whether it runs, the block now, and per game the minutes and stutters of each condition.</summary>
public sealed record ExperimentData(bool On, int? Condition, int SecondsLeft, List<(string Exe, string Name, List<(int Cond, double Minutes, int Stutters)> Conds)> Games);

/// <summary>A session's samples in 10-second steps (/api/sessions/{id}/series).</summary>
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
    public double?[] HardFaults { get; init; } = [];
    public double?[] Ccd0 { get; init; } = [];
    public double?[] Ccd1 { get; init; } = [];
    public double?[] OtherParked { get; init; } = [];
    public double?[] GameCcd { get; init; } = [];
    public List<StutterEvent> Events { get; init; } = [];
    public int N => T.Length;
    public double Total => T.Length == 0 ? 0 : T[^1];
    public int IndexAt(double seconds) => N == 0 ? 0 : Math.Clamp((int)Math.Round(seconds / Step), 0, N - 1);
}

/// <summary>A game as the history knows it: its name, initials and its colour (by order of first appearance, as on the dashboard).</summary>
public sealed record GameInfo(string Id, string Name, string Short, Color Color, bool HasIcon = false);

/// <summary>The play history, read from the agent (only GETs: the widget never writes to it), and what the analysis
/// page works out from it. Mirrors web/src/data/history.ts.</summary>
public static class History
{
    private static readonly HttpClient Http = new() { BaseAddress = new Uri("http://127.0.0.1:7461/"), Timeout = TimeSpan.FromSeconds(8) };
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
                    HardFaults = Col("hardFaults"), Ccd0 = Col("ccd0"), Ccd1 = Col("ccd1"), OtherParked = Col("otherParked"), GameCcd = Col("gameCcd"), Events = events,
                };
            }
            if (d is null || d.N == 0) return null;
            SeriesCache[s.Id] = d;
            return d;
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
            return new CausesData(drivers, procs, r.N("composed"), r.N("sensorDuty"), r.N("seconds") ?? 0, (int)(pr.N("stutters") ?? 0), (int)(pr.N("duringSensors") ?? 0));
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
                r.A("drivers").Select(d => (d.S("name") ?? "?", d.N("msPerMin") ?? 0, d.N("maxMs") ?? 0)).ToList());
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

    public sealed record DriverChange(double Before, double After, double Change);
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
