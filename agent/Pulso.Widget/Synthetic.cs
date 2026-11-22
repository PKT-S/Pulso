namespace Pulso.Widget;

/// <summary>Test aid (PULSO_WIDGET_DEMO_HISTORY=1, with a demo): six months of made-up sessions and their samples, so the
/// analysis pages can be looked at full. Never used otherwise.</summary>
public static class Synthetic
{
    public static bool On { get; } = Program.Demo && Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_HISTORY") == "1";

    private static readonly (string Exe, string Name, double Fps, double Low, double Ping, double Gpu, double Cpu, double Ram, double Weight)[] G =
    [
        ("deadlock.exe", "deadlock", 215, 84, 19, 68, 71, 5.4, 0.45),
        ("cs2.exe", "Counter-Strike 2", 380, 160, 24, 61, 66, 3.1, 0.25),
        ("cyberpunk2077.exe", "Cyberpunk 2077", 118, 82, double.NaN, 74, 69, 9.4, 0.18),
        ("eldenring.exe", "ELDEN RING", 60, 54, double.NaN, 63, 60, 6.0, 0.12),
    ];

    private static List<SessionRow>? _rows;
    public static List<SessionRow> Sessions()
    {
        if (_rows is not null) return _rows;
        var r = new Random(7);
        var list = new List<SessionRow>();
        long id = 1;
        var driverDay = DateTime.Today.AddDays(-40);
        for (var d = History.DaysOfHistory - 1; d >= 0; d--)
        {
            var day = DateTime.Today.AddDays(-d);
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            if (r.NextDouble() < (weekend ? 0.25 : 0.45)) continue;
            var n = r.NextDouble() < 0.3 ? 2 : 1;
            for (var k = 0; k < n; k++)
            {
                var pick = r.NextDouble(); var gi = 0;
                for (double acc = 0; gi < G.Length - 1; gi++) { acc += G[gi].Weight; if (pick < acc) break; }
                var g = G[gi];
                var hour = weekend ? r.Next(11, 23) : r.Next(18, 23);
                var start = day.AddHours(hour + k * 2.5).AddMinutes(r.Next(0, 60));
                if (start > DateTime.Now) continue;
                var minutes = Math.Round(Math.Clamp(20 + r.NextDouble() * 150, 5, 240), 1);
                var boost = day >= driverDay ? 1.06 : 1.0;
                double J(double v, double s) => v * (1 + (r.NextDouble() - 0.5) * s);
                list.Add(new SessionRow
                {
                    Id = id++, Game = g.Exe, Name = g.Name, Start = start, Minutes = minutes,
                    Fps = Math.Round(J(g.Fps, 0.08), 1), Low = Math.Round(J(g.Low * boost, 0.12), 1), Low01 = Math.Round(J(g.Low * 0.45, 0.2), 1),
                    GpuMax = Math.Round(J(g.Gpu, 0.08)), CpuMax = Math.Round(J(g.Cpu, 0.08), 1), Ping = double.IsNaN(g.Ping) ? null : Math.Round(J(g.Ping, 0.3), 1),
                    Stutters = (int)Math.Round(minutes * J(gi == 0 ? 2.2 : 0.4, 0.6)), Driver = day >= driverDay ? "621.24" : "616.10",
                    GameRamMax = Math.Round(J(g.Ram, 0.1), 2), RamMax = Math.Round(J(g.Ram + 13, 0.06), 1),
                });
            }
        }
        return _rows = list;
    }

    public static SeriesData Series(SessionRow s)
    {
        var r = new Random((int)s.Id * 31 + 5);
        const int step = 10;
        var n = Math.Max(6, (int)Math.Round(s.Minutes * 60 / step));
        var t = Enumerable.Range(0, n).Select(i => (double)i * step).ToArray();
        var avg = s.Fps ?? 100;
        var scene = r.NextDouble() * Math.PI * 2;
        var fps = t.Select(sec => (double?)Math.Round(avg * (1 + 0.07 * Math.Sin(sec / 420 + scene) + 0.03 * Math.Sin(sec / 57)) * (1 + (r.NextDouble() - 0.5) * 0.04), 1)).ToArray();
        var events = new List<StutterEvent>();
        string[] procs = ["chrome.exe", "Spotify.exe", "Discord.exe", "dwm.exe"];
        for (var k = 0; k < s.Stutters; k++)
        {
            var i = r.Next(2, n - 1);
            var ms = Math.Round(26 + Math.Pow(r.NextDouble(), 2.5) * 70);
            var who = r.NextDouble() < 0.6 ? $" ({procs[r.Next(procs.Length)]} usaba {r.Next(25, 55)} % de un núcleo)" : "";
            var ping = s.Ping is not null && r.NextDouble() < 0.08;
            events.Add(new StutterEvent(i, i * step + r.NextDouble() * step, ms, ping ? "Pico de ping" : "Pico de CPU",
                ping ? $"el ping subió a {r.Next(90, 170)} ms" : $"el juego tardó {Palette.Num(ms - 0.4, 1)} ms en preparar el frame{who}"));
        }
        events.Sort((a, b) => a.T.CompareTo(b.T));
        double?[] Warm(double start, double max) => t.Select(sec => (double?)Math.Round(start + (max - start) * (1 - Math.Exp(-sec / 360)) + (r.NextDouble() - 0.5) * 1.2, 1)).ToArray();
        var gameBase = s.GameRamMax ?? 5;
        var gameRam = t.Select(sec => (double?)Math.Round(gameBase * (0.55 + 0.45 * (1 - Math.Exp(-sec / 240))) - 0.1 + (r.NextDouble() - 0.5) * 0.05, 2)).ToArray();
        return new SeriesData
        {
            Step = step, T = t, Fps = fps, Gpu = Warm(44, s.GpuMax ?? 60), Cpu = Warm(52, s.CpuMax ?? 70),
            Ping = t.Select(_ => s.Ping is { } p ? (double?)Math.Round(Math.Max(5, p + (r.NextDouble() - 0.5) * 4), 1) : null).ToArray(),
            GameRam = gameRam, Ram = gameRam.Select(v => (double?)Math.Round((v ?? 0) + 11.2 + (r.NextDouble() - 0.5) * 0.2, 1)).ToArray(),
            HardFaults = t.Select(sec => (double?)(sec < 60 ? r.Next(200, 900) : r.NextDouble() < 0.02 ? r.Next(300, 900) : r.Next(0, 8))).ToArray(),
            Events = events,
        };
    }

    public static List<Marks.Mark> Marks()
    {
        var last = Sessions().LastOrDefault();
        if (last is null) return [];
        var a = new DateTimeOffset(last.Start).ToUnixTimeMilliseconds();
        return [new(a + 754_000, last.Game), new(a + (long)(last.Minutes * 60_000 * 0.6), last.Game)];
    }
}
