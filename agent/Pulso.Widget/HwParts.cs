using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// What holds the hardware back, in words and bars, for the GPU and CPU detail pages (the last minutes or hours) and
/// for Análisis (days of games): who set the frame rate, the GPU's limits, the CPU's, and who used the CPU.
/// The codes are the agent's (Live.HwLimits): bound 1 GPU, 2 CPU, 3 a cap; GPU limit 0 none, 1 power, 2 temperature, 3 hardware.
/// </summary>
public static class HwParts
{
    public static readonly (int Code, string Name, Color Tone, string What)[] Bounds =
    [
        (1, "Tu GPU, al máximo", Palette.Gpu, "La GPU trabajaba todo el frame: ella marcaba los FPS."),
        (2, "Tu CPU o el propio juego", Palette.Cpu, "La GPU esperaba: el procesador (o el ritmo del juego) no le daba frames más rápido."),
        (3, "Un tope de FPS", Palette.Net, "Los FPS iban en un tope (límite del juego, V-Sync o Reflex): sobraba equipo."),
    ];

    public static readonly (int Code, string Name, Color Tone, string What)[] GpuLimits =
    [
        (1, "Su tope de consumo", Palette.Warn, "Iba al máximo de vatios que permite: normal en una GPU a tope, no es un fallo."),
        (2, "Su temperatura", Palette.Neg, "Bajó el reloj para no calentarse más."),
        (3, "Un freno del hardware", Palette.Disk, "Un freno externo: la fuente, el conector o una protección de la placa."),
        (0, "Sin límite", Palette.Pos, "Subió el reloj cuanto quiso."),
    ];

    private static string Pct(double share) => $"{Palette.Num(100 * share, 0)} %";
    private static string Time(int seconds) => seconds < 60 ? $"{seconds} s" : Ui.Duration(seconds / 60.0);

