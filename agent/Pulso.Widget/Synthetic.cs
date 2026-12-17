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
                // Discord's overlay in most Deadlock sessions; without it a little better, for «Tus pruebas»
                var discord = gi != 0 || r.NextDouble() < 0.7;
                if (!discord) boost *= 1.05;
                double J(double v, double s) => v * (1 + (r.NextDouble() - 0.5) * s);
                list.Add(new SessionRow
                {
                    Id = id++, Game = g.Exe, Name = g.Name, Start = start, Minutes = minutes,
                    Fps = Math.Round(J(g.Fps, 0.08), 1), Low = Math.Round(J(g.Low * boost, 0.12), 1), Low01 = Math.Round(J(g.Low * 0.45, 0.2), 1),
                    GpuMax = Math.Round(J(g.Gpu, 0.08)), CpuMax = Math.Round(J(g.Cpu, 0.08), 1), Ping = double.IsNaN(g.Ping) ? null : Math.Round(J(g.Ping, 0.3), 1),
                    Stutters = (int)Math.Round(minutes * J(gi == 0 ? 2.2 : 0.4, 0.6) * (discord ? 1 : 0.8)), Driver = day >= driverDay ? "621.24" : "616.10",
                    GameRamMax = Math.Round(J(g.Ram, 0.1), 2), RamMax = Math.Round(J(g.Ram + 13, 0.06), 1),
                    RamSpeed = 6000, OsBuild = day >= History.Today.AddDays(-20) ? "26100.9974" : "26100.9800", GameVersion = day >= History.Today.AddDays(-9) ? "1.2.0" : "1.1.4",
                    Overlays = gi == 0 ? (discord ? "Discord, Steam" : "Steam") : "Steam", Note = !discord && r.NextDouble() < 0.6 ? "sin Discord" : null,
                    GpuWh = Math.Round(minutes / 60 * J(g.Gpu * 4, 0.1), 1), CpuWh = day >= History.Today.AddDays(-40) ? Math.Round(minutes / 60 * J(95, 0.1), 1) : null,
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
            var kind = r.NextDouble();
            var cause = ping ? "Pico de ping" : kind < 0.12 ? "Driver" : kind < 0.2 ? "Segundo plano" : kind < 0.26 ? "Cambio de presentación" : "Pico de CPU";
            var dpc = cause == "Driver" ? 3 + r.NextDouble() * 6 : r.NextDouble() * 0.6;
            events.Add(new StutterEvent(i, i * step + r.NextDouble() * step, ms, cause,
                ping ? $"el ping subió a {r.Next(90, 170)} ms" : cause == "Driver" ? $"el driver de NVIDIA (nvlddmkm.sys) ocupó una CPU {Palette.Num(dpc, 1)} ms durante el frame"
                : cause == "Segundo plano" ? $"{procs[r.Next(procs.Length)]} usaba {r.Next(40, 90)} % de un núcleo (lo normal en esta sesión, {r.Next(3, 12)} %)"
                : cause == "Cambio de presentación" ? "Windows pasó a componer el juego: una ventana o un aviso encima, o dejó la pantalla completa"
                : $"el juego tardó {Palette.Num(ms - 0.4, 1)} ms en preparar el frame; ningún driver ni otro programa destacaba")
            {
                Id = k + 1, Precise = true, CpuBusy = Math.Round(ms * (0.82 + r.NextDouble() * 0.15), 1), CpuWait = Math.Round(ms * 0.05, 1), GpuBusy = Math.Round(3 + r.NextDouble() * 2, 1),
                DpcMs = Math.Round(dpc, 2), DpcDriver = "nvlddmkm.sys", Overlap = r.NextDouble() < 0.04 ? 1 : 0, HasBox = true,
                Mode = cause == "Cambio de presentación" || i > n * 0.8 ? 2 : 1,
            });
        }
        events.Sort((a, b) => a.T.CompareTo(b.T));
        double?[] Warm(double start, double max) => t.Select(sec => (double?)Math.Round(start + (max - start) * (1 - Math.Exp(-sec / 360)) + (r.NextDouble() - 0.5) * 1.2, 1)).ToArray();
        var gameBase = s.GameRamMax ?? 5;
        var gameRam = t.Select(sec => (double?)Math.Round(gameBase * (0.55 + 0.45 * (1 - Math.Exp(-sec / 240))) - 0.1 + (r.NextDouble() - 0.5) * 0.05, 2)).ToArray();
        // the server's and the internet's pings, and two stretches where only the server lagged
        var srv = t.Select(_ => s.Ping is { } p ? (double?)Math.Round(Math.Max(5, p + (r.NextDouble() - 0.5) * 4), 1) : null).ToArray();
        var inet = t.Select(_ => s.Ping is not null ? (double?)Math.Round(11 + r.NextDouble() * 3, 1) : null).ToArray();
        var lags = new List<ServerLagSpan>();
        if (s.Ping is { } usual && t.Length > 40)
            foreach (var at in new[] { t.Length / 3, t.Length * 3 / 4 })
            {
                var peak = Math.Round(usual + 90 + r.NextDouble() * 60);
                srv[at] = Math.Round(usual + (peak - usual) * 0.35, 1); // a 10 s average holds a few seconds of it
                lags.Add(new ServerLagSpan(t[at] + 3, t[at] + 7, peak, usual, inet[at]));
            }
        return new SeriesData
        {
            Paging = new double?[t.Length],
            Step = step, T = t, Fps = fps, Gpu = Warm(44, s.GpuMax ?? 60), Cpu = Warm(52, s.CpuMax ?? 70),
            Ping = srv, Server = srv, Internet = inet, ServerLags = lags,
            GameRam = gameRam, Ram = gameRam.Select(v => (double?)Math.Round((v ?? 0) + 11.2 + (r.NextDouble() - 0.5) * 0.2, 1)).ToArray(),
            HardFaults = t.Select(sec => (double?)(sec < 60 ? r.Next(200, 900) : r.NextDouble() < 0.02 ? r.Next(300, 900) : r.Next(0, 8))).ToArray(),
            Events = events,
        };
    }

    /// <summary>A black box around a stutter: steady frames, the long one, a short dip after; drivers mostly quiet.</summary>
    public static BoxData Box(long session, long ev)
    {
        var r = new Random((int)(session * 977 + ev));
        var frames = new List<BoxFrame>();
        double baseMs = 4.6, t = -2000;
        var stutterMs = 26 + r.NextDouble() * 50;
        var composedFrom = r.NextDouble() < 0.3 ? 400 + r.NextDouble() * 600 : double.NaN;
        while (t < -0.01) { var ms = baseMs * (1 + (r.NextDouble() - 0.5) * 0.25); frames.Add(F(t - 0, ms)); t += ms; }
        // align the stutter at 0
        var shift = -t; frames = frames.Select(f => f with { T = f.T + shift }).ToList(); t = 0;
        frames.Add(F(0, stutterMs)); t = stutterMs;
        while (t < 2000) { var ms = baseMs * (t < 120 ? 1.6 : 1) * (1 + (r.NextDouble() - 0.5) * 0.25); frames.Add(F(t, ms)); t += ms; }
        BoxFrame F(double at, double ms) => new(at, ms, ms * (0.78 + r.NextDouble() * 0.1), ms * 0.12, Math.Min(ms, 2.8 + r.NextDouble() * 0.8), !double.IsNaN(composedFrom) && at >= composedFrom ? 2 : 1);
        var lane = Enumerable.Range(0, 400).Select(i => r.NextDouble() < 0.06 ? Math.Round(r.NextDouble() * 0.6, 2) : 0.02).ToArray();
        for (var i = 198; i < 202; i++) lane[i] = Math.Round(0.3 + r.NextDouble() * (ev % 5 == 0 ? 6 : 0.8), 2);
        return new BoxData(frames, -2000, 10, lane);
    }

    public static List<History.Change> SettingsChanges() =>
        [new(History.Today.AddDays(-5), "settings", "deadlock.exe", "", History.SettingsText([("sg.ShadowQuality", "3", "1"), ("setting.r_citadel_ssao_quality", "3", "2")]))];

    /// <summary>A month of things going wrong: two driver resets on the newest driver (one ending a session), a few
    /// corrected hardware errors, one unexpected power-off.</summary>
    public static List<PcEvent> PcEvents(long? session)
    {
        var rows = History.Sessions.OrderByDescending(s => s.Start).ToList();
        if (rows.Count < 3) return [];
        var a = rows[0]; var b = rows[2];
        var list = new List<PcEvent>
        {
            new(a.End.AddSeconds(-20), "gpu_reset", "nvlddmkm", null, a.Id, a.Driver),
            new(b.Start.AddMinutes(14), "gpu_reset", "nvlddmkm", null, b.Id, b.Driver),
            new(History.Today.AddDays(-6).AddHours(22), "whea", "error corregido en la CPU", null, null, a.Driver),
            new(History.Today.AddDays(-6).AddHours(23), "whea", "error corregido en la CPU", null, null, a.Driver),
            new(History.Today.AddDays(-12).AddHours(1), "power_loss", null, null, null, b.Driver),
        };
        return list.Where(e => session is null || e.Session == session).OrderByDescending(e => e.When).ToList();
    }

    public static List<ClipRow> Clips(SessionRow s)
    {
        var total = s.Minutes * 60;
        if (total < 30 * 60) return [];
        return [.. new[] { 0.31, 0.58, 0.77 }.Select((f, i) => new ClipRow(Math.Round(total * f), 90, $"{s.Name} {s.Start:yyyy.MM.dd} - clip {i + 1}.DVR.mp4", ""))];
    }

    public static List<MatchRow> Matches(SessionRow s)
    {
        var total = s.Minutes * 60;
        if (total < 20 * 60) return [];
        var n = Math.Clamp((int)(s.Minutes / 22), 2, 6);
        var r = new Random((int)s.Id * 31);
        var list = new List<MatchRow>();
        for (var i = 0; i < n; i++)
        {
            double a = total * i / n, b = total * (i + 1) / n, min = (b - a) / 60;
            var bad = i == n - 1;
            var fps = (s.Fps ?? 160) * (bad ? 0.86 : 1 + (r.NextDouble() - 0.5) * 0.06);
            var low = (s.Low ?? 90) * (bad ? 0.68 : 1 + (r.NextDouble() - 0.4) * 0.08);
            var st = (int)Math.Round(min * (bad ? 3.4 : 1.6 + r.NextDouble() * 0.6));
            list.Add(new MatchRow(i + 1, a, b, Math.Round(min, 1), Math.Round(fps, 1), Math.Round(low, 1), st, Math.Round(st / min, 2)));
        }
        return list;
    }

    public static CausesData Causes(SessionRow s) => new(
        [("nvlddmkm.sys", 90000, 1450, 0.82, 3), ("ndis.sys", 60000, 610, 0.41, 0), ("USBXHCI.SYS", 120000, 520, 0.12, 0), ("dxgkrnl.sys", 40000, 300, 0.2, 0), ("ACPI.sys", 2000, 90, 1.4, 2)],
        [("chrome.exe", 11.2, 14.8, 4), ("Discord.exe", 4.1, 9.6, 6), ("Spotify.exe", 6.3, 6.9, 1), ("dwm.exe", 18.5, 19.2, 0), ("Pulso.Widget.exe", 31.0, 31.6, 0)],
        0.012, 0.004, s.Minutes * 60, s.Stutters, 2)
    { Gpu = [("chrome.exe", 2.1, 6.8), ("Discord.exe", 1.2, 1.4), ("dwm.exe", 4.0, 4.3)] };

    public static PeriodCauses CausesFor(int days, string? exe) => new(
        [("Pico de CPU", 412), ("Driver", 61), ("Segundo plano", 38), ("Cambio de presentación", 22), ("Pico de ping", 17)], 1180,
        [("nvlddmkm.sys", 24.3, 0.91), ("ndis.sys", 9.8, 0.44)]);

    public static ExperimentData Experiment() => new(true, 1, 184,
        [("deadlock.exe", "Deadlock", [(0, 62, 131), (1, 58, 118), (2, 61, 96), (3, 57, 90)])]);

    public static List<Marks.Mark> Marks()
    {
        var last = Sessions().LastOrDefault();
        if (last is null) return [];
        var a = new DateTimeOffset(last.Start).ToUnixTimeMilliseconds();
        return [new(a + 754_000, last.Game), new(a + (long)(last.Minutes * 60_000 * 0.6), last.Game)];
    }
}
