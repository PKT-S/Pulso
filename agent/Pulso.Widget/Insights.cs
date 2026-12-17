namespace Pulso.Widget;

/// <summary>
/// «Tus pruebas»: what your notes and the overlays hooked into the game have to do with how it ran. Each tag (a note's
/// text, «Con Discord»…) splits a game's sessions in two, and the 1% low and the stutters per hour of both are compared
/// with the same 95 % interval as «¿mejoró de verdad?». Sessions are compared within their own game: each one's figure
/// is taken as a share of its game's usual without the tag, so several games can be pooled.
/// </summary>
public static class Tags
{
    public sealed record Result(string Tag, bool Overlay, int With, int Without, double? Low, double? LowLo, double? LowHi, double? Stutters, double? StuttersLo, double? StuttersHi)
    {
        /// <summary>The 1% low changed for sure (the interval does not cross zero).</summary>
        public bool? Real => LowLo is { } l && LowHi is { } h ? l > 0 || h < 0 : null;
        public bool? StuttersReal => StuttersLo is { } l && StuttersHi is { } h ? l > 0 || h < 0 : null;
    }

    /// <summary>A note as a tag: one line, trimmed, compared without case.</summary>
    public static string? Key(string? note) => string.IsNullOrWhiteSpace(note) ? null : string.Join(' ', note.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    public static List<string> OverlaysOf(SessionRow s) =>
        s.Overlays is null ? [] : [.. s.Overlays.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Every tag in <paramref name="period"/>, compared against the rest of each game's sessions in
    /// <paramref name="pool"/> (all of history: more sessions to compare with).</summary>
    public static List<Result> Compare(IReadOnlyList<SessionRow> period, IReadOnlyList<SessionRow> pool)
    {
        var results = new List<Result>();
        // notes: shown as first written
        var notes = period.Where(s => Key(s.Note) is not null).GroupBy(s => Key(s.Note)!).ToList();
        foreach (var g in notes)
            results.Add(One(g.First().Note!.Trim(), false, s => Key(s.Note) == g.Key, s => true, period, pool));
        // overlays: only sessions where they were traced can say «without»
        foreach (var name in period.SelectMany(OverlaysOf).Distinct(StringComparer.OrdinalIgnoreCase))
            results.Add(One(name, true, s => OverlaysOf(s).Contains(name, StringComparer.OrdinalIgnoreCase), s => s.Overlays is not null, period, pool));
        return results.OrderByDescending(r => r.Real == true).ThenByDescending(r => r.With).ToList();
    }

    private static Result One(string tag, bool overlay, Func<SessionRow, bool> has, Func<SessionRow, bool> known, IReadOnlyList<SessionRow> period, IReadOnlyList<SessionRow> pool)
    {
        var games = period.Where(has).Select(s => s.Game).Distinct().ToList();
        List<double> lowWith = [], lowWithout = [], stWith = [], stWithout = [];
        int nWith = 0, nWithout = 0;
        foreach (var game in games)
        {
            var rows = pool.Where(s => s.Game == game && known(s) && s.Minutes >= 5).ToList();
            var with = rows.Where(has).ToList();
            // the nearest 20 without it, so a game's whole history (other drivers, patches) does not swamp the test
            var mid = with.Count > 0 ? with.Average(s => s.Start.ToOADate()) : 0; // days (ticks would overflow the sum)
            var without = rows.Where(s => !has(s)).OrderBy(s => Math.Abs(s.Start.ToOADate() - mid)).Take(20).ToList();
            nWith += with.Count; nWithout += without.Count;
            var lows = without.Where(s => s.Low is > 0).Select(s => s.Low!.Value).ToList();
            if (lows.Count > 0)
            {
                var usual = lows.Average();
                lowWith.AddRange(with.Where(s => s.Low is > 0).Select(s => s.Low!.Value / usual));
                lowWithout.AddRange(lows.Select(v => v / usual));
            }
            var sts = without.Select(s => s.StuttersPerHour).ToList();
            if (sts.Count > 0 && sts.Average() is > 0 and var su)
            {
                stWith.AddRange(with.Select(s => s.StuttersPerHour / su));
                stWithout.AddRange(sts.Select(v => v / su));
            }
        }
        double? Mean(List<double> v) => v.Count > 0 ? v.Average() : null;
        var low = Mean(lowWith) is { } a && Mean(lowWithout) is { } b ? a - b : (double?)null;
        var st = Mean(stWith) is { } c && Mean(stWithout) is { } d ? c - d : (double?)null;
        var lci = Stats.DiffInterval(lowWithout, lowWith);
        var sci = Stats.DiffInterval(stWithout, stWith);
        return new Result(tag, overlay, nWith, nWithout, low, lci?.Lo, lci?.Hi, st, sci?.Lo, sci?.Hi);
    }
}

/// <summary>«Qué te haría ganar más»: each stutter cause of the period as stutters per hour of play, with what to try.</summary>
public static class Gains
{
    public sealed record Lever(string Title, double PerHour, double Share, string Try);

    public static string Tip(string cause) => cause switch
    {
        "Pico de CPU" => "El juego tardó en preparar el frame. Cierra lo que use la CPU mientras juegas (mira «Programas en tus partidas») y baja las opciones que cargan la CPU: distancia de visión, multitudes, físicas.",
        "Pico de GPU" => "La gráfica tardó en dibujar el frame. Baja las opciones más pesadas (sombras, reflejos, trazado de rayos) o activa DLSS o FSR en calidad.",
        "Driver" => "Un driver ocupó la CPU. Pon al día los de la placa (chipset, red, audio) y mira cuál destaca en «Causas de los tirones».",
        "Cambio de presentación" or "Espera al presentar" => "Windows compuso el juego. Juega a pantalla completa o sin bordes sin nada encima: sin superposiciones ni avisos.",
        "Segundo plano" => "Otro programa se llevó la CPU justo entonces. Ciérralo mientras juegas, o escribe una nota («sin Chrome») y compáralo en «Tus pruebas».",
        "Mantenimiento de Windows" => "Windows Update, el antivirus o el indexador trabajando. Ponle a Windows Update unas horas activas que cubran cuando juegas.",
        "Falta de RAM" => "La memoria no llegaba y Windows tiró del disco. Cierra programas antes de jugar; si se repite, más RAM.",
        "Carga desde disco" or "Sin causa clara" => "Suele ser el juego compilando shaders o cargando el mapa: pasa más en las primeras partidas tras un driver o un parche.",
        "Pico de ping" => "La red: mira «Causas de los tirones de red».",
        _ => "",
    };

    /// <summary>The causes, most stutters per hour first (the first <paramref name="max"/>).</summary>
    public static List<Lever> Of(IReadOnlyList<(string Cause, int N)> causes, double hours, int max = 4)
    {
        var total = causes.Sum(c => c.N);
        if (total == 0 || hours <= 0) return [];
        return causes.GroupBy(c => c.Cause is "Espera al presentar" ? "Cambio de presentación" : c.Cause is "Carga desde disco" ? "Sin causa clara" : c.Cause)
            .Select(g => (Cause: g.Key, N: g.Sum(c => c.N)))
            .OrderByDescending(c => c.N).Take(max)
            .Select(c => new Lever(c.Cause, c.N / hours, (double)c.N / total, Tip(c.Cause))).ToList();
    }
}

/// <summary>«Tu internet por horas»: the network lags with a game open, per hour of play at each hour of the day.</summary>
public static class NetHours
{
    /// <summary>Hours played at each hour of the day (0–23).</summary>
    public static double[] Played(IEnumerable<SessionRow> sessions)
    {
        var h = new double[24];
        foreach (var s in sessions)
        {
            var t = s.Start;
            var left = s.Minutes;
            while (left > 0.01)
            {
                var toNext = 60 - t.Minute - t.Second / 60.0;
                var take = Math.Min(left, toNext);
                h[t.Hour] += take / 60;
                left -= take;
                t = t.AddMinutes(take);
            }
        }
        return h;
    }

    /// <summary>Lags per hour of play at each hour (null where under half an hour was played).</summary>
    public static double?[] Rate(double[] played, IEnumerable<DateTime> lags)
    {
        var n = new int[24];
        foreach (var l in lags) n[l.Hour]++;
        return Enumerable.Range(0, 24).Select(i => played[i] >= 0.5 ? n[i] / played[i] : (double?)null).ToArray();
    }
}

/// <summary>«Consumo»: what the graphics card and the CPU used while you played.</summary>
public static class Energy
{
    /// <summary>Wh of a session (GPU, plus the CPU where it was measured), or null.</summary>
    public static double? Wh(SessionRow s) => s.GpuWh is { } g ? g + (s.CpuWh ?? 0) : s.CpuWh;
}
