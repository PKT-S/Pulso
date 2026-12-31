using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pulso.Widget;

/// <summary>
/// One card of «En vivo» opened in full (a click on its title): its figures over the period picked (1 min to 24 h),
/// with or without a game, and a chart for each of its measures. Kept up to date while it is open.
/// </summary>
public sealed class DetailView : Page
{
    public enum Area { Frames, Net, Gpu, Cpu, Ram, Disk }

    private static readonly (int Seconds, string Label)[] Ranges = [(60, "1 min"), (300, "5 min"), (900, "15 min"), (3600, "1 h"), (21600, "6 h"), (86400, "24 h")];
    private static int _range = 300; // the last period picked, kept while Pulso is open

    /// <summary>A line of a chart: the metric (its average per stretch, or its worst with <paramref name="Peak"/>).</summary>
    private sealed record Ln(string Key, string Name, Color C, bool Dashed = false, bool Peak = false);
    private sealed record Chart(string Title, string Unit, Ln[] Lines, double? Min = 0, int Decimals = 0, string? Empty = null);
    /// <summary>A figure over the whole period: which metric and which of its figures.</summary>
    private sealed record Fig(string Label, string Key, Func<HStat, double> Pick, Func<double, string> Fmt, Color Tone, string? Note = null);

    private readonly Area _area;
    private readonly Chart[] _charts;
    private readonly Fig[] _figs;
    private readonly List<Kpi> _kpis = [];
    private readonly List<(Card Card, TimeChart Chart, TextBlock Empty)> _plots = [];
    private readonly DispatcherTimer _timer = new();
    private LiveHistoryData? _d;
    private bool _loading;
    private double _w = 1200;
    private Grid? _kpiGrid;
    private int _rows = 1;
    private const double MinChart = 170;
    // A column beside the charts that reads them: «Red», the network lags of the period (each with its cause, shaded
    // on the ping); «GPU», who set the FPS and the GPU's limits; «CPU», who used it and what held it back.
    private readonly Card? _side;
    private readonly Border _sideBody = new();
    private List<NetLag> _lags = [];
    private string _sideKey = "";
    private DateTime _sideAt;