    /// <summary>A heading inside a card, over a group of rows.</summary>
    public static TextBlock Sub(string text, bool first = false) => new()
    {
        Text = text, FontSize = 12, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, first ? 2 : 10, 0, 10),
    };

    /// <summary>A row per code, as the share of the seconds counted (the bar against the commonest).</summary>
    /// <summary>With <paramref name="of"/> (rows that overlap: a second can be hot and slow), each share is of its own
    /// total and the bar is the share itself.</summary>
    public static StackPanel Rows((int Code, string Name, Color Tone, string What)[] codes, Func<int, int> seconds, string unit, Func<int, int>? of = null)
    {
        var rows = new StackPanel();
        var sum = codes.Sum(c => seconds(c.Code));
        var max = codes.Select(c => seconds(c.Code)).DefaultIfEmpty(0).Max();
        var k = 0;
        foreach (var (code, name, tone, what) in codes)
        {
            var n = seconds(code);
            var total = of?.Invoke(code) ?? sum;
            var share = total > 0 ? (double)n / total : 0;
            var bar = of is null ? (max > 0 ? (double)n / max : 0) : share;
            rows.Children.Add(SessionView.CauseRow(name, total == 0 ? "—" : $"{Pct(share)} · {Time(n)}", bar, double.NaN, tone, k++ * 0.05,
                [name, total == 0 ? "Sin datos" : $"`{Pct(share)}` {unit}", what]));
        }
        return rows;
    }

    public static readonly (int Code, string Name, Color Tone, string What)[] CpuLimits =
    [
        (0, "Un núcleo al máximo", Palette.Warn, "Un núcleo al 90 % o más: el hilo principal del juego no da para más."),
        (1, "Caliente, 85 °C o más", Palette.Neg, "Cerca del límite de temperatura: ahí la CPU baja el reloj."),
        (2, "Reloj bajo", Palette.Disk, "El núcleo más rápido, por debajo del 80 % de su tope."),
        (3, "Drivers lentos", Palette.Cpu, "Un driver ocupó un núcleo 0,5 ms o más de una vez (DPC): puede dar tirones."),
    ];

    /// <summary>Who set the frame rate, in a sentence, with what to do about it.</summary>
    public static string BoundVerdict(Func<int, int> seconds)
    {
        int g = seconds(1), c = seconds(2), cap = seconds(3), t = g + c + cap;
        if (t == 0) return "Sin juego en primer plano en este periodo.";
        double sg = (double)g / t, sc = (double)c / t, scap = (double)cap / t;
        if (sg >= 0.6) return $"Tu GPU iba al máximo el {Pct(sg)} del tiempo de juego: los FPS los marca ella. Para más FPS, baja resolución o calidad gráfica, o usa DLSS.";
        if (sc >= 0.5) return $"El {Pct(sc)} del tiempo la GPU esperaba a la CPU o al juego: bajar gráficos apenas dará FPS. Ayuda cerrar programas en segundo plano o bajar opciones que cargan la CPU (distancia de visión, multitudes, físicas).";
        if (scap >= 0.5) return $"El {Pct(scap)} del tiempo los FPS iban en un tope (límite del juego, V-Sync o Reflex): tu equipo va sobrado.";
        return $"Repartido: GPU al máximo el {Pct(sg)}, esperando a la CPU el {Pct(sc)} y en un tope el {Pct(scap)}.";
    }

    /// <summary>The GPU's limits under load, in a sentence (with its clock and power against their ceilings).</summary>
    public static string GpuVerdict(Func<int, int> seconds, double? clock, double? clockMax, double? power, double? powerLimit)
    {
        int none = seconds(0), p = seconds(1), th = seconds(2), hw = seconds(3), t = none + p + th + hw;
        var parts = new List<string>();
        if (t == 0) parts.Add("Sin carga de GPU en este periodo: sus límites solo cuentan cuando trabaja (60 % o más).");
        else
        {
            double sp = (double)p / t, st = (double)th / t, sh = (double)hw / t;
            if (st >= 0.05) parts.Add($"Se frenó por temperatura el {Pct(st)} del tiempo con carga: revisa la ventilación de la caja o la curva de sus ventiladores.");
            if (sh >= 0.05) parts.Add($"Un freno del hardware el {Pct(sh)}: si se repite, revisa la fuente y el conector de la GPU.");
            if (sp >= 0.3) parts.Add($"En su tope de consumo el {Pct(sp)} del tiempo con carga{(power is { } w && powerLimit is { } pl ? $" ({Palette.Num(w, 0)} W de media, tope {Palette.Num(pl, 0)} W)" : "")}: es lo normal cuando va a tope.");
            if (parts.Count == 0) parts.Add("Casi sin límites: subió el reloj cuanto quiso.");
        }
        if (clock is { } c && clockMax is > 0) parts.Add($"Reloj medio {Palette.Num(c, 0)} MHz, de {Palette.Num(clockMax, 0)} como mucho.");
        return string.Join(" ", parts);
    }

    /// <summary>The programs that used the CPU: their average (% of the whole CPU) and worst, the bar against the busiest.</summary>
    public static StackPanel ProcRows(IReadOnlyList<(string Name, double Avg, double Max, string Tip)> procs, int max, string empty) =>
        ProcRows(procs, max, empty, Palette.Cpu, v => $"{Palette.Num(v, v < 10 ? 1 : 0)} %", "de la CPU de media");

    /// <summary>Programs by any measure (CPU %, RAM GB, disk MB/s): the value, its worst, a bar against the first.</summary>
    public static StackPanel ProcRows(IReadOnlyList<(string Name, double Avg, double Max, string Tip)> procs, int max, string empty, Color tone, Func<double, string> fmt, string what)
    {
        var rows = new StackPanel();
        var list = procs.Take(max).ToList();
        if (list.Count == 0) { rows.Children.Add(Page.Label(empty, 13.5)); return rows; }
        var top = Math.Max(0.001, list.Max(p => p.Avg));
        var k = 0;
        foreach (var (name, avg, peak, tip) in list)
        {
            var shown = Pretty(name);
            rows.Children.Add(SessionView.CauseRow(shown, $"{fmt(avg)}{(peak > 0 ? $" · pico {fmt(peak)}" : "")}", avg / top, double.NaN,
                k == 0 ? tone : Palette.Soft, k * 0.04, [shown, $"`{fmt(avg)}` {what}", tip]));
            k++;
        }
        return rows;
    }

    public static readonly (int Code, string Name, Color Tone, string What)[] MemLimits =
    [
        (0, "RAM casi llena", Palette.Warn, "El 90 % de la RAM o más en uso: Windows empieza a mover memoria al disco."),
        (1, "Comprometida al límite", Palette.Neg, "La memoria pedida rozaba su límite (RAM + archivo de paginación): si se llega, los programas fallan o se cierran."),
        (2, "Leyendo de disco por falta de RAM", Palette.Disk, "300 fallos duros por segundo o más en todo el PC con la RAM al 85 % o más: puede dar tirones."),
        (3, "El juego paginando", Palette.Ram, "50 fallos duros por segundo o más del juego, con la RAM igual de justa. Con RAM de sobra no cuenta: es el juego leyendo sus archivos."),
    ];

    /// <summary>The small line of the «Fallos duros» gauge. Only with RAM running short are they paging; otherwise a
    /// program is reading files.</summary>
    public static string? FaultSub(double? faults, bool tight, bool game) => faults switch
    {
        null => null,
        >= 300 when tight => "paginando",
        >= 50 => "lee del disco",
        _ => game ? "sin paginar" : null,
    };

    /// <summary>Without a game, who is behind many hard faults and whether RAM has anything to do with it.</summary>
    public static string? FaultText(double? faults, bool tight, string? top) =>
        faults is not >= 300 || string.IsNullOrEmpty(top) ? null
        : tight ? $"Falta RAM: {Pretty(top)} espera al disco" : $"{Pretty(top)} lee archivos del disco: no es falta de RAM";

    public static readonly string[] MemKeys = ["ram_full", "commit_full", "hard_faults", "game_paging"];

    public static readonly (int Code, string Name, Color Tone, string What)[] DiskLimits =
    [
        (0, "Disco al 90 % o más", Palette.Warn, "Trabajando casi todo el segundo: lo que pida el juego espera turno."),
        (1, "Latencia de 20 ms o más", Palette.Neg, "Cada lectura o escritura tardaba 20 ms o más: si el juego carga algo entonces, tirón."),
        (2, "Cola de 4 o más peticiones", Palette.Disk, "Peticiones esperando a la vez: el disco no daba abasto."),
        (3, "Caliente, 70 °C o más", Palette.Ram, "Un SSD caliente baja su velocidad para enfriarse."),
    ];
    public static readonly string[] DiskKeys = ["busy", "slow", "queue", "hot"];

    /// <summary>How the paging file is set, in a sentence, with what to do when it is a risk.</summary>
    public static string PageFileText(string? mode, IReadOnlyList<PageFile> files, double? commitMax, double? commitLimit)
    {
        var where = files.Count > 0 ? $"{string.Join(", ", files.Select(f => f.Path))}, {Palette.Num(files.Sum(f => f.Size), 1)} GB" : "";
        var near = commitMax is { } cm && commitLimit is > 0 && cm >= commitLimit * 0.9;
        var text = mode switch
        {
            "none" => "Sin archivo de paginación: el límite de memoria es tu RAM, y con juegos pesados puede haber cierres. Mejor dejarlo en automático.",
            "auto" or "system" => $"Archivo de paginación gestionado por Windows ({where}): crece si hace falta.",
            { } m when m.StartsWith("custom:", StringComparison.Ordinal) => $"Archivo de paginación de tamaño fijo ({m[7..].Replace("-", " a ")} MB{(where != "" ? $"; {where}" : "")}).",
            _ => where != "" ? $"Archivo de paginación: {where}." : "",
        };
        if (near) text += mode is "auto" or "system" ? " La memoria comprometida rozó el límite: Windows lo agrandó o estuvo a punto." : " La memoria comprometida rozó el límite: agranda el archivo de paginación o déjalo en automático.";
        return text;
    }

    /// <summary>"Discord.exe" → "Discord".</summary>
    public static string Pretty(string exe) => exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
}
