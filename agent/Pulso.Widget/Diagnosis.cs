using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// A session explained in sentences: how it went against your usual in that game, what the stutters were, who was busy
/// when they happened, temperatures, memory, network, how the game ran over time, the moments you marked, and what to
/// try next. Only what the data shows; a hint is called a hint.
/// </summary>
public static partial class Diagnosis
{
    public enum Kind { Good, Info, Warn, Bad }
    public sealed record Item(Kind Kind, string Title, string Text, double? SeekT = null);
    public sealed record Result(List<Item> Items, List<string> Try);

    /// <summary>The PC's RAM (from the live feed), to judge how full it got.</summary>
    public static double? RamTotal { get; set; }

    public static Color Tone(Kind k) => k switch { Kind.Good => Palette.Pos, Kind.Warn => Palette.Warn, Kind.Bad => Palette.Neg, _ => Palette.Frames };

    [GeneratedRegex(@"\(([^()\s]+?\.exe) usaba (\d+) %")]
    private static partial Regex BusyRx();

    /// <summary>What appeared over the game each time Windows started composing it; <paramref name="who"/> the usual one.</summary>
    private static string CoverText(List<CoverEvent>? covers, out string? who)
    {
        who = null;
        var starts = covers?.Where(c => c.Mode == 2).ToList() ?? [];
        if (starts.Count == 0) return "";
        var culprits = starts.SelectMany(c => c.Above.Where(w => w.New).Select(w => w.Exe).Distinct()).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ToList();
        var times = starts.Count == 1 ? "la vez que empezó" : $"las {starts.Count} veces que empezó";
        if (culprits.Count == 0)
            return starts.All(c => c.Fills)
                ? $" En {times} no apareció ninguna ventana nueva encima del juego."
                : $" En {times} el juego no ocupaba toda la pantalla (modo ventana).";
        who = OverlayName(culprits[0].Key);
        var n = culprits[0].Count();
        return $" Lo que apareció encima del juego al empezar: {who}" + (starts.Count > 1 ? $" ({n} de {starts.Count} veces)" : "") +
               (culprits.Count > 1 ? $"; también {string.Join(", ", culprits.Skip(1).Take(2).Select(g => OverlayName(g.Key)))}." : ".");
    }

    public static string OverlayName(string exe) => exe.ToLowerInvariant() switch
    {
        "nvidia overlay.exe" or "nvidia share.exe" => "la superposición de NVIDIA",
        "discord.exe" => "la superposición de Discord",
        "gameoverlayui.exe" or "gameoverlayui64.exe" or "steamwebhelper.exe" or "steam.exe" => "la superposición de Steam",
        "gamebar.exe" or "gamebarftserver.exe" or "xboxgamebarwidgets.exe" => "Xbox Game Bar",
        "shellexperiencehost.exe" or "shellhost.exe" => "un aviso de Windows",
        "explorer.exe" => "la barra de tareas o una ventana del Explorador",
        "amdow.exe" or "radeonsoftware.exe" => "la superposición de AMD",
        "razerappengine.exe" or "razer synapse 3.exe" or "razercortex.exe" => "un aviso de Razer",
        "pulso.widget.exe" => "el widget de Pulso",
        "widgetboard.exe" => "el panel de widgets de Windows",
        _ => exe,
    };