    public DetailView(INav nav, Area area) : base(nav)
    {
        _area = area;
        var (title, sub, tone) = area switch
        {
            Area.Frames => ("Frametime y FPS", "El juego en primer plano: fuera de él (Alt+Tab, menú Inicio) no cuenta.", Palette.Frames),
            Area.Net => ("Red", "Ping a tu router, a internet (1.1.1.1) y al servidor del juego; pérdida y tráfico.", Palette.Net),
            Area.Gpu => ("GPU", "Temperatura, carga, consumo, reloj, VRAM y qué la frena.", Palette.Gpu),
            Area.Cpu => ("CPU", "Temperatura, carga (por CCD y el núcleo más cargado), reloj, consumo, drivers y quién la usa.", Palette.Cpu),
            Area.Ram => ("Memoria", "En uso, comprometida y su límite, archivo de paginación, comprimida, fallos duros (esperas al disco) y quién la usa.", Palette.Ram),
            _ => ("Disco", "Lectura y escritura, actividad, latencia (y de lectura y escritura), cola, temperatura y quién lo usa.", Palette.Disk),
        };
        H1.Text = title;
        Subline.Set(sub);
        (_charts, _figs) = Spec(area);

        var seg = new Seg<int>(Ranges.Select(r => (r.Seconds, r.Label)), _range) { Margin = new Thickness(0, 0, 16, 0) };
        seg.Changed += v => { _range = v; Retime(); _ = Load(); };
        HeadRight.Children.Insert(0, seg);

        foreach (var f in _figs)
        {
            var k = new Kpi(f.Label, f.Tone, f.Fmt);
            if (f.Note is not null) k.DeltaText = f.Note;
            _kpis.Add(k);
        }
        foreach (var c in _charts)
        {
            var card = NewCard(tone, c.Title);
            card.MetaElement(Legend(c.Lines));
            var chart = new TimeChart(190);
            var empty = Label(c.Empty ?? "Sin datos en este periodo.", 13);
            empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center; empty.Visibility = Visibility.Collapsed;
            var g = new Grid();
            g.Children.Add(chart); g.Children.Add(empty);
            card.Body.Children.Add(g);
            _plots.Add((card, chart, empty));
        }

        _side = area switch
        {
            Area.Net => NewCard(Palette.Neg, "Tirones de red"),
            Area.Gpu => NewCard(Palette.Gpu, "Qué frena tu GPU"),
            Area.Cpu => NewCard(Palette.Cpu, "Quién usa tu CPU"),
            Area.Ram => NewCard(Palette.Ram, "Quién usa tu memoria"),
            Area.Disk => NewCard(Palette.Disk, "Quién usa tu disco"),
            _ => null,
        };
        _side?.Body.Children.Add(_sideBody);
        seg.Changed += _ => _sideKey = "";
        _timer.Tick += (_, _) => { if (!Motion.Away) _ = Load(); }; // nothing to refresh for nobody
        Loaded += (_, _) => { Retime(); _timer.Start(); _ = Load(); };
        Scroll.SizeChanged += (_, _) => Fit();
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>Short periods refresh every second; long ones less often (they hardly move).</summary>
    private void Retime() => _timer.Interval = TimeSpan.FromSeconds(_range <= 300 ? 1 : _range <= 3600 ? 5 : 30);

    private static (Chart[], Fig[]) Spec(Area a)
    {
        string N0(double v) => Palette.Num(v, 0);
        string N1(double v) => Palette.Num(v, 1);
        switch (a)
        {
            case Area.Frames:
                return (
                [
                    new("FPS", "FPS", [new("fps", "FPS", Palette.Frames), new("low1", "1% low", Palette.Soft, Dashed: true)], Empty: "Sin juego en primer plano en este periodo."),
                    new("Frametime", "ms", [new("ft", "Medio", Palette.Frames), new("ft", "Peor tramo", Palette.Neg, Dashed: true, Peak: true)], Decimals: 1, Empty: "Sin juego en primer plano en este periodo."),
                ],
                [
                    new("FPS medio", "fps", s => s.Avg, N0, Palette.Frames),
                    new("1% low medio", "low1", s => s.Avg, N0, Palette.Frames),
                    new("Peor 1% low", "low1", s => s.Min, N0, Palette.Neg),
                    new("Frametime p99", "ft", s => s.P99, v => $"{N1(v)} ms", Palette.Frames, "el 1 % más lento"),
                    new("Con juego", "fps", s => s.N / 60.0, Ui.Duration, Palette.Frames, "en primer plano"),
                    new("Fuera del juego", "away", s => s.Avg * s.N / 60.0, Ui.Duration, Palette.Muted, "no cuenta en las cifras"),
                ]);
            case Area.Net:
                return (
                [
                    new("Ping", "ms", [new("ping_srv", "Servidor", Palette.Net, Peak: true), new("ping_inet", "Internet", Palette.Soft, Dashed: true, Peak: true), new("ping_gw", "Router", Palette.Muted, Peak: true)]),
                    new("Pérdida de paquetes", "%", [new("loss_srv", "Servidor", Palette.Net, Peak: true), new("loss_inet", "Internet", Palette.Soft, Dashed: true, Peak: true)]),
                    new("Tráfico", "Mb/s", [new("down", "Bajada", Palette.Net), new("up", "Subida", Palette.Soft, Dashed: true)], Decimals: 1),
                    new("Jitter de internet", "ms", [new("jitter_inet", "Jitter", Palette.Net)], Decimals: 1),
                ],
                [
                    new("Internet medio", "ping_inet", s => s.Avg, v => $"{N0(v)} ms", Palette.Net),
                    new("Internet p95", "ping_inet", s => s.P95, v => $"{N0(v)} ms", Palette.Net, "el 5 % peor"),
                    new("Peor internet", "ping_inet", s => s.Max, v => $"{N0(v)} ms", Palette.Neg),
                    new("Router medio", "ping_gw", s => s.Avg, v => $"{N1(v)} ms", Palette.Net, "tu Wi‑Fi o cable"),
                    new("Peor router", "ping_gw", s => s.Max, v => $"{N0(v)} ms", Palette.Neg),
                    new("Servidor medio", "ping_srv", s => s.Avg, v => $"{N0(v)} ms", Palette.Net, "con juego"),
                    new("Pérdida máx.", "loss_inet", s => s.Max, v => $"{N1(v)} %", Palette.Warn, "de internet"),
                    new("Jitter medio", "jitter_inet", s => s.Avg, v => $"{N1(v)} ms", Palette.Net),
                ]);
            case Area.Gpu:
                return (
                [
                    new("Temperatura", "°C", [new("gpu_temp", "GPU", Palette.Gpu), new("gpu_hot", "Punto caliente", Palette.Warn, Dashed: true)], Min: null),
                    new("Carga", "%", [new("gpu_load", "Carga", Palette.Gpu)]),
                    new("Consumo", "W", [new("gpu_power", "Consumo", Palette.Gpu)]),
                    new("Reloj", "MHz", [new("gpu_clock", "Reloj", Palette.Gpu)]),
                    new("VRAM", "GB", [new("vram", "En uso", Palette.Gpu)], Decimals: 1),
                    new("Tiempo de GPU por frame", "ms", [new("gpu_busy", "GPU ocupada", Palette.Gpu), new("ft", "Frametime", Palette.Soft, Dashed: true)], Decimals: 1,
                        Empty: "Sin juego en primer plano en este periodo."),
                ],
                [
                    new("Temp. media", "gpu_temp", s => s.Avg, v => $"{N0(v)} °C", Palette.Gpu),
                    new("Temp. máx.", "gpu_temp", s => s.Max, v => $"{N0(v)} °C", Palette.Neg),
                    new("Punto caliente", "gpu_hot", s => s.Max, v => $"{N0(v)} °C", Palette.Warn),
                    new("Carga media", "gpu_load", s => s.Avg, v => $"{N0(v)} %", Palette.Gpu),
                    new("Consumo medio", "gpu_power", s => s.Avg, v => $"{N0(v)} W", Palette.Gpu),
                    new("Consumo máx.", "gpu_power", s => s.Max, v => $"{N0(v)} W", Palette.Gpu),
                    new("VRAM máx.", "vram", s => s.Max, v => $"{N1(v)} GB", Palette.Gpu),
                    new("Ventilador máx.", "gpu_fan", s => s.Max, v => $"{N0(v)} rpm", Palette.Gpu),
                ]);
            case Area.Cpu:
                return (
                [
                    new("Temperatura", "°C", [new("cpu_temp", "CPU", Palette.Cpu)], Min: null),
                    new("Carga", "%", [new("cpu_load", "Media", Palette.Cpu), new("ccd0", "CCD0", Palette.Soft, Dashed: true), new("ccd1", "CCD1", Palette.Muted, Dashed: true)]),
                    new("Núcleo más cargado", "%", [new("core_max", "Medio", Palette.Cpu), new("core_max", "Peor tramo", Palette.Warn, Dashed: true, Peak: true)]),
                    new("Reloj", "MHz", [new("cpu_clock", "Reloj", Palette.Cpu)]),
                    new("Consumo", "W", [new("cpu_power", "Consumo", Palette.Cpu)]),
                    new("Drivers: DPC más largo", "ms", [new("dpc_long", "Peor tramo", Palette.Cpu, Peak: true)], Decimals: 2, Empty: "Se mide con un juego abierto."),
                ],
                [
                    new("Temp. media", "cpu_temp", s => s.Avg, v => $"{N0(v)} °C", Palette.Cpu),
                    new("Temp. máx.", "cpu_temp", s => s.Max, v => $"{N0(v)} °C", Palette.Neg),
                    new("Carga media", "cpu_load", s => s.Avg, v => $"{N0(v)} %", Palette.Cpu),
                    new("Núcleo top p95", "core_max", s => s.P95, v => $"{N0(v)} %", Palette.Warn, "el más cargado"),
                    new("Reloj medio", "cpu_clock", s => s.Avg, v => $"{N0(v)} MHz", Palette.Cpu),
                    new("Reloj máx.", "cpu_clock", s => s.Max, v => $"{N0(v)} MHz", Palette.Cpu),
                    new("Consumo medio", "cpu_power", s => s.Avg, v => $"{N0(v)} W", Palette.Cpu),
                    new("DPC más largo", "dpc_long", s => s.Max, v => $"{Palette.Num(v, 2)} ms", Palette.Neg, "un driver, de una vez"),
                ]);
            case Area.Ram:
                return (
                [
                    new("Memoria", "GB", [new("ram_used", "En uso", Palette.Ram), new("commit", "Comprometida", Palette.Soft, Dashed: true), new("commit_limit", "Límite", Palette.Muted, Dashed: true)], Decimals: 1),
                    new("Fallos duros", "/s", [new("faults", "Peor tramo", Palette.Ram, Peak: true), new("paging", "Con poca RAM", Palette.Warn, Peak: true)]),
                    new("Reparto", "GB", [new("standby", "En caché", Palette.Ram), new("modified", "Modificada", Palette.Soft, Dashed: true), new("free", "Libre", Palette.Muted)], Decimals: 1),
                    new("RAM del juego", "GB", [new("game_ram", "Juego", Palette.Ram)], Decimals: 1, Empty: "Sin juego en este periodo."),
                    new("Archivo de paginación", "GB", [new("pf_used", "En uso", Palette.Ram), new("pf_size", "Tamaño", Palette.Muted, Dashed: true)], Decimals: 1),
                    new("Comprimida", "GB", [new("compressed", "Comprimida", Palette.Ram)], Decimals: 2),
                ],
                [
                    new("En uso medio", "ram_used", s => s.Avg, v => $"{N1(v)} GB", Palette.Ram),
                    new("En uso máx.", "ram_used", s => s.Max, v => $"{N1(v)} GB", Palette.Ram),
                    new("Comprometida máx.", "commit", s => s.Max, v => $"{N1(v)} GB", Palette.Ram, "RAM + paginación pedida"),
                    new("Límite", "commit_limit", s => s.Max, v => $"{N1(v)} GB", Palette.Ram, "RAM + archivo de paginación"),
                    new("Paginación máx.", "pf_used", s => s.Max, v => $"{N1(v)} GB", Palette.Ram, "del archivo, en uso"),
                    new("Fallos duros máx.", "faults", s => s.Max, v => $"{N0(v)}/s", Palette.Ram, "leer archivos también cuenta"),
                    new("En caché mín.", "standby", s => s.Min, v => $"{N1(v)} GB", Palette.Ram, "si baja mucho, falta RAM"),
                    new("RAM del juego máx.", "game_ram", s => s.Max, v => $"{N1(v)} GB", Palette.Ram),
                ]);
            default:
                return (
                [
                    new("Lectura y escritura", "MB/s", [new("disk_read", "Lectura", Palette.Disk, Peak: true), new("disk_write", "Escritura", Palette.Soft, Dashed: true, Peak: true)], Decimals: 1),
                    new("Actividad", "%", [new("disk_busy", "Actividad", Palette.Disk)]),
                    new("Latencia", "ms", [new("disk_lat", "Peor tramo", Palette.Disk, Peak: true)], Decimals: 1),
                    new("Latencia por tipo", "ms", [new("disk_rlat", "Lectura", Palette.Disk), new("disk_wlat", "Escritura", Palette.Soft, Dashed: true)], Decimals: 1),
                    new("Cola de peticiones", "", [new("disk_queue", "Peor tramo", Palette.Disk, Peak: true)]),
                    new("Temperatura", "°C", [new("disk_temp", "Disco", Palette.Disk)], Min: null),
                ],
                [
                    new("Lectura media", "disk_read", s => s.Avg, v => $"{N1(v)} MB/s", Palette.Disk),
                    new("Lectura máx.", "disk_read", s => s.Max, v => $"{N0(v)} MB/s", Palette.Disk),
                    new("Escritura media", "disk_write", s => s.Avg, v => $"{N1(v)} MB/s", Palette.Disk),
                    new("Escritura máx.", "disk_write", s => s.Max, v => $"{N0(v)} MB/s", Palette.Disk),
                    new("Actividad media", "disk_busy", s => s.Avg, v => $"{N0(v)} %", Palette.Disk),
                    new("Latencia p95", "disk_lat", s => s.P95, v => $"{N1(v)} ms", Palette.Disk, "el 5 % más lento"),
                    new("Peor latencia", "disk_lat", s => s.Max, v => $"{N0(v)} ms", Palette.Neg),
                    new("Temp. máx.", "disk_temp", s => s.Max, v => $"{N0(v)} °C", Palette.Disk),
                ]);
        }
    }

    private static FrameworkElement Legend(Ln[] lines)
    {
        var l = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var ln in lines)
        {
            l.Children.Add(new Line { X1 = 0, X2 = 14, Y1 = 1, Y2 = 1, Stroke = Palette.Brush(ln.C), StrokeThickness = 2, StrokeDashArray = ln.Dashed ? [2.5, 1.5] : null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0) });
            l.Children.Add(Label(ln.Name, 12));
        }
        return l;
    }

    private async Task Load()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var d = await History.LiveHistory(_range);
            if (d is null) { Subline.Set("Sin conexión con el agente de Pulso."); return; }
            _d = d;
            if (_area == Area.Net && await History.NetLags(seconds: _range) is { } lags) _lags = lags;
            Render();
        }
        finally { _loading = false; }
    }

    private void Render()
    {
        if (_d is not { } d) return;
        for (var i = 0; i < _figs.Length; i++)
        {
            var f = _figs[i];
            _kpis[i].Set(d.Stats.TryGetValue(f.Key, out var st) ? f.Pick(st) : null, roll: true);
        }
        var clock = d.Seconds <= 900 ? "HH:mm:ss" : "HH:mm";
        string At(double s) => d.From.AddSeconds(s).ToString(clock);
        for (var i = 0; i < _charts.Length; i++)
        {
            var c = _charts[i];
            var (_, chart, empty) = _plots[i];
            var lines = c.Lines.Select(l => (l, V: l.Peak && d.Step > 1 ? d.Peak(l.Key) : d.Mean(l.Key))).ToList();
            var all = lines.SelectMany(x => x.V).Where(v => v is not null).Select(v => v!.Value).ToList();
            var none = all.Count == 0;
            empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            chart.Visibility = none ? Visibility.Hidden : Visibility.Visible;
            if (none) continue;
            double hi = all.Max(), lo = c.Min ?? Math.Floor(all.Min() * 0.9);
            hi = Math.Max(hi * 1.1, lo + 1);
            chart.Set(d.T, d.Seconds, lines.Select(x => new TimeChart.Line(x.V, x.l.C, x.l.Name, x.l.Dashed, Area: x.l == c.Lines[0] ? 0.18 : 0, Width: 1.6, Glow: x.l == c.Lines[0])), lo, hi, null, c.Unit);
            chart.XLabel = At;
            var dec = c.Decimals;
            chart.Tip = j => [$"`{At(d.T[j])}`", .. lines.Select(x => $"{x.l.Name} `{(x.V[j] is { } v ? Palette.Num(v, dec) + " " + c.Unit : "—")}`")];
        }
        switch (_area)
        {
            case Area.Net: RenderLags(d); break;
            case Area.Gpu: RenderGpu(d); break;
            case Area.Cpu: RenderCpu(d); break;
            case Area.Ram: RenderRam(d); break;
            case Area.Disk: RenderDisk(d); break;
        }
    }

    /// <summary>Rebuilt when what it says changes, and at most every 5 s (its bars spring in each time).</summary>
    private bool SideChanged(string key)
    {
        if (key == _sideKey && _sideBody.Child is not null) return false;
        if (_sideKey != "" && DateTime.UtcNow - _sideAt < TimeSpan.FromSeconds(5)) return false;
        _sideKey = key; _sideAt = DateTime.UtcNow;
        return true;
    }

    private static TextBlock Says(string text)
    {
        var t = Label(text, 13);
        t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 0, 0, 4);
        return t;
    }

    private void RenderGpu(LiveHistoryData d)
    {
        int B(int c) => d.Count("bound", c);
        int L(int c) => d.Count("gpu_limit", c);
        var key = string.Join(",", HwParts.Bounds.Select(b => Math.Round(100.0 * B(b.Code) / Math.Max(1, d.Total("bound")))))
            + "|" + string.Join(",", HwParts.GpuLimits.Select(b => Math.Round(100.0 * L(b.Code) / Math.Max(1, d.Total("gpu_limit")))));
        if (!SideChanged(key)) return;
        var st = new StackPanel();
        st.Children.Add(HwParts.Sub("Quién marca los FPS", first: true));
        st.Children.Add(HwParts.Rows(HwParts.Bounds, B, "del tiempo de juego"));
        st.Children.Add(Says(HwParts.BoundVerdict(B)));
        st.Children.Add(HwParts.Sub("Qué limita su reloj, con carga"));
        st.Children.Add(HwParts.Rows(HwParts.GpuLimits, L, "del tiempo con carga"));
        st.Children.Add(Says(HwParts.GpuVerdict(L, d.Stats.GetValueOrDefault("gpu_clock")?.Avg, d.InfoOf("gpu_clock_max"), d.Stats.GetValueOrDefault("gpu_power")?.Avg, d.InfoOf("gpu_power_limit"))));
        _side!.Meta = d.Total("bound") > 0 ? $"{Ui.Duration(d.Total("bound") / 60.0)} de juego" : "";
        _sideBody.Child = st;
    }

    private void RenderCpu(LiveHistoryData d)
    {
        var procs = d.Procs.Where(p => p.Avg >= 0.05).Select(p => (p.Name, p.Avg, p.Max, $"Pico de `{Palette.Num(p.Max, 0)} %` en un segundo · activo {(p.Seconds < 60 ? $"{p.Seconds} s" : Ui.Duration(p.Seconds / 60.0))}")).ToList();
        var says = CpuVerdict(d);
        var key = string.Join(",", procs.Take(7).Select(p => $"{p.Name}:{Math.Round(p.Avg)}")) + "|" + says;
        if (!SideChanged(key)) return;
        var st = new StackPanel();
        st.Children.Add(HwParts.Sub("Programas, en % de toda la CPU", first: true));
        st.Children.Add(HwParts.ProcRows(procs, 7, "Sin datos de programas en este periodo."));
        st.Children.Add(HwParts.Sub("Qué la limita"));
        foreach (var s in says.Split('\n')) st.Children.Add(Says(s));
        _side!.Meta = d.InfoOf("cpu_threads") is { } th ? $"{th:0} hilos" : "";
        _sideBody.Child = st;
    }

    private void RenderRam(LiveHistoryData d)
    {
        string Gb(double v) => $"{Palette.Num(v, v < 10 ? 2 : 1)} GB";
        var procs = d.Procs.Where(p => p.Ram > 0).OrderByDescending(p => p.Ram)
            .Select(p => (p.Name, p.Ram, p.RamMax, $"Comprometida, hasta `{Gb(p.Commit)}` · en uso `{(p.Seconds < 60 ? $"{p.Seconds} s" : Ui.Duration(p.Seconds / 60.0))}` del periodo")).ToList();
        var says = RamVerdict(d);
        var key = string.Join(",", procs.Take(7).Select(p => $"{p.Name}:{Math.Round(p.Ram, 1)}")) + "|" + says;
        if (!SideChanged(key)) return;
        var st = new StackPanel();
        st.Children.Add(HwParts.Sub("Programas, RAM propia de media", first: true));
        st.Children.Add(HwParts.ProcRows(procs, 7, "Sin datos de programas en este periodo.", Palette.Ram, Gb, "de RAM propia de media"));
        st.Children.Add(HwParts.Sub("Qué la limita"));
        foreach (var s in says.Split('\n')) st.Children.Add(Says(s));
        _side!.Meta = d.InfoOf("ram_total") is { } rt ? $"{rt:0} GB de RAM" : "";
        _sideBody.Child = st;
    }

    /// <summary>The memory in the period, a line each: RAM, commit against its limit, the paging file, reads from
    /// disk for want of RAM, compression.</summary>
    private static string RamVerdict(LiveHistoryData d)
    {
        var lines = new List<string>();
        var total = d.InfoOf("ram_total");
        if (d.Stats.GetValueOrDefault("ram_used") is { } u && total is > 0)
            lines.Add(u.Max >= total * 0.9 ? $"Rozó el límite de RAM: hasta {Palette.Num(u.Max, 1)} de {Palette.Num(total, 0)} GB. Windows empieza a mover memoria al disco."
                : $"RAM con margen: {Palette.Num(u.Avg, 1)} GB de media y {Palette.Num(u.Max, 1)} como mucho, de {Palette.Num(total, 0)}.");
        var commit = d.Stats.GetValueOrDefault("commit");
        var limit = d.Stats.GetValueOrDefault("commit_limit");
        if (commit is not null && limit is not null)
            lines.Add($"Comprometida, hasta {Palette.Num(commit.Max, 1)} GB de un límite de {Palette.Num(limit.Max, 1)} (RAM + paginación){(commit.Max >= limit.Max * 0.9 ? ": casi al límite." : ".")}");
        var files = (d.Notes.GetValueOrDefault("pf_path") ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => new PageFile(p, 0, 0, 0)).ToList();
        if (d.Stats.GetValueOrDefault("pf_size") is { } ps && files.Count > 0) files = [new PageFile(string.Join(", ", files.Select(f => f.Path)), ps.Max, 0, 0)];
        var pf = HwParts.PageFileText(d.Notes.GetValueOrDefault("pf_mode"), files, commit?.Max, limit?.Max);
        if (pf != "") lines.Add(pf + (d.Stats.GetValueOrDefault("pf_used") is { } pu ? $" En uso, hasta {Palette.Num(pu.Max, 1)} GB." : ""));
        if (d.Stats.GetValueOrDefault("faults") is { } hf && d.Stats.GetValueOrDefault("paging") is { } pg)
            lines.Add(pg.Max >= 300 ? $"Con poca RAM hubo que leer memoria del disco: hasta {Palette.Num(pg.Max, 0)} fallos duros por segundo. Puede dar tirones."
                : hf.Max >= 300 ? $"Hasta {Palette.Num(hf.Max, 0)} fallos duros por segundo, pero con RAM de sobra: eran programas leyendo archivos."
                : $"Apenas hubo que esperar al disco: {Palette.Num(hf.Avg, 0)} fallos duros por segundo de media.");
        if (d.Stats.GetValueOrDefault("compressed") is { Max: > 0.05 } cp)
            lines.Add($"Windows comprimía hasta {Palette.Num(cp.Max, 2)} GB para que cupiera más en la RAM.");
        return lines.Count == 0 ? "Sin datos de la memoria en este periodo." : string.Join("\n", lines);
    }

    private void RenderDisk(LiveHistoryData d)
    {
        string Mbs(double v) => $"{Palette.Num(v, v < 10 ? 2 : 0)} MB/s";
        var procs = d.Procs.Where(p => p.Read + p.Write > 0).OrderByDescending(p => p.Read + p.Write)
            .Select(p => (p.Name, p.Read + p.Write, 0.0, $"Lectura `{Mbs(p.Read)}` · escritura `{Mbs(p.Write)}` de media. Cuenta toda la lectura y escritura de archivos, también la servida desde la caché.")).ToList();
        var says = DiskVerdict(d);
        var key = string.Join(",", procs.Take(7).Select(p => $"{p.Name}:{Math.Round(p.Item2, 1)}")) + "|" + says;
        if (!SideChanged(key)) return;
        var st = new StackPanel();
        st.Children.Add(HwParts.Sub("Programas, lectura y escritura de media", first: true));
        st.Children.Add(HwParts.ProcRows(procs, 7, "Sin datos de programas en este periodo.", Palette.Disk, Mbs, "de lectura y escritura de media"));
        st.Children.Add(HwParts.Sub("Qué lo limita"));
        foreach (var s in says.Split('\n')) st.Children.Add(Says(s));
        _side!.Meta = string.Join(" · ", new[] { d.Notes.GetValueOrDefault("disk_kind"), d.Notes.GetValueOrDefault("disk_letters") }.Where(x => !string.IsNullOrEmpty(x)));
        _sideBody.Child = st;
    }

    /// <summary>The disk in the period, a line each: which, its space, latency, how busy, queue, heat and life.</summary>
    private static string DiskVerdict(LiveHistoryData d)
    {
        var lines = new List<string>();
        var name = d.Notes.GetValueOrDefault("disk_name");
        if (d.InfoOf("disk_free") is { } free && d.InfoOf("disk_total") is { } total and > 0)
            lines.Add($"{name ?? "El disco"}: libres {Palette.Num(free, 0)} de {Palette.Num(total, 0)} GB{(free / total < 0.1 ? ". Casi lleno: un SSD sin espacio libre escribe más lento." : ".")}");
        if (d.Stats.GetValueOrDefault("disk_lat") is { } lat)
            lines.Add(lat.P95 >= 20 ? $"Latencia alta: el 5 % peor de las peticiones tardó {Palette.Num(lat.P95, 0)} ms o más; si el juego cargaba algo entonces, tirón."
                : $"Latencia bien: {Palette.Num(lat.Avg, 1)} ms de media, el 5 % peor por debajo de {Palette.Num(lat.P95, 1)} ms.");
        if (d.Stats.GetValueOrDefault("disk_busy") is { } busy)
            lines.Add($"Actividad: {Palette.Num(busy.Avg, 0)} % de media{(d.Stats.GetValueOrDefault("disk_queue") is { Max: >= 4 } q ? $", con hasta {Palette.Num(q.Max, 0)} peticiones esperando a la vez" : "")}.");
        if (d.Stats.GetValueOrDefault("disk_temp") is { } t)
            lines.Add(d.InfoOf("disk_temp_warn") is { } warn && t.Max >= warn - 5 ? $"Llegó a {Palette.Num(t.Max, 0)} °C, cerca de su aviso ({Palette.Num(warn, 0)}): se frena para enfriarse."
                : $"Temperatura bien: hasta {Palette.Num(t.Max, 0)} °C.");
        if (d.InfoOf("disk_life") is { } life) lines.Add($"Vida que le queda, según el propio disco: {Palette.Num(life, 0)} %.");
        if (d.Procs.Where(p => p.Read + p.Write > 0).MaxBy(p => p.Read + p.Write) is { } top)
            lines.Add($"Lo que más lo usó: {HwParts.Pretty(top.Name)}, {Palette.Num(top.Read + top.Write, 1)} MB/s de media.");
        return lines.Count == 0 ? "Sin datos del disco en este periodo." : string.Join("\n", lines);
    }

    /// <summary>The CPU's limits in the period, a line each: one core at full (a game's main thread), heat, clocks
    /// against the top, the drivers.</summary>
    private static string CpuVerdict(LiveHistoryData d)
    {
        var lines = new List<string>();
        var core = d.Stats.GetValueOrDefault("core_max");
        var load = d.Stats.GetValueOrDefault("cpu_load");
        if (core is not null && load is not null)
            lines.Add(core.P95 >= 90 && load.Avg < 50
                ? d.Stats.ContainsKey("fps")
                    ? $"Un núcleo llegó al {Palette.Num(core.P95, 0)} % con la media en {Palette.Num(load.Avg, 0)} %: el juego depende de un hilo principal; ese es su límite, no la CPU entera."
                    : $"Un núcleo llegó al {Palette.Num(core.P95, 0)} % con la media en {Palette.Num(load.Avg, 0)} %: algún programa usaba un solo hilo a tope."
                : core.P95 >= 90 ? $"Iba cargada: media del {Palette.Num(load.Avg, 0)} % y un núcleo al {Palette.Num(core.P95, 0)} %."
                : $"Con margen: media del {Palette.Num(load.Avg, 0)} %, el núcleo más cargado al {Palette.Num(core.P95, 0)} % (p95).");
        if (d.Stats.GetValueOrDefault("cpu_temp") is { } t)
            lines.Add(t.Max >= 88 ? $"Llegó a {Palette.Num(t.Max, 0)} °C, cerca de su límite: ahí baja el reloj para no pasarse." : $"Temperatura bien: {Palette.Num(t.Avg, 0)} °C de media, {Palette.Num(t.Max, 0)} como mucho.");
        if (d.Stats.GetValueOrDefault("cpu_clock") is { } c && d.InfoOf("cpu_clock_max") is { } cm)
            lines.Add($"Reloj del núcleo más rápido: {Palette.Num(c.Avg, 0)} MHz de media, {Palette.Num(c.Max, 0)} como mucho (su tope, {Palette.Num(cm, 0)}).");
        if (d.Stats.GetValueOrDefault("dpc_long") is { } dpc)
            lines.Add(dpc.Max >= 1 ? $"Un driver ocupó un núcleo {Palette.Num(dpc.Max, 1)} ms seguidos (DPC): eso puede dar tirones. Qué driver, en Análisis › Causas de los tirones."
                : $"Drivers bien: el DPC más largo, {Palette.Num(dpc.Max, 2)} ms.");
        if (d.Procs.FirstOrDefault() is { } top)
            lines.Add($"Lo que más CPU usó: {HwParts.Pretty(top.Name)}, {Palette.Num(top.Avg, 1)} % de media (picos del {Palette.Num(top.Max, 0)} %).");
        return lines.Count == 0 ? "Sin datos de la CPU en este periodo." : string.Join("\n", lines);
    }

    private void RenderLags(LiveHistoryData d)
    {
        // each lag shaded on the ping chart, in its cause's colour when they all agree
        var spans = _lags.Select(l => (From: Math.Max(0, (l.Start - d.From).TotalSeconds), To: Math.Min(d.Seconds, (l.End - d.From).TotalSeconds)))
            .Where(s => s.To > s.From).ToList();
        _plots[0].Chart.Shade = spans;
        var causes = _lags.Select(l => l.Cause).Distinct().ToList();
        _plots[0].Chart.ShadeLabel = ("tirón", causes.Count == 1 ? NetLag.Tone(causes[0]) : Palette.Neg);
        var key = string.Join(",", _lags.Select(l => l.Id));
        if (key == _sideKey && _sideBody.Child is not null) return;
        _sideKey = key;
        _side!.Meta = _lags.Count == 0 ? "" : $"{_lags.Count} en este periodo";
        _sideBody.Child = new NetLagList(_lags, 8, showGame: true, "Ningún tirón de red en este periodo.");
    }

    protected override void Layout(double width) { _w = width; Arrange(); }

    private void Arrange()
    {
        Body.Children.Clear();
        var kc = _w >= 1140 ? Math.Min(8, _kpis.Count) : _w >= 630 ? 4 : 2;
        _kpiGrid = Columns(kc, 12, _kpis.Select(k => ((UIElement)k, 1)));
        Body.Children.Add(_kpiGrid);
        var cc = _w >= 900 ? 2 : 1;
        _rows = (_plots.Count + cc - 1) / cc;
        var charts = Columns(cc, 24, _plots.Select(p => ((UIElement)p.Card, 1)));
        charts.Margin = new Thickness(-12, 12, -12, 0);
        if (_side is not null && _w >= 1140)
        {
            // the reading in a column beside the charts, as tall as they are
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(charts);
            Detach(_side);
            _side.Margin = new Thickness(12, 12, 0, 24);
            SetColumn(_side, 1);
            row.Children.Add(_side);
            Body.Children.Add(row);
        }
        else
        {
            Body.Children.Add(charts);
            if (_side is not null) { Detach(_side); _side.Margin = new Thickness(0, 0, 0, 24); Body.Children.Add(_side); }
        }
        EnterOnce([.. _kpis, .. _plots.Select(p => (FrameworkElement)p.Card), .. _side is null ? Array.Empty<FrameworkElement>() : [_side]]);
        Dispatcher.BeginInvoke(Fit, DispatcherPriority.Loaded);
    }

    /// <summary>The charts share out the height the window has (none left empty under them); with too little, they keep
    /// a readable height and the page scrolls.</summary>
    private void Fit()
    {
        if (_plots.Count == 0 || _kpiGrid is not { ActualHeight: > 0 } kg || Scroll.ActualHeight <= 0 || _plots[0].Card.ActualHeight <= 0) return;
        var chrome = _plots[0].Card.ActualHeight - _plots[0].Chart.Height; // the card's title row and padding
        var free = Scroll.ActualHeight - kg.ActualHeight - 12 - Body.Margin.Bottom;
        var h = Math.Max(MinChart, Math.Floor(free / _rows - 24 - chrome));
        if (Math.Abs(h - _plots[0].Chart.Height) < 1) return;
        foreach (var p in _plots) p.Chart.Resize(h);
    }
}
