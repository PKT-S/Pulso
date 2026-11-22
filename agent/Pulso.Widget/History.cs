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

public sealed record StutterEvent(int I, double T, double Ms, string Cause, string Detail);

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
public sealed record GameInfo(string Id, string Name, string Short, Color Color);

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
                Id = (long)(r.N("id") ?? 0), Game = (r.S("exe") ?? "?").ToLowerInvariant(), Name = r.S("name") ?? r.S("exe") ?? "?",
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
            if (!games.ContainsKey(r.Game)) games[r.Game] = new GameInfo(r.Game, r.Name, Initials(r.Name), GamePalette[games.Count % GamePalette.Length]);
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
                    return new StutterEvent(Math.Clamp((int)Math.Round(et / step), 0, Math.Max(0, t.Length - 1)), et, Math.Round(e.N("ms") ?? 0), e.S("cause") ?? "", e.S("detail") ?? "");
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
        public List<SessionRow> Sessions = [];
        public double Total; public double? PrevTotal; public double Avg;
        public List<GameShare> PerGame = [];
        public double[,] DayHour = new double[7, 24]; // Monday = 0
        public SessionRow? Longest;
    }

    public static Summary Summarize(int days)
    {
        var from = Today.AddDays(-(days - 1));
        var prevFrom = from.AddDays(-days);
        var sessions = Sessions.Where(s => s.Start >= from).ToList();
        var prevAvailable = prevFrom >= Today.AddDays(-(DaysOfHistory - 1));
        var sum = new Summary
        {
            Days = days, From = from, Sessions = sessions, Total = sessions.Sum(s => s.Minutes),
            PrevTotal = prevAvailable ? Sessions.Where(s => s.Start >= prevFrom && s.Start < from).Sum(s => s.Minutes) : null,
        };
        sum.Avg = sessions.Count > 0 ? sum.Total / sessions.Count : 0;
        sum.PerGame = sessions.GroupBy(s => s.Game)
            .Select(g => new GameShare(Game(g.Key), g.Sum(s => s.Minutes), g.Count(), sum.Total > 0 ? g.Sum(s => s.Minutes) / sum.Total : 0))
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

    /// <summary>Consecutive days with play, ending today (or yesterday if nothing yet today).</summary>
    public static int Streak()
    {
        var n = 0;
        for (var i = MinutesByDay.GetValueOrDefault(Today) > 0 ? 0 : 1; i < DaysOfHistory; i++)
        {
            if (MinutesByDay.GetValueOrDefault(Today.AddDays(-i)) > 0) n++; else break;
        }
        return n;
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