    public static Result Of(SessionRow s, SeriesData d, History.Averages? avg, List<double> marks, double? composed = null, List<CoverEvent>? covers = null, List<MatchRow>? matches = null, List<ClipRow>? clips = null, List<PcEvent>? pcEvents = null)
    {
        var items = new List<Item>();
        var tryList = new List<string>();
        var game = History.Game(s.Game).Name;
        string Pct(double x) => $"{Palette.Num(Math.Abs(x) * 100, 0)} %";

        // ---- what went wrong on the PC during it (Windows' event logs): first, it may explain everything else
        if (pcEvents is { Count: > 0 })
        {
            var worst = pcEvents.OrderBy(e => Array.IndexOf(PcEvent.Kinds, e.Kind)).First();
            var names = pcEvents.GroupBy(e => e.Kind).OrderBy(g => Array.IndexOf(PcEvent.Kinds, g.Key))
                .Select(g => Low(PcEvent.Name(g.Key)) + (g.Count() > 1 ? $" ({g.Count()} veces)" : "")).ToList();
            var ended = pcEvents.Any(e => e.When >= s.End.AddSeconds(-60));
            var at = (worst.When - s.Start).TotalSeconds;
            items.Add(new(Kind.Bad, "Estabilidad", $"En esta sesión {string.Join(" y ", names)}{(ended ? ", al final: probablemente la cortó" : "")}. {PcEvent.Meaning(worst.Kind)}",
                at >= 0 && at <= s.Minutes * 60 ? at : null));
            if (worst.Kind is "gpu_reset" or "gpu_error") tryList.Add("Si la gráfica lleva overclock o undervolt, prueba sin él unas partidas; si no, prueba el driver anterior o el más nuevo.");
            if (worst.Kind is "whea" or "power_loss") tryList.Add("Si la RAM va con EXPO/XMP o la CPU con Curve Optimizer, prueba unos días sin ellos: si los errores paran, era eso.");
        }

        // ---- performance against the usual in this game
        if (avg is { Low: { } aLow } && s.Low is { } low)
        {
            var ch = (low - aLow) / aLow;
            var kind = ch >= 0.03 ? Kind.Good : ch <= -0.05 ? Kind.Bad : Kind.Info;
            var how = Math.Abs(ch) < 0.03 ? "en tu media" : ch > 0 ? $"un {Pct(ch)} por encima de tu media" : $"un {Pct(ch)} por debajo de tu media";
            items.Add(new(kind, "Rendimiento", $"1% low de {Palette.Num(low, 0)} FPS, {how} en {game} ({Palette.Num(aLow, 0)}). FPS medio {Palette.Num(s.Fps, 0)}."));
        }
        else items.Add(new(Kind.Info, "Rendimiento", $"FPS medio {Palette.Num(s.Fps, 0)}, 1% low {Palette.Num(s.Low, 0)}. Primera sesión de {game}: servirá de referencia para las siguientes."));

        // ---- stutters: how many, against the usual
        var perMin = s.Minutes > 0 ? s.Stutters / s.Minutes : 0;
        if (s.Stutters == 0) items.Add(new(Kind.Good, "Tirones", "Ningún frame pasó de 25 ms en toda la sesión."));
        else
        {
            var text = $"{s.Stutters} {Fmt.Plural(s.Stutters, "tirón", "tirones")}, {Palette.Num(perMin, 1)} por minuto";
            var kind = perMin < 0.2 ? Kind.Good : Kind.Warn;
            if (avg is { StuttersPerHour: > 0 } a)
            {
                var usual = a.StuttersPerHour / 60;
                var ch = (perMin - usual) / usual;
                text += Math.Abs(ch) < 0.15 ? $": lo mismo que de costumbre ({Palette.Num(usual, 1)})" : ch > 0 ? $": más que de costumbre ({Palette.Num(usual, 1)})" : $": menos que de costumbre ({Palette.Num(usual, 1)})";
                kind = ch > 0.3 ? Kind.Bad : ch < -0.15 ? Kind.Good : perMin < 0.2 ? Kind.Good : Kind.Warn;
            }
            // pauses of half a second or more are almost always loading screens (between matches), not stutters in play
            var loads = d.Events.Count(e => e.Ms >= 500);
            var worst = d.Events.Where(e => e.Ms < 500).MaxBy(e => e.Ms);
            if (worst is not null) text += $". El peor en juego, de {Palette.Num(worst.Ms, 0)} ms, a los {Fmt.Mmss(worst.T)}.";
            if (loads > 0) text += $" Además, {loads} {Fmt.Plural(loads, "pausa", "pausas")} de más de medio segundo: casi seguro cargas de partida, no tirones jugando.";
            items.Add(new(kind, "Tirones", text, worst?.T));
        }

        // ---- overlays hooked into the game (from 2026-12-17): each one draws over every frame
        if (Tags.OverlaysOf(s) is { Count: > 0 } hooked)
        {
            var names = hooked.Count == 1 ? hooked[0] : string.Join(", ", hooked.SkipLast(1)) + " y " + hooked[^1];
            items.Add(new(Kind.Info, "Superposiciones", $"Se engancharon al juego: {names}. Cada una dibuja encima del juego en cada frame. Si tienes tirones, quita las que no uses unas partidas: «Tus pruebas», en Análisis, compara las sesiones con y sin cada una."));
        }
        if (s.Trimmed)
            items.Add(new(Kind.Info, "Sesión aligerada", "Su detalle segundo a segundo se borró en Ajustes › Tus datos para ahorrar espacio: quedan sus cifras, sus tirones y sus causas, pero no se puede repetir."));

        // ---- shaders or loading: stutters with no other cause bunched in the first minutes of each match
        var unclear = d.Events.Where(e => e.Ms < 500 && e.Cause is "Sin causa clara" or "Carga desde disco").ToList();
        if (unclear.Count >= 6 && s.Minutes >= 10)
        {
            var total = s.Minutes * 60;
            var starts = matches is { Count: >= 2 } ? matches.Select(m => m.From).ToList() : [0.0];
            bool Early(double t) => starts.Any(f => t >= f && t < f + 180);
            var early = unclear.Where(e => Early(e.T)).ToList();
            var share = (double)early.Count / unclear.Count;
            var time = starts.Sum(f => Math.Clamp(total - f, 0, 180)) / total; // how much of the session those minutes are
            if (share >= 0.5 && share >= 2 * time)
            {
                var text = $"{early.Count} de los {unclear.Count} tirones sin otra causa cayeron en los 3 primeros minutos de {(starts.Count > 1 ? "cada partida" : "la sesión")}: el juego estaba compilando shaders o cargando el mapa.";
                var change = History.ChangesFor(s.Game).Where(c => c.Kind is "driver" or "game" && c.Day <= s.Day).MaxBy(c => c.Day);
                var since = change is null ? 0 : History.Sessions.Count(x => x.Game == s.Game && x.Start >= change.Day && x.Start <= s.Start);
                text += change is not null && since <= 3
                    ? $" Es la {(since <= 1 ? "primera" : since == 2 ? "segunda" : "tercera")} sesión desde {change.Long}: tras un driver o un parche el juego vuelve a compilarlos, y suele ir a menos en unas partidas."
                    : " Si se repite en cada partida, mira si el juego tiene una opción para compilar los shaders al arrancar.";
                items.Add(new(Kind.Warn, "Shaders o carga del mapa", text, early[0].T));
            }
        }

        // ---- temperatures under the same load, against the first weeks of history (any game: it is the same PC)
        if (s.GpuHot is not null || s.CpuHot is not null)
        {
            var early = History.Sessions.Where(x => x.Id != s.Id && x.Start <= s.Start.AddDays(-45)).OrderBy(x => x.Start).Take(8).ToList();
            string? Drift(string what, double? now, Func<SessionRow, double?> of)
            {
                var past = early.Select(of).Where(v => v is not null).Select(v => v!.Value).OrderBy(v => v).ToList();
                if (now is not { } n || past.Count < 3) return null;
                var then = past[past.Count / 2];
                return n - then >= 5 ? $"la {what} va a {Palette.Num(n, 0)} °C con la GPU al máximo, frente a {Palette.Num(then, 0)} °C hace unos meses" : null;
            }
            var parts = new[] { Drift("GPU", s.GpuHot, x => x.GpuHot), Drift("CPU", s.CpuHot, x => x.CpuHot) }.Where(p => p is not null).ToList();
            if (parts.Count > 0)
            {
                items.Add(new(Kind.Warn, "Temperatura con el tiempo",
                    $"Con la misma carga, {string.Join(" y ", parts)}. Puede ser polvo en los ventiladores, pasta térmica gastada o, simplemente, más calor en la habitación."));
                tryList.Add("Limpia el polvo de los ventiladores y filtros; si sigue igual con la habitación fresca, revisa la pasta térmica.");
            }
        }

        // ---- PC latency (NVIDIA Reflex games report it): how it compares with your other sessions of this game
        if (s.PcLatency is { } pl)
        {
            var others = History.Sessions.Where(x => x.Game == s.Game && x.Id != s.Id && x.PcLatency is not null).Select(x => x.PcLatency!.Value).ToList();
            var usual = others.Count >= 2 ? others.OrderBy(v => v).ElementAt(others.Count / 2) : (double?)null;
            var vs = usual is { } u ? Math.Abs(pl - u) < u * 0.1 ? $", como de costumbre ({Palette.Num(u, 0)} ms)" : $", frente a {Palette.Num(u, 0)} ms de costumbre" : "";
            var kind = usual is { } uu && pl > uu * 1.25 ? Kind.Warn : Kind.Info;
            // far more than a few frames' worth: frames are waiting in a queue, which is what Reflex removes
            var frameMs = s.Fps is > 0 and var f ? 1000 / f : (double?)null;
            if (frameMs is { } fm && pl >= 20 && pl > fm * 3)
            {
                kind = Kind.Warn;
                tryList.Add($"Activa NVIDIA Reflex («On + Boost») en los ajustes gráficos del juego: tu latencia de PC ({Palette.Num(pl, 0)} ms) es de más de {Palette.Num(pl / fm, 0)} frames, señal de que se acumulan en cola.");
            }
            items.Add(new(kind, "Latencia de PC",
                $"Del clic a la imagen en pantalla pasaron {Palette.Num(pl, 0)} ms de media{vs}. La da el propio juego con NVIDIA Reflex: " +
                "sube cuando la GPU va al 100 % o el juego encola frames."));
        }

        // ---- the clips: did one of them catch stutters?
        if (clips is { Count: > 0 })
        {
            var caught = clips.Select(c => (c, n: d.Events.Count(e => e.T >= c.Start && e.T <= c.End && e.Ms < 500), worst: d.Events.Where(e => e.T >= c.Start && e.T <= c.End && e.Ms < 500).MaxBy(e => e.Ms)))
                .Where(x => x.n > 0).OrderByDescending(x => x.worst!.Ms).ToList();
            if (caught.Count > 0)
            {
                var (c, n, w) = caught[0];
                items.Add(new(Kind.Info, $"Tu clip de {Fmt.Mmss(c.Start)}",
                    $"Guardaste {clips.Count} {Fmt.Plural(clips.Count, "clip", "clips")}; este pilló {n} {Fmt.Plural(n, "tirón", "tirones")}, el peor de {Palette.Num(w!.Ms, 0)} ms ({Low(w.Cause)}). " +
                    "Al verlo sabrás qué pasaba en el juego justo entonces.", w.T));
            }
        }

        // ---- one match far worse than the others (the rest of the session was fine)
        if (matches is { Count: >= 2 } && matches.Where(m => m.Low1 is not null).ToList() is { Count: >= 2 } ml)
        {
            var worst = ml.MinBy(m => m.Low1)!;
            var others = ml.Where(m => m != worst).Select(m => m.Low1!.Value).OrderBy(v => v).ToList();
            var usual = others[others.Count / 2];
            if (worst.Low1 < usual * 0.8)
                items.Add(new(Kind.Warn, $"Partida {worst.N} de {ml.Count}",
                    $"Su 1% low fue de {Palette.Num(worst.Low1, 0)} FPS, frente a {Palette.Num(usual, 0)} en las demás partidas de la sesión, con {Palette.Num(worst.PerMinute, 1)} tirones por minuto. " +
                    "Si solo pasó en esa, fue algo de esa partida (mapa, momento de la partida o algo que se abrió), no del PC.", worst.From));
        }

        // ---- how Windows showed the game: composed (something over it) against the game alone on the screen
        var precise = d.Events.Where(e => e.Precise && e.Ms < 500 && e.Mode > 0).ToList();
        if (composed is { } comp && comp > 0.001 && comp < 0.999 && precise.Count >= 20 && s.Minutes > 0)
        {
            var nc = precise.Count(e => e.Mode == 2);
            double rc = nc / (s.Minutes * comp), rf = (precise.Count - nc) / (s.Minutes * (1 - comp));
            if (nc >= 10 && rc >= 2 * Math.Max(rf, 0.05))
            {
                items.Add(new(Kind.Bad, "Presentación",
                    $"Windows compuso el juego el {Pct(comp)} del tiempo (algo encima de él, o sin pantalla completa) y ahí hubo {Palette.Num(rc, 1)} tirones por minuto, " +
                    $"frente a {Palette.Num(rf, 1)} con la pantalla para él solo: {nc} de los {precise.Count} tirones." + CoverText(covers, out var who)));
                tryList.Add(who is not null
                    ? $"Quita {who} de encima del juego (desactívalo o ciérralo mientras juegas) y vuelve a mirar los tirones."
                    : "Busca qué se pone encima del juego: superposiciones (Discord, Steam, NVIDIA, Xbox Game Bar), avisos de Windows o el modo ventana sin bordes.");
            }
        }

        // ---- what kind of stutter
        if (d.Events.Count > 0)
        {
            var byCause = d.Events.GroupBy(e => e.Cause).OrderByDescending(g => g.Count()).ToList();
            var top = byCause[0];
            var share = (double)top.Count() / d.Events.Count;
            var what = top.Key switch
            {
                "Pico de CPU" when d.Events.Any(e => e.Precise) => "el propio juego tardó en preparar el frame, sin ningún driver ni programa por encima de lo normal en ese momento",
                "Pico de CPU" => "el juego tardó en preparar el frame y la GPU se quedó esperando: el freno está en el lado del procesador",
                "Driver" => "un driver tuvo ocupada una CPU durante el frame (DPC o interrupción)",
                "Cambio de presentación" => "Windows cambió cómo muestra el juego (una ventana o un aviso encima, o salir de pantalla completa)",
                "Espera al presentar" => "el juego esperó a que Windows aceptara el frame",
                "Segundo plano" => "otro programa usaba mucha más CPU de lo normal justo entonces",
                "Mantenimiento de Windows" => "Windows Update, el antivirus u otra tarea de Windows trabajaba en ese momento",
                "Pico de GPU" => "la GPU tardó en dibujar el frame",
                "Pico de ping" => "la red: el ping se disparó",
                var k when k.StartsWith("Carga", StringComparison.OrdinalIgnoreCase) => "cargas del juego (lectura de disco)",
                var k => Low(k),
            };
            items.Add(new(Kind.Info, "Causa", share > 0.95
                ? $"Todos fueron «{Low(top.Key)}»: {what}."
                : $"El {Pct(share)} fueron «{Low(top.Key)}»: {what}." + (byCause.Count > 1 ? $" El resto, {string.Join(", ", byCause.Skip(1).Take(2).Select(g => $"{Low(g.Key)} ({g.Count()})"))}." : "")));

            // Windows' own upkeep during the game
            var upkeep = d.Events.Count(e => e.Cause == "Mantenimiento de Windows");
            if (upkeep >= 3)
                tryList.Add("Windows trabajó por su cuenta mientras jugabas (actualizaciones o el antivirus): pon tus horas de juego en las «horas activas» de Windows Update para que no instale entonces.");

            // who else was busy at those moments
            var busy = d.Events.Select(e => BusyRx().Match(e.Detail)).Where(m => m.Success).GroupBy(m => m.Groups[1].Value)
                .Select(g => (Name: g.Key, N: g.Count())).OrderByDescending(x => x.N).ToList();
            if (busy.Count > 0)
            {
                var named = string.Join(", ", busy.Take(3).Select(b => $"{b.Name} en {b.N}"));
                var topShare = (double)busy[0].N / d.Events.Count;
                items.Add(new(topShare >= 0.2 ? Kind.Warn : Kind.Info, "Otros programas",
                    $"Ocupados durante los tirones: {named}. Es una pista, no una prueba: Pulso solo los mira cuando hay un tirón, no cuando va todo bien."));
                if (topShare >= 0.15 && top.Key == "Pico de CPU")
                    tryList.Add($"Cierra {string.Join(" y ", busy.Take(2).Select(b => b.Name))} en la próxima partida y compara las dos sesiones con «Comparar».");
            }

            // the worst burst: most stutters inside two minutes
            var ev = d.Events.OrderBy(e => e.T).ToList();
            int best = 0, bi = 0;
            for (int i = 0, j = 0; i < ev.Count; i++)
            {
                while (ev[i].T - ev[j].T > 120) j++;
                if (i - j + 1 > best) { best = i - j + 1; bi = j; }
            }
            if (best >= 8)
                items.Add(new(Kind.Warn, "Racha", $"La peor racha: {best} tirones en dos minutos, a partir de {Fmt.Mmss(ev[bi].T)}. Suele coincidir con peleas o zonas cargadas.", ev[bi].T));
        }

        // ---- temperatures
        var gpuMax = Max(d.Gpu) ?? s.GpuMax; var cpuMax = Max(d.Cpu) ?? s.CpuMax;
        if (gpuMax >= 83 || cpuMax >= 85)
        {
            var parts = new List<string>();
            if (gpuMax >= 83) parts.Add($"la GPU llegó a {Palette.Num(gpuMax, 0)} °C");
            if (cpuMax >= 85) parts.Add($"la CPU llegó a {Palette.Num(cpuMax, 0)} °C");
            items.Add(new(gpuMax >= 87 || cpuMax >= 89 ? Kind.Bad : Kind.Warn, "Temperaturas", char.ToUpper(parts[0][0]) + string.Join(" y ", parts)[1..] + ": cerca de su límite; a partir de ahí baja la frecuencia sola."));
            tryList.Add("Revisa la curva de los ventiladores y que el aire de la caja salga bien.");
        }
        else if (gpuMax is not null || cpuMax is not null)
            items.Add(new(Kind.Good, "Temperaturas", $"Bien: GPU máx. {Palette.Num(gpuMax, 0)} °C, CPU máx. {Palette.Num(cpuMax, 0)} °C."));

        // ---- memory
        var faults = d.T.Select((t, i) => (t, hf: d.Paging.ElementAtOrDefault(i))).Count(x => x.t > 60 && x.hf >= 300);
        var ramPeak = Max(d.Ram) ?? s.RamMax;
        var gamePeak = Max(d.GameRam) ?? s.GameRamMax;
        if (faults > 0 || (RamTotal is > 0 && ramPeak / RamTotal >= 0.9))
        {
            var text = faults > 0 ? $"El juego leyó de disco {faults} {Fmt.Plural(faults, "vez", "veces")} después de cargar con la memoria del PC casi llena: le faltó RAM o Windows la movió al archivo de paginación." : "";
            if (RamTotal is > 0 && ramPeak / RamTotal >= 0.9) text += (text == "" ? "" : " ") + $"El PC llegó a {Palette.Num(ramPeak, 1)} de {Palette.Num(RamTotal, 0)} GB.";
            items.Add(new(Kind.Warn, "Memoria", text));
            tryList.Add("Cierra programas que usen mucha memoria antes de jugar (el navegador suele ser el primero).");
        }
        else if (gamePeak is not null)
            items.Add(new(Kind.Good, "Memoria", $"Sin problemas: el juego usó hasta {Palette.Num(gamePeak, 1)} GB y el PC hasta {Palette.Num(ramPeak, 1)} GB, sin paginar."));

        // ---- network
        var pings = d.Ping.Where(p => p is not null).Select(p => p!.Value).ToList();
        if (s.Ping is not null && pings.Count > 5)
        {
            var mean = pings.Average();
            var jitter = Math.Sqrt(pings.Average(p => (p - mean) * (p - mean)));
            var spikes = d.Events.Count(e => e.Cause == "Pico de ping");
            var kind = mean > 80 || spikes >= 5 ? Kind.Warn : Kind.Good;
            var via = s.NetLink switch { "wifi" => " por Wi-Fi", "cable" => " por cable", _ => "" };
            var bloat = d.Events.Count(e => e.Cause == "Pico de ping" && e.Detail.Contains("a la vez"));
            items.Add(new(kind, "Red", $"Ping medio{via} {Palette.Num(mean, 0)} ms, variación {Palette.Num(jitter, 1)} ms" + (spikes > 0 ? $", {spikes} {Fmt.Plural(spikes, "pico", "picos")}" : ", sin picos") +
                (bloat > 0 ? $"; en {bloat} el PC estaba descargando o subiendo algo a la vez." : ".")));
            if (bloat >= 2) tryList.Add("Hubo picos de ping mientras algo descargaba (Steam, Windows Update, la nube): pausa las descargas al jugar o limita su velocidad.");
            else if (spikes >= 5 && s.NetLink == "wifi") tryList.Add("Los picos de ping vienen de la red y vas por Wi-Fi: con cable suelen desaparecer.");
            else if (spikes >= 5) tryList.Add("Los picos de ping vienen de la red: comprueba si algo descarga en segundo plano o si va por Wi-Fi.");
        }

        // ---- over time: did it get worse towards the end?
        if (d.N >= 30)
        {
            var useful = Enumerable.Range(0, d.N).Where(i => d.T[i] > 60 && d.Fps[i] is not null).ToList();
            if (useful.Count >= 30)
            {
                var third = useful.Count / 3;
                double first = useful.Take(third).Average(i => d.Fps[i]!.Value), last = useful.Skip(2 * third).Average(i => d.Fps[i]!.Value);
                var ch = (last - first) / first;
                if (ch <= -0.10)
                {
                    var text = $"El FPS bajó un {Pct(ch)} hacia el final ({Palette.Num(first, 0)} → {Palette.Num(last, 0)}).";
                    var gr = useful.Where(i => d.GameRam.ElementAtOrDefault(i) is not null).ToList();
                    if (gr.Count > 30)
                    {
                        double g0 = gr.Take(gr.Count / 3).Average(i => d.GameRam[i]!.Value), g1 = gr.Skip(2 * gr.Count / 3).Average(i => d.GameRam[i]!.Value);
                        if (g1 > g0 * 1.3) text += $" A la vez, la RAM del juego creció de {Palette.Num(g0, 1)} a {Palette.Num(g1, 1)} GB: podría ser una fuga de memoria del juego.";
                    }
                    items.Add(new(Kind.Warn, "A lo largo de la partida", text));
                }
                else items.Add(new(Kind.Good, "A lo largo de la partida", "El rendimiento se mantuvo de principio a fin."));
            }
        }

        // ---- the moments the user marked
        foreach (var (m, k) in marks.Select((m, k) => (m, k)))
        {
            var near = d.Events.Where(e => e.T >= m - 15 && e.T <= m + 3).ToList();
            var text = near.Count > 0
                ? $"{near.Count} {Fmt.Plural(near.Count, "tirón", "tirones")} en los 15 s antes; el peor de {Palette.Num(near.Max(e => e.Ms), 0)} ms ({Low(near.MaxBy(e => e.Ms)!.Cause)})."
                : "Sin tirones en los 15 s antes: lo que notaste no fue un frame lento (quizá red, sonido o el propio juego).";
            var i = d.IndexAt(m);
            if (d.Ping.ElementAtOrDefault(i) is { } p && near.Count == 0) text += $" Ping en ese momento: {Palette.Num(p, 0)} ms.";
            items.Add(new(near.Count > 0 ? Kind.Warn : Kind.Info, $"Tu marca {k + 1} · {Fmt.Mmss(m)}", text, m));
        }

        if (tryList.Count == 0 && s.Stutters > 0 && perMin >= 0.5)
            tryList.Add("Si cambias algo (drivers, programas abiertos, ajustes), juega otra partida y compáralas con «Comparar»: así sabrás si ha servido.");
        return new Result(items, tryList);
    }

    /// <summary>"Pico de CPU" → "pico de CPU": only the first letter, never an acronym.</summary>
    public static string Low(string s) => s.Length == 0 ? s : char.ToLower(s[0], Palette.Es) + s[1..];

    private static double? Max(double?[] xs) { double? m = null; foreach (var x in xs) if (x is { } v && (m is null || v > m)) m = v; return m; }
}
