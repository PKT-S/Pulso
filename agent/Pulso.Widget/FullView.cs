using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// The «En vivo» page (once the web dashboard's Live view), native: the same six cards with the
/// same figures, words and motion. Laid out at the dashboard's own pixel sizes and scaled as a whole to the window:
/// a two-row cockpit when the widget is wide, four rows when it is tall (a portrait screen).
/// </summary>
public sealed class FullView : Grid
{
    private const double Stutter = 25;

    // ---- title row
    private readonly MarkView _mark = new() { Width = 30, Height = 30, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly SwapText _title = new(0, 12, 0.4) { FontSize = 26, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.None };
    private readonly StatusPill _rec = new();
    private readonly TextBlock _server = Ui.Text(13, Palette.Muted, Palette.Mono);
    /// <summary>Where the window puts the «En vivo / Análisis» switch.</summary>
    public readonly Border TabsSlot = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly SwapText _finding = new(0, 6, 0.28) { FontSize = 14, Foreground = Palette.Brush(Palette.Soft), FontFamily = Palette.Sans, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _cards = new();
    private static readonly Brush TitleGrad = TitleGradient();

    // ---- cards
    private readonly Card _ft = new(Palette.Frames, "Frametime"), _why = new(Why, "Por qué"), _net = new(Palette.Net, "Red"),
        _gpu = new(Palette.Gpu, "GPU"), _cpu = new(Palette.Cpu, "CPU"), _ram = new(Palette.Ram, "Memoria"), _disk = new(Palette.Disk, "Disco");
    private static readonly Color Why = Palette.Hex("#ff8aa0");

    // frametime
    private readonly TextBlock _fps = new() { Foreground = Palette.Brush(Palette.Text), FontFamily = Palette.Mono, FontWeight = FontWeights.Bold, Text = "—", LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly Roller _fpsRoll;
    private readonly StatusPill _verdict = new();
    private readonly Fig _low1 = new("1% low", "FPS", true), _low01 = new("0,1% low", "FPS", true), _ftAvg = new("Frametime medio", "ms", false, 2), _lat = new("Latencia", "ms", false, 1);
    private readonly WrapPanel _figs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly LineChart _ftChart = new() { Tone = Palette.Frames, Threshold = Stutter, WindowS = 10, YFloor = 5, Unit = "ms" };
    private readonly EmptyTrace _ftEmpty = new();
    private readonly Grid _ftChartBox = new();

    // why
    private readonly Val _gpuBusy = new(0, 13, " %", suffixMuted: false, suffixFont: Palette.Mono) { Foreground = Palette.Brush(Palette.Muted) };
    private readonly SwapText _bound = new(-12, 0, 0.25) { FontSize = 20, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, LineHeight = 28 };
    private readonly Tug _tug = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly Val _pacing = new(1, 13, " % estables", suffixMuted: false, suffixFont: Palette.Mono) { Foreground = Palette.Brush(Palette.Soft) };
    private readonly Meter _pacingMeter = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly PopNumber _stutters = new() { FontSize = 22, FontFamily = Palette.Mono, FontWeight = FontWeights.Bold, LineHeight = 28, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly FitStack _events = new() { Margin = new Thickness(-8, 4, -8, 0) };
    private readonly Dictionary<long, EventRow> _rows = [];
    private readonly Grid _noEvents = new();
    private readonly TextBlock _noEventsText = Ui.Text(13, Palette.Muted);
    private readonly Ellipse _noEventsDot = new() { Width = 6, Height = 6, Fill = Palette.Brush(Palette.Pos), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private bool _eventsSeeded;

    // net
    // the game server and the internet side by side, built alike: when only the server's line jumps, it is the server
    private readonly PingSide _srvSide = new("Servidor", dashed: false), _inetSide = new("Internet", dashed: true);
    private readonly Fig _router = new("Router", "ms", false), _down = new("Bajada", "Mb/s", false, 1), _up = new("Subida", "Mb/s", false, 1);
    private readonly TextBlock _netNote = Ui.Text(12, Palette.Muted);
    private readonly LineChart _pingChart = new() { Tone = Palette.Net, SecondTone = Palette.Soft, Threshold = 80, WindowS = 60, YFloor = 40, Unit = "ms" };

    // gpu
    private readonly Gauge _gpuTemp = new("Temperatura", "°C", 100, Palette.Gpu, 80, 87);
    private readonly Gauge _gpuLoad = new("Carga", "%", 100, Palette.Gpu) { Alarm = false };
    private readonly Gauge _vram = new("VRAM", "GB", 16, Palette.Gpu, 0.9, 0.95, 1) { RelativeThresholds = true };
    // the graphics clock: a gauge up to the card's own ceiling (read from the card; 3.000 MHz until it is known)
    private readonly Gauge _gpuClock = new("Reloj", "MHz", 3000, Palette.Gpu) { Alarm = false };
    // the CCD panel's twin: the last eight seconds of load and of power, and what (if anything) holds the card back
    private readonly BarGroups _gpuMap = new(Palette.Gpu) { Margin = new Thickness(-8, 0, -8, -8) };
    private readonly TextBlock _gpuText = Ui.Text(13, Palette.Text);
    private readonly Pill _gpuPill = new(true);
    private readonly DockPanel _gpuRow = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Queue<(double Load, double Power)> _gpuHist = new();
    private double _gpuHistAt;

    // cpu
    private readonly Gauge _cpuTemp = new("Temperatura", "°C", 100, Palette.Cpu, 80, 87);
    private readonly Gauge _cpuLoad = new("Carga", "%", 100, Palette.Cpu);
    private readonly Gauge _cpuPower = new("Consumo", "W", 162, Palette.Cpu);
    // the fastest core's clock, up to the CPU's top boost
    private readonly Gauge _cpuClock = new("Reloj", "MHz", 5700, Palette.Cpu) { Alarm = false };
    private readonly CcdMap _ccd = new() { Margin = new Thickness(-8, 0, -8, -8) };
    private readonly TextBlock _ccdText = Ui.Text(13, Palette.Text);
    private readonly Pill _ccdPill = new(true);
    private readonly DockPanel _ccdRow = new() { Margin = new Thickness(0, 8, 0, 0) };

    // ram: the same build as the disk card beside it (four gauges, a panel, a line with a pill)
    private readonly Gauge _ramGauge = new("En uso", "GB", 32, Palette.Ram, 0.85, 0.95, 1) { RelativeThresholds = true };
    private readonly Gauge _commitGauge = new("Comprometida", "GB", 41, Palette.Ram, 0.9, 0.97, 1) { RelativeThresholds = true };
    // the game's own RAM, with its peak as a notch on the ring
    private readonly Gauge _gameRam = new("Juego", "GB", 32, Palette.Ram, 0.6, 0.8, 1) { RelativeThresholds = true };
    // hard faults: the game's while it runs, the whole PC's otherwise; a warning only with RAM running short
    private readonly Gauge _faultGauge = new("Fallos duros", "/s", 500, Palette.Ram, 50, 300);
    private readonly RamBar _ramBar = new();
    private readonly UniformGrid _legend = new() { Columns = 3, Rows = 1, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Val[] _legendVals = [new(1, 13), new(1, 13), new(1, 13)];
    private readonly TextBlock _ramText = Ui.Text(13, Palette.Text);
    private readonly Pill _kitPill = new(true);
    private readonly DockPanel _ramRow = new() { Margin = new Thickness(0, 8, 0, 0) };

    // disk: the one the game runs from (without a game, Windows')
    private readonly Gauge _diskTemp = new("Temperatura", "°C", 90, Palette.Disk, 70, 80);
    private readonly Gauge _diskBusy = new("Actividad", "%", 100, Palette.Disk, 80, 95);
    private readonly Gauge _diskLat = new("Latencia", "ms", 10, Palette.Disk, 0.5, 0.8, 1) { RelativeThresholds = true };
    private readonly Gauge _diskSpace = new("Espacio", "GB", 2000, Palette.Disk, 0.9, 0.95) { RelativeThresholds = true, AlarmWord = "Casi lleno" };
    private readonly BarGroups _diskMap = new(Palette.Disk) { Margin = new Thickness(-8, 0, -8, -8) };
    private readonly TextBlock _diskText = Ui.Text(13, Palette.Text);
    private readonly Pill _diskPill = new(true);
    private readonly DockPanel _diskRow = new() { Margin = new Thickness(0, 8, 0, 0) };

    public enum Shape { Wide, Mid, Tall }
    private Shape _shape;
    private bool _compact, _laidOut;

    /// <summary>The scale the page is shown at: cached layers are drawn at it, so they stay sharp.</summary>
    public double CacheScale
    {
        set
        {
            foreach (var c in Cards) c.CacheScale = value;
            _ftChart.CacheScale = value; _pingChart.CacheScale = value;
        }
    }

    /// <summary>A card's title was clicked: its detail page.</summary>
    public event Action<DetailView.Area>? Open;

    public FullView()
    {
        _fpsRoll = new Roller(0, t => _fps.Text = t);
        Margin = new Thickness(16);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Children.Add(TitleRow());
        SetRow(_cards, 1);
        Children.Add(_cards);
        BuildFrametime(); BuildWhy(); BuildNet(); BuildGpu(); BuildCpu(); BuildRam(); BuildDisk();
        foreach (var c in Cards) c.ClipToBounds = true;
        foreach (var (card, area) in new[] { (_ft, DetailView.Area.Frames), (_why, DetailView.Area.Frames), (_net, DetailView.Area.Net), (_gpu, DetailView.Area.Gpu),
                                             (_cpu, DetailView.Area.Cpu), (_ram, DetailView.Area.Ram), (_disk, DetailView.Area.Disk) })
            card.Link(() => Open?.Invoke(area));
    }

    private Card[] Cards => [_ft, _why, _net, _gpu, _cpu, _ram, _disk];

    private static Brush TitleGradient()
    {
        // .grad-text: linear-gradient(100deg, #fff 20%, color-mix(frames 70%, #fff) 60%, #fff 90%)
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.42), EndPoint = new Point(1, 0.58) };
        g.GradientStops.Add(new GradientStop(Colors.White, 0.2));
        g.GradientStops.Add(new GradientStop(Palette.Hex("#8cbaff"), 0.6));
        g.GradientStops.Add(new GradientStop(Colors.White, 0.9));
        return Palette.Frozen(g);
    }

    internal static Grid Halo(UIElement content, Color c, double a)
    {
        var halo = new RadialGradientBrush { RadiusX = 0.5, RadiusY = 0.5 };
        halo.GradientStops.Add(new GradientStop(Palette.A(c, a), 0));
        halo.GradientStops.Add(new GradientStop(Palette.A(c, a * 0.4), 0.55));
        halo.GradientStops.Add(new GradientStop(Palette.A(c, 0), 1));
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        g.Children.Add(new Border { Background = Palette.Frozen(halo), Margin = new Thickness(-24, -12, -24, -12), IsHitTestVisible = false });
        g.Children.Add(content);
        return g;
    }

    /// <summary>A label on the left, anything on the right.</summary>
    private static DockPanel Pair(UIElement left, UIElement right, double top = 0)
    {
        var d = new DockPanel { LastChildFill = true, Margin = new Thickness(0, top, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        if (right is FrameworkElement fr) fr.Margin = new Thickness(8, 0, 0, 0);
        d.Children.Add(right); d.Children.Add(left);
        return d;
    }

    /// <summary>Live.tsx Rows / RamCard Line: a fixed-height row with a rule on top, label left, value right.</summary>
    private static Grid Line(string label, UIElement value, double height, double labelSize = 13)
    {
        var g = new Grid { Height = height };
        g.Children.Add(Ui.Rule());
        var l = Ui.Text(labelSize, Palette.Muted, null, label);
        var d = Pair(l, value);
        d.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(d);
        return g;
    }

    /// <summary>One bar a second: the GPU's last eight seconds of load and of power (bars as a share of its power limit).</summary>
    private void GpuBars(double now, double? load, double? power, double? limit)
    {
        if (now - _gpuHistAt >= 1000 || _gpuHist.Count == 0)
        {
            _gpuHistAt = now;
            _gpuHist.Enqueue((load ?? 0, power ?? 0));
            while (_gpuHist.Count > 8) _gpuHist.Dequeue();
        }
        var cap = limit is > 0 ? limit.Value : Math.Max(1, _gpuHist.Max(h => h.Power));
        var pad = Enumerable.Repeat((0.0, 0.0), 8 - _gpuHist.Count);
        var hist = pad.Concat(_gpuHist).ToArray();
        _gpuMap.Set([
            new BarGroups.Group("Carga", load is { } l ? $"{Palette.Num(l, 0)} %" : "—", hist.Select(h => h.Item1 / 100).ToArray()),
            new BarGroups.Group("Consumo", power is { } p ? $"{Palette.Num(p, 0)} W" : "—", hist.Select(h => h.Item2 / cap).ToArray()),
        ]);
    }

    private static UniformGrid Gauges(params Gauge[] gs)
    {
        var u = new UniformGrid { Rows = 1, Columns = gs.Length };
        // they grow with the card (their text does not), up to 176 px
        foreach (var g in gs) { g.MaxWidth = g.MaxHeight = 176; g.Margin = new Thickness(2, 0, 2, 0); u.Children.Add(g); }
        // four gauges go 2 × 2 when a row of them would make each smaller than 112 px (the card has the height), or when
        // two rows make them bigger (a tall card)
        if (gs.Length == 4)
            u.SizeChanged += (_, e) =>
            {
                double w = e.NewSize.Width, h = e.NewSize.Height;
                var two = w / 4 < 112 || Math.Min(w / 2, h / 2 - 4) > Math.Min(w / 4, h);
                if (two == (u.Columns == 2)) return;
                u.Columns = two ? 2 : 4; u.Rows = two ? 2 : 1;
                // in two rows, room under the top ones for their warning word, clear of the ring below
                foreach (var g in gs) g.Margin = new Thickness(2, 0, 2, two ? 4 : 0);
            };
        return u;
    }

    // ------------------------------------------------------------------ building
    private DockPanel TitleRow()
    {
        var d = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 16), Height = 32 };
        _rec.Scale(30 / 26.0); _rec.TextFont = Palette.MonoMedium; _rec.Margin = new Thickness(14, 0, 0, 0);
        _server.Margin = new Thickness(14, 0, 0, 0);
        _finding.Margin = new Thickness(14, 0, 0, 0);
        foreach (UIElement e in new UIElement[] { _mark, _title, _rec, _server }) { DockPanel.SetDock(e, Dock.Left); d.Children.Add(e); }
        DockPanel.SetDock(TabsSlot, Dock.Right); TabsSlot.Margin = new Thickness(16, 0, 0, 0);
        d.Children.Add(TabsSlot);
        d.Children.Add(_finding);
        return d;
    }

    private void BuildFrametime()
    {
        _ft.Meta = "Últimos 10 s · cada frame"; _ft.MetaMono = true; _net.MetaMono = true;
        var label = Ui.Text(13, Palette.Muted, null, "FPS");
        var hero = new StackPanel();
        hero.Children.Add(label);
        hero.Children.Add(Halo(_fps, Palette.Frames, 0.26));
        var fpsRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        _verdict.Scale(30 / 26.0); _verdict.VerticalAlignment = VerticalAlignment.Bottom; _verdict.Margin = new Thickness(12, 0, 0, 6);
        fpsRow.Children.Add(hero); fpsRow.Children.Add(_verdict);
        _figs.Children.Add(fpsRow);
        foreach (var f in new[] { _low1, _low01, _ftAvg, _lat }) { f.Web(false); f.VerticalAlignment = VerticalAlignment.Bottom; _figs.Children.Add(f); }

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        legend.Children.Add(new Rectangle { Width = 14, Height = 2, RadiusX = 1, RadiusY = 1, Fill = Palette.Brush(Palette.Frames), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        legend.Children.Add(Ui.Text(12, Palette.Muted, null, "Tiempo por frame"));
        legend.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(Palette.Neg), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 8, 0) });
        legend.Children.Add(Ui.Text(12, Palette.Muted, null, $"Tirón (más de {Stutter:0} ms)"));

        _ftChartBox.Children.Add(_ftChart.Host(new Thickness(0))); _ftChartBox.Children.Add(_ftEmpty);
        _ftChartBox.MinHeight = 56;
        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_figs, Dock.Top); DockPanel.SetDock(legend, Dock.Bottom);
        d.Children.Add(_figs); d.Children.Add(legend); d.Children.Add(_ftChartBox);
        _ft.Body.Children.Add(d);
    }

    private void BuildWhy()
    {
        _why.Meta = "Último minuto";
        var top = new StackPanel();
        top.Children.Add(Pair(Ui.Text(13, Palette.Muted, null, "Cuello de botella"), _gpuBusy));
        _gpuBusy.Prefix = "GPU "; _gpuBusy.PrefixRun.FontFamily = Palette.Mono;
        top.Children.Add(_bound);
        top.Children.Add(_tug);
        var ends = Pair(Ui.Text(12, Palette.Muted, null, "esperando a la CPU"), Ui.Text(12, Palette.Muted, null, "GPU ocupada"), 4);
        top.Children.Add(ends);
        top.Children.Add(Pair(Ui.Text(13, Palette.Muted, null, "Ritmo de frames"), _pacing, 16));
        top.Children.Add(_pacingMeter);
        top.Children.Add(Pair(Ui.Text(13, Palette.Muted, null, "Tirones"), _stutters, 16));
        _stutters.Margin = new Thickness(8, 0, 0, 0);

        _noEvents.Children.Add(Ui.Rule());
        var ne = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 4) };
        ne.Children.Add(_noEventsDot); ne.Children.Add(_noEventsText);
        _noEvents.Children.Add(ne);

        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top); d.Children.Add(_events);
        _why.Body.Children.Add(d);
    }

    private void BuildNet()
    {
        var hero = new UniformGrid { Rows = 1, Columns = 2 };
        _srvSide.Margin = new Thickness(0, 0, 12, 0);
        hero.Children.Add(_srvSide); hero.Children.Add(_inetSide);

        var figs = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var f in new[] { _router, _down, _up }) { f.Web(true); f.Margin = new Thickness(0, 0, 8, 0); figs.Children.Add(f); }
        _netNote.Margin = new Thickness(0, 6, 0, 0);
        var top = new StackPanel();
        top.Children.Add(hero); top.Children.Add(figs); top.Children.Add(_netNote);
        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top); d.Children.Add(_pingChart.Host(new Thickness(0, 8, 0, 0)));
        _net.Body.Children.Add(d);
    }

    private readonly FanBadge _gpuFan = new(Palette.Gpu);
    // the cooler in the CPU card's header: the pump (a drop with its impeller) and the radiator's fans
    private readonly FanBadge _pump = new(Palette.Cpu, kind: FanSpin.Kind.Pump, unit: false), _cpuFan = new(Palette.Cpu);
    private readonly StackPanel _cooler = new() { Orientation = Orientation.Horizontal };

    private void BuildGpu()
    {
        // in the header: the card's fans; the hot spot is a notch on the temperature gauge; the clock is a fourth gauge
        _gpuFan.Scale(1.05);
        _gpu.HeadExtra(_gpuFan);
        // the same build as the CPU card: four gauges (temperature, load, clock, then VRAM), bars, and a line with a pill
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(_gpuMap);
        DockPanel.SetDock(_gpuPill, Dock.Right); _gpuPill.Margin = new Thickness(12, 0, 0, 0);
        _gpuRow.Children.Add(_gpuPill); _gpuRow.Children.Add(_gpuText);
        bottom.Children.Add(_gpuRow);
        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bottom, Dock.Bottom);
        d.Children.Add(bottom); d.Children.Add(Gauges(_gpuTemp, _gpuLoad, _gpuClock, _vram));
        _gpu.Body.Children.Add(d);
    }

    private void BuildCpu()
    {
        _pump.Scale(1.05); _cpuFan.Scale(1.05);
        _cpuFan.Margin = new Thickness(14, 0, 0, 0);
        _cooler.Children.Add(_pump); _cooler.Children.Add(_cpuFan);
        _cpu.HeadExtra(_cooler);
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(_ccd);
        DockPanel.SetDock(_ccdPill, Dock.Right); _ccdPill.Margin = new Thickness(12, 0, 0, 0);
        _ccdText.TextTrimming = TextTrimming.CharacterEllipsis; _ccdText.VerticalAlignment = VerticalAlignment.Center;
        _ccdRow.Children.Add(_ccdPill); _ccdRow.Children.Add(_ccdText);
        bottom.Children.Add(_ccdRow);
        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bottom, Dock.Bottom);
        d.Children.Add(bottom); d.Children.Add(Gauges(_cpuTemp, _cpuLoad, _cpuClock, _cpuPower));
        _cpu.Body.Children.Add(d);
    }

    /// <summary>A card's bottom: its panel, then a line of text with a pill on the right (the GPU's and CPU's build).</summary>
    private static StackPanel Bottom(UIElement panel, DockPanel row, Pill pill, TextBlock text)
    {
        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(panel);
        DockPanel.SetDock(pill, Dock.Right); pill.Margin = new Thickness(12, 0, 0, 0);
        text.TextTrimming = TextTrimming.CharacterEllipsis; text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(pill); row.Children.Add(text);
        bottom.Children.Add(row);
        return bottom;
    }

    private static DockPanel Build(StackPanel bottom, UniformGrid gauges)
    {
        var d = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bottom, Dock.Bottom);
        d.Children.Add(bottom); d.Children.Add(gauges);
        return d;
    }

    private void BuildRam()
    {
        // what the memory is made of (the part in use is the first gauge), as tall as the GPU's bars
        var panel = new StackPanel { Height = 58, Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(Ui.Text(13, Palette.Muted, null, "Reparto"));
        _ramBar.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(_ramBar);
        string[] names = ["Modificada", "En caché", "Libre"];
        for (var i = 0; i < 3; i++)
        {
            var sw = new Rectangle { Width = 8, Height = 8, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(RamBar.Colors0[i + 1]), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            if (i == 2) { sw.Stroke = Palette.Brush(Palette.Hex("#44444f")); sw.StrokeThickness = 1; }
            var l = new StackPanel { Orientation = Orientation.Horizontal };
            _legendVals[i].Margin = new Thickness(6, 0, 0, 0);
            l.Children.Add(sw); l.Children.Add(Ui.Text(12, Palette.Muted, null, names[i])); l.Children.Add(_legendVals[i]);
            _legend.Children.Add(l);
        }
        panel.Children.Add(_legend);
        _ram.Body.Children.Add(Build(Bottom(panel, _ramRow, _kitPill, _ramText), Gauges(_ramGauge, _commitGauge, _gameRam, _faultGauge)));
    }

    private void BuildDisk()
    {
        _disk.Body.Children.Add(Build(Bottom(_diskMap, _diskRow, _diskPill, _diskText), Gauges(_diskTemp, _diskBusy, _diskLat, _diskSpace)));
    }

    // ------------------------------------------------------------------ layout
    /// <summary>The page at the dashboard's breakpoints: two rows (12 columns) when wide, three when the window is
    /// about square (GPU and CPU side by side, memory across the bottom), four rows when tall;
    /// <paramref name="compact"/> is the 1280–1599 px desktop, packed tighter with the extras left out.</summary>
    public void Layout(Shape shape, bool compact)
    {
        if (_laidOut && shape == _shape && compact == _compact) return;
        _laidOut = true; _shape = shape; _compact = compact;
        _cards.Children.Clear(); _cards.RowDefinitions.Clear(); _cards.ColumnDefinitions.Clear();
        var gap = compact ? 12 : 16;
        _cards.Margin = new Thickness(-gap / 2.0);
        foreach (var c in Cards) { c.Web(compact); c.Margin = new Thickness(gap / 2.0); }

        void Put(Card c, int r, int col, int span) { SetRow(c, r); SetColumn(c, col); SetColumnSpan(c, span); _cards.Children.Add(c); }
        if (shape == Shape.Wide)
        {
            _cards.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.05, GridUnitType.Star) });
            _cards.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < 12; i++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Put(_ft, 0, 0, 6); Put(_why, 0, 6, 3); Put(_net, 0, 9, 3);
            Put(_gpu, 1, 0, 3); Put(_cpu, 1, 3, 3); Put(_ram, 1, 6, 3); Put(_disk, 1, 9, 3);
        }
        else if (shape == Shape.Mid)
        {
            foreach (var h in new[] { 1.1, 1, 1 }) _cards.RowDefinitions.Add(new RowDefinition { Height = new GridLength(h, GridUnitType.Star) });
            for (var i = 0; i < 12; i++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Put(_ft, 0, 0, 6); Put(_why, 0, 6, 3); Put(_net, 0, 9, 3);
            Put(_gpu, 1, 0, 6); Put(_cpu, 1, 6, 6); Put(_ram, 2, 0, 6); Put(_disk, 2, 6, 6);
        }
        else
        {
            foreach (var h in new[] { 1.15, 1, 1.15, 1.15 }) _cards.RowDefinitions.Add(new RowDefinition { Height = new GridLength(h, GridUnitType.Star) });
            for (var i = 0; i < 2; i++) _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Put(_ft, 0, 0, 2); Put(_why, 1, 0, 1); Put(_net, 1, 1, 1);
            Put(_gpu, 2, 0, 1); Put(_cpu, 2, 1, 1); Put(_ram, 3, 0, 1); Put(_disk, 3, 1, 1);
        }

        // 1280–1599 px: smaller FPS, no latency, no detail under each stutter, no RAM chart, one-column legend
        _fps.FontSize = compact ? 44 : 56; _fps.LineHeight = compact ? 46 : 56;
        _figs.Children.OfType<FrameworkElement>().ToList().ForEach(f => f.Margin = new Thickness(0, 0, compact ? 22 : 32, 4));
        _lat.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var r in _rows.Values) r.Compact = compact;
    }

    /// <summary>The cards spring into place one after another, as when the page opens.</summary>
    public void Enter()
    {
        var i = 0;
        foreach (var c in Cards) Ui.Enter(c, 0.05 + i++ * 0.07);
    }

    // ------------------------------------------------------------------ data
    public void Update(Snapshot snap)
    {
        var r = snap.Raw;
        var game = r.O("game");
        var g = game.Is() ? game : default;
        var hasGame = g.Is();
        var now = r.N("now") ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var events = r.A("events").Take(8).ToList();
        var stutters60 = (int)(r.N("stutters60") ?? 0);
        var gpuBusy = r.N("gpuBusy");
        var cpuBound = gpuBusy is < 0.85;
        var fps = r.N("fps");

        // ---- title
        _title.Set(hasGame ? g.S("name") ?? "Juego" : "En vivo", hasGame ? TitleGrad : Palette.Brush(Palette.Text));
        if (!hasGame) _rec.Show("En espera", Palette.Muted, ripple: false);
        else if (g.B("recording")) _rec.Show($"Grabando · {Ui.Duration((now - (g.N("sessionStart") ?? now)) / 60000)}" + (ExperimentText.Of(r) is { } ex ? $" · {ex}" : ""), Palette.Neg);
        else _rec.Show("Detectando…", Palette.Warn);
        var net = r.O("net");
        var server = net.S("server");
        _server.Text = server is null ? "" : $"servidor {server}";
        _server.Visibility = server is null ? Visibility.Collapsed : Visibility.Visible;
        _finding.Set(Finding(g, hasGame, stutters60, gpuBusy, events));

        // ---- frametime
        var recent = events.Count > 0 && now - (events[0].N("at") ?? 0) < 10_000;
        if (!hasGame || fps is null) _verdict.Show(null, Palette.Pos);
        else if (snap.Background) _verdict.Show("En pausa", Palette.Muted, ripple: false);
        else if (recent) _verdict.Show("Tirones", Palette.Neg);
        else if (r.N("pacing") is < 0.95) _verdict.Show("Irregular", Palette.Warn);
        else _verdict.Show("Fluido", Palette.Pos);
        _fpsRoll.Set(fps);
        _low1.Set(r.N("low1"), fps is > 0 && r.N("low1") is { } l1 ? l1 / fps : null);
        _low01.Set(r.N("low01"), fps is > 0 && r.N("low01") is { } l01 ? l01 / fps : null);
        _ftAvg.Set(r.N("frametime"));
        // with NVIDIA Reflex the game reports its whole PC latency (input to screen); otherwise, from frame start to screen
        var pcl = r.N("pcLatency");
        _lat.Label = pcl is null ? "Latencia" : "Latencia de PC";
        _lat.Set(pcl ?? r.N("latency"));
        _ftChart.PushFrames(snap.Pid, snap.Frames);
        var showChart = hasGame && _ftChart.HasData;
        _ftChart.Visibility = showChart ? Visibility.Visible : Visibility.Hidden;
        _ftEmpty.Visibility = showChart ? Visibility.Collapsed : Visibility.Visible;
        _ftEmpty.Hint.Text = hasGame ? "Esperando frames…" : "Abre un juego y aquí verás el tiempo de cada frame, en directo.";

        // ---- why
        _gpuBusy.Set(gpuBusy is null ? null : gpuBusy * 100);
        _bound.Set(gpuBusy is null ? "—" : $"Limita la {(cpuBound ? "CPU" : "GPU")}",
            Palette.Brush(gpuBusy is null ? Palette.Muted : cpuBound ? Palette.Cpu : Palette.Gpu), gpuBusy is null ? "none" : cpuBound ? "cpu" : "gpu");
        _tug.Set(gpuBusy);
        var pacing = r.N("pacing");
        _pacing.Set(pacing is null ? null : pacing * 100);
        _pacingMeter.Set((pacing ?? 0) * 100, 100, pacing is < 0.95 ? Palette.Warn : Palette.Pos);
        _stutters.Set(hasGame ? stutters60.ToString(Palette.Es) : "—", Palette.Neg);
        UpdateEvents(events, now, hasGame);

        // ---- net
        var quiet = server is not null && net.O("serverAnswersPing").ValueKind == JsonValueKind.False;
        var srvHist = net.Nums("serverHistory");
        var withServer = server is not null && !quiet && srvHist.Length > 0;
        // on Wi‑Fi, its signal first: «Wi‑Fi 78 % · servidor …»
        var wifi = net.S("link") == "wifi" && net.N("wifiSignal") is { } ws ? $"Wi‑Fi {Palette.Num(ws, 0)} %{(net.N("wifiChannel") is { } ch ? $" (canal {ch})" : "")} · " : "";
        _net.Meta = wifi + (server is not null ? $"servidor {server}" : "internet 1.1.1.1");
        _srvSide.Set(withServer ? net.N("serverPing") : null, net.N("serverJitter"), net.N("serverLoss"),
            server is null ? (hasGame ? "buscando el servidor del juego…" : "con un juego abierto") : quiet ? "no responde al ping" : null);
        _inetSide.Set(net.N("internetPing") ?? net.N("ping"), net.N("internetJitter"), net.N("internetLoss"), null);
        _inetSide.Dashed = withServer; // the dashed line in the chart is internet's only while the server's is drawn too
        _router.Set(net.N("gatewayPing")); _down.Set(net.N("down")); _up.Set(net.N("up"));
        var lags = (int)(net.N("serverLags") ?? 0);
        var (note, tone) = quiet ? ($"El servidor ({server}) no responde al ping: solo se mide internet", Palette.Muted)
            : net.B("serverLagging") ? ("El servidor va a tirones ahora mismo; tu internet va bien", Palette.Warn)
            : lags > 0 ? ($"El servidor ha dado {lags} {(lags == 1 ? "tirón" : "tirones")} en esta partida (con tu internet bien)", Palette.Muted)
            : ("", Palette.Muted);
        _netNote.Text = note; _netNote.Foreground = Palette.Brush(tone);
        _netNote.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var inetHist = net.Nums("internetHistory");
        if (inetHist.Length == 0) inetHist = net.Nums("history");
        if (withServer) _pingChart.SetSeries(srvHist, inetHist); else _pingChart.SetSeries(inetHist);

        // ---- gpu
        var gpu = r.O("gpu");
        // the card and its driver: «RTX 4080 SUPER · driver 591.44»
        var gpuName = gpu.S("name")?.Replace("NVIDIA GeForce ", "") ?? "";
        _gpu.Note = gpu.S("driver") is { Length: > 0 } drv && gpuName != "" ? $"{gpuName} · driver {drv}" : gpuName;
        _gpuTemp.Set(gpu.N("temp")); _gpuLoad.Set(gpu.N("load"));
        var hot = gpu.N("hotspot");
        _gpuTemp.Marker = hot; _gpuTemp.Sub = hot is { } hv ? $"pico {Palette.Num(hv, 0)}" : null;
        if (gpu.N("clockMax") is { } cm && cm > 0) _gpuClock.Max = cm;
        _gpuClock.Set(gpu.N("clock"));
        var vt = gpu.N("vramTotal");
        _vram.Max = vt ?? 16; _vram.LabelOverride = vt is { } v0 ? $"VRAM de {Palette.Num(v0, 0)}" : "VRAM";
        _vram.Set(gpu.N("vram"));
        var pl = gpu.N("powerLimit");
        GpuBars(now, gpu.N("load"), gpu.N("power"), pl);
        var lim = gpu.S("limit");
        (_gpuText.Text, var pill, var kind) = lim switch
        {
            "Ninguno" => ("Sin límites: la GPU va libre", "Libre", Pill.Kind.Pos),
            "Temperatura" => ("La temperatura está frenando la GPU", "Temperatura", Pill.Kind.Warn),
            "Potencia" => ("El límite de consumo está frenando la GPU", "Consumo", Pill.Kind.Warn),
            "Hardware" => ("El hardware está frenando la GPU", "Hardware", Pill.Kind.Warn),
            _ => ("Sin datos de lo que limita la GPU", (string?)null, Pill.Kind.Pos),
        };
        _gpuPill.Set(pill, kind);
        var gfan = gpu.N("fanRpm");
        _gpuFan.Set(gfan, gfan is null ? null : gfan == 0 ? "Ventiladores de la GPU parados: se paran solos en reposo" : $"Ventiladores de la GPU: {Palette.Num(gfan, 0)} rpm{(gpu.N("fanPct") is { } gp ? $" ({Palette.Num(gp, 0)} %)" : "")}");
        _gpuFan.Visibility = gfan is null ? Visibility.Collapsed : Visibility.Visible;

        // ---- cpu
        var cpu = r.O("cpu");
        var elevated = r.O("agent").B("elevated");
        _cpu.Note = cpu.S("name")?.Replace("AMD ", "") ?? "";
        var heads = CoolerFans.Read(cpu);
        var (pump, fan) = CoolerFans.Pick(heads);
        var tip = CoolerFans.Tip(heads);
        _pump.Set(pump?.Rpm, tip); _cpuFan.Set(fan?.Rpm, tip);
        _pump.Visibility = pump is null ? Visibility.Collapsed : Visibility.Visible;
        _cpuFan.Visibility = fan is null ? Visibility.Collapsed : Visibility.Visible;
        _cpuFan.Margin = new Thickness(pump is null ? 0 : 14, 0, 0, 0);
        var cores = cpu.Nums("cores");
        var ct = cpu.N("temp");
        _cpuTemp.LabelOverride = ct is null && !elevated ? "requiere admin." : null;
        _cpuTemp.Set(ct);
        _cpuLoad.Set(cores.Length > 0 ? cores.Average(c => c ?? 0) : null);
        var cp = cpu.N("power");
        _cpuPower.LabelOverride = cp is null && !elevated ? "requiere admin." : null;
        _cpuPower.Set(cp);
        if (cpu.N("clockMax") is { } ccm && ccm > 0) _cpuClock.Max = ccm;
        _cpuClock.Set(cpu.N("clock"));
        var ccds = (int)(cpu.N("ccds") ?? 1);
        var vcache = cpu.N("vcacheCcd") is { } vc ? (int)vc : (int?)null;
        var gameCcd = hasGame && cpu.N("gameCcd") is { } gc ? (int)gc : (int?)null;
        _ccd.Set(cores, ccds, vcache, gameCcd);
        CcdVerdict(g, hasGame, ccds, vcache, gameCcd);
        // Temperature, clock and power come from the CPU's own registers: the agent needs administrator and the PawnIO
        // driver for them. Without either, the card says which one is missing instead of three bare «—».
        var pawn = r.O("agent").B("pawnIo");
        if (ct is null && (!elevated || !pawn))
        {
            _ccdRow.Visibility = Visibility.Visible;
            _ccdText.Text = !elevated ? "Abre Pulso como administrador para ver la CPU"
                : "Instala PawnIO (pawnio.eu) para ver la CPU";
            _ccdText.ToolTip = !elevated ? "La temperatura, el reloj y el consumo de la CPU necesitan el agente como administrador: cierra Pulso, ábrelo desde el menú Inicio y acepta el permiso de Windows."
                : "La temperatura, el reloj y el consumo de la CPU se leen con el driver PawnIO (también los ventiladores de la placa). Instálalo desde pawnio.eu: Pulso lo detecta solo en unos segundos.";
            _ccdPill.Set(!elevated ? "Sin admin." : "Sin PawnIO", Pill.Kind.Warn);
        }
        else _ccdText.ToolTip = null;

        // ---- ram and disk
        UpdateRam(r.O("ram"), hasGame);
        UpdateDisk(r.O("disk"), g, hasGame);
    }

    private static string Finding(JsonElement g, bool hasGame, int stutters60, double? gpuBusy, List<JsonElement> events)
    {
        if (!hasGame) return "Pulso empieza a grabar solo cuando un juego lleva 15 s en primer plano a pantalla completa.";
        if (!g.B("recording")) return $"Detectando {g.S("name")}: la sesión se grabará en unos segundos.";
        string? bound = gpuBusy is null ? null : gpuBusy < 0.85 ? "la CPU" : "la GPU";
        if (stutters60 == 0 || events.Count == 0) return $"Fluido: ningún tirón en el último minuto.{(bound is not null ? $" Limita {bound}." : "")}";
        var e = events[0];
        var cause = e.S("cause") ?? "Sin causa clara";
        var why = cause == "Sin causa clara" ? "sin causa clara" : $"causa probable: {Diagnosis.Low(cause)}";
        return $"{stutters60} {(stutters60 == 1 ? "tirón" : "tirones")} en el último minuto; el último ({Ms(e.N("ms"))} ms), {why}.";
    }

    private static string Ms(double? ms) => ms is { } m ? Palette.Num(m, m % 1 == 0 ? 0 : 1) : "—";

    private void UpdateEvents(List<JsonElement> events, double now, bool hasGame)
    {
        var keep = new HashSet<long>();
        var order = new List<UIElement>();
        foreach (var e in events.Take(4))
        {
            var id = (long)(e.N("id") ?? 0);
            keep.Add(id);
            if (!_rows.TryGetValue(id, out var row))
            {
                row = new EventRow(Ms(e.N("ms")), e.S("cause") ?? "", e.S("detail") ?? "") { Compact = _compact };
                _rows[id] = row;
                if (_eventsSeeded) row.Arrive();
            }
            row.Ago = Ui.Ago(now - (e.N("at") ?? now));
            order.Add(row);
        }
        foreach (var id in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(id);
        if (events.Count == 0)
        {
            _noEventsText.Text = hasGame ? "Ningún tirón todavía." : "Sin juego, sin tirones que vigilar.";
            _noEventsDot.Visibility = hasGame ? Visibility.Visible : Visibility.Collapsed;
            order.Add(_noEvents);
        }
        _eventsSeeded = true;
        var same = order.Count == _events.Children.Count;
        for (var i = 0; same && i < order.Count; i++) same = ReferenceEquals(order[i], _events.Children[i]);
        if (same) return;
        _events.Children.Clear();
        foreach (var o in order) _events.Children.Add(o);
    }

    private void CcdVerdict(JsonElement g, bool hasGame, int ccds, int? vcache, int? gameCcd)
    {
        _ccdRow.Visibility = ccds < 2 ? Visibility.Collapsed : Visibility.Visible;
        if (ccds < 2) return;
        var exe = g.S("exe") ?? g.S("name") ?? "El juego";
        if (!hasGame) { _ccdText.Text = "Sin juego: carga repartida"; _ccdPill.Set(null, Pill.Kind.Pos); return; }
        if (gameCcd is null) { _ccdText.Text = $"{exe} reparte la carga entre los dos CCD"; _ccdPill.Set(null, Pill.Kind.Pos); return; }
        _ccdText.Text = $"{exe} corre sobre todo en el CCD{gameCcd}{(gameCcd == vcache ? " (V-Cache)" : "")}";
        if (vcache is null) _ccdPill.Set(null, Pill.Kind.Pos);
        else if (gameCcd == vcache) _ccdPill.Set("Correcto", Pill.Kind.Pos);
        else _ccdPill.Set("Sin V-Cache", Pill.Kind.Warn);
    }

    private static readonly Dictionary<string, string> Names = new() { ["Memory Compression"] = "Compresión de memoria (Windows)", ["MsMpEng.exe"] = "Microsoft Defender" };
    private static string Pretty(string n) => Names.TryGetValue(n, out var p) ? p : n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;

    private void UpdateRam(JsonElement ram, bool hasGame)
    {
        var total = ram.N("total");
        var used = ram.N("used");
        var mods = ram.A("modules").ToList();
        var kit = Kit(mods);
        var size = kit.Line ?? (total is { } t0 ? $"{Palette.Num(t0, 0)} GB" : "");
        _ram.Note = RamModel(kit.Maker, kit.Part) is { } model ? $"{model} · {size}" : size;

        // in use, and where it went in the last two minutes
        _ramGauge.Max = total ?? 32;
        _ramGauge.LabelOverride = total is { } t1 ? $"En uso de {Palette.Num(t1, 0)}" : "En uso";
        _ramGauge.Set(used);
        var hist = ram.Nums("history").Where(v => v is not null).Select(v => v!.Value).ToArray();
        var trend = hist.Length >= 30 ? hist[^1] - hist[0] : (double?)null;
        _ramGauge.Sub = trend is not { } tr ? null : Math.Abs(tr) < 0.2 ? "estable" : $"{Ui.Signed(tr, 1)} en 2 min";
        var commit = ram.N("commit"); var limit = ram.N("commitLimit");
        _commitGauge.Max = limit ?? 41;
        _commitGauge.Set(commit);

        double?[] parts = [used, ram.N("modified"), ram.N("standby"), ram.N("free")];
        _ramBar.Set(parts);
        for (var i = 0; i < 3; i++) _legendVals[i].Set(parts[i + 1]);

        // the game: its RAM (its peak as the notch), and whether it pages
        var gm = ram.O("game");
        var game = hasGame && gm.Is();
        var gb = game ? gm.N("gb") : null;
        var peak = game ? gm.N("peak") : null;
        _gameRam.Max = total ?? 32;
        _gameRam.Set(gb);
        _gameRam.Marker = peak;
        _gameRam.Sub = !game ? "sin juego" : peak is { } pk ? $"pico {Palette.Num(pk, 1)}" : null;
        var hf = game ? gm.N("hardFaults") : ram.N("hardFaults");
        var tight = ram.B("tight") == true;
        _faultGauge.Calm = !tight;
        _faultGauge.Set(hf);
        _faultGauge.Sub = HwParts.FaultSub(hf, tight, game);

        // the line: the game's memory over time, or what to close when memory runs short
        _ramText.Foreground = Palette.Brush(Palette.Text);
        if (!game) _ramText.Text = HwParts.FaultText(hf, tight, ram.O("faultsTop").S("name")) ?? "Sin juego: memoria del PC";
        else
        {
            var h = gm.Nums("history").Select(x => x ?? 0).ToArray();
            var step = Math.Max(1, gm.N("step") ?? 10);
            var per = Math.Max(1, (int)Math.Round(600 / step));
            double? delta = h.Length > per * 2 ? h[^1] - h[^(1 + per)] : null;
            var rest = used is { } u && gb is { } gg ? $"resto del PC {Palette.Num(u - gg, 1)} GB" : null;
            // also near the commit limit: there programs fail to get memory, even with RAM free
            var full = tight || (commit is { } cc && limit is > 0 && cc / limit.Value > 0.9);
            var other = ram.O("topOther");
            if (other.Is() && (other.N("gb") ?? 0) >= 0.5 && full)
            {
                var count = (int)(other.N("count") ?? 1);
                _ramText.Text = $"{Pretty(other.S("name") ?? "")} ocupa {Palette.Num(other.N("gb"), 1)} GB{(count > 1 ? $" ({count} procesos)" : "")}: ciérralo si notas tirones";
                _ramText.Foreground = Palette.Brush(Pill.WarnInk);
            }
            else if (delta is { } dl)
            {
                // half a gigabyte more in ten minutes: it does not stop growing (a leak, or a level that keeps loading)
                _ramText.Text = $"Juego: {Ui.Signed(dl, 2)} GB en 10 min";
                if (dl >= 0.5) _ramText.Foreground = Palette.Brush(Pill.WarnInk);
            }
            else _ramText.Text = "Juego: midiendo cuánto crece…";
            _ramText.ToolTip = (delta is >= 0.5 ? "El juego no deja de crecer\n" : "") + (rest is null ? _ramText.Text : $"{_ramText.Text}\nEl {rest}");
        }
        if (!game) _ramText.ToolTip = _ramText.Text;

        // the modules, and whether they run at the speed on the box
        _kitPill.ToolTip = mods.Count == 0 ? null : $"{(kit.Maker is null ? "" : kit.Maker + " ")}{kit.Part ?? ""}{(kit.KitSpeed is { } ks ? $" · kit de {Palette.Num(ks, 0)} MT/s" : "")}{(kit.Slow ? ". Actívalo en la BIOS (EXPO / XMP)." : "")}";
        if (kit.Slow) _kitPill.Set($"EXPO desactivado · {Palette.Num(kit.Speed, 0)} MT/s", Pill.Kind.Warn);
        else if (kit.Ok) _kitPill.Set($"A su velocidad · {Palette.Num(kit.Speed, 0)} MT/s", Pill.Kind.Pos);
        else _kitPill.Set(null, Pill.Kind.Pos);
    }

    private void UpdateDisk(JsonElement d, JsonElement g, bool hasGame)
    {
        if (!d.Is())
        {
            _disk.Note = "";
            foreach (var gg in new[] { _diskTemp, _diskBusy, _diskLat, _diskSpace }) gg.Set(null);
            _diskMap.Set([new BarGroups.Group("Lectura", "—", new double[8]), new BarGroups.Group("Escritura", "—", new double[8])]);
            _diskText.Text = "Sin datos del disco"; _diskPill.Set(null, Pill.Kind.Pos);
            return;
        }
        var name = d.S("name");
        var letters = d.S("letters") ?? "";
        _disk.Note = string.Join(" · ", new[] { name, letters }.Where(x => !string.IsNullOrEmpty(x)));
        var kind = d.S("kind");
        var temp = d.N("temp"); var warn = d.N("tempWarn");
        _diskTemp.Set(temp);
        _diskBusy.Set(d.N("busy"));
        _diskBusy.Sub = kind;
        _diskLat.Max = kind == "HDD" ? 50 : 10;
        _diskLat.Set(d.N("latency"));
        var total = d.N("total"); var free = d.N("free");
        _diskSpace.Max = total ?? 2000;
        _diskSpace.Set(total is { } t2 && free is { } f ? t2 - f : null);
        _diskSpace.Sub = free is { } f2 ? Size(f2) : null;

        // the last eight seconds of reads and writes, against the busiest second of the last two minutes
        var rh = d.Nums("readHistory").Select(v => v ?? 0).ToArray();
        var wh = d.Nums("writeHistory").Select(v => v ?? 0).ToArray();
        var cap = Math.Max(5, rh.Concat(wh).DefaultIfEmpty(0).Max());
        double[] Last8(double[] a) => [.. Enumerable.Repeat(0.0, Math.Max(0, 8 - a.Length)), .. a.TakeLast(8).Select(v => v / cap)];
        _diskMap.Set([
            new BarGroups.Group("Lectura", Rate(d.N("read")), Last8(rh)),
            new BarGroups.Group("Escritura", Rate(d.N("write")), Last8(wh)),
        ]);

        // the line: what the game reads; the pill: the disk's health
        if (!hasGame) _diskText.Text = "Sin juego: actividad del PC";
        else
        {
            var rd = d.N("gameRead"); var tot = d.N("gameReadTotal");
            _diskText.Text = rd is null ? "El juego: sin datos de lo que lee"
                : $"El juego lee {Rate(rd)}{(tot is { } tt ? $" · {Palette.Num(tt, tt < 10 ? 1 : 0)} GB en total" : "")}";
        }
        _diskText.ToolTip = _diskText.Text;
        var life = d.N("life");
        var hot = temp is { } tv && tv >= (warn ?? 70);
        if (hot) _diskPill.Set($"Caliente · {Palette.Num(temp, 0)} °C", Pill.Kind.Warn);
        else if (life is { } lf) _diskPill.Set(lf < 10 ? $"Desgastado · {Palette.Num(lf, 0)} %" : $"Salud {Palette.Num(lf, 0)} %", lf < 10 ? Pill.Kind.Neg : lf < 50 ? Pill.Kind.Warn : Pill.Kind.Pos);
        else _diskPill.Set(null, Pill.Kind.Pos);
        var facts = new List<string>();
        if (life is { } l2) facts.Add($"Vida restante: {Palette.Num(l2, 0)} %");
        if (d.N("written") is { } wr) facts.Add($"Escritos: {Palette.Num(wr, 1)} TB");
        if (d.N("hours") is { } hr) facts.Add($"Encendido: {Palette.Num(hr, 0)} h");
        if (kind is not null) facts.Add($"Tipo: {kind}");
        _diskPill.ToolTip = facts.Count == 0 ? null : string.Join("\n", facts);
    }

    private static string Rate(double? mb) => mb is not { } m ? "—" : m < 10 ? $"{Palette.Num(m, 1)} MB/s" : $"{Palette.Num(m, 0)} MB/s";
    private static string Size(double gb) => gb >= 1000 ? $"{Palette.Num(gb / 1000, gb >= 10_000 ? 0 : 1)} TB" : $"{Palette.Num(gb, 0)} GB";

    private record KitInfo(string? Line, bool Slow, bool Ok, double? Speed, double? KitSpeed, string? Part, string? Maker);

    /// <summary>The kit's name as sold, from its maker and part number (CMH32GX5M2B6000Z30 → «Corsair Vengeance RGB»);
    /// the part number itself when the line is not known.</summary>
    internal static string? RamModel(string? maker, string? part)
    {
        if (part is null) return maker;
        var p = part.ToUpperInvariant();
        string? line = maker switch
        {
            "Corsair" => p switch
            {
                _ when p.StartsWith("CMH") => "Vengeance RGB",
                _ when p.StartsWith("CMK") => p.Contains("X5") ? "Vengeance" : "Vengeance LPX",
                _ when p.StartsWith("CMW") => "Vengeance RGB Pro",
                _ when p.StartsWith("CMN") || p.StartsWith("CMG") => "Vengeance RGB RT",
                _ when p.StartsWith("CMT") => "Dominator Platinum RGB",
                _ when p.StartsWith("CMP") => "Dominator Titanium",
                _ when p.StartsWith("CMSX") => "Vengeance SODIMM",
                _ => null,
            },
            "G.Skill" => p switch
            {
                _ when p.Contains("TZ5NR") => "Trident Z5 Neo RGB",
                _ when p.Contains("TZ5N") => "Trident Z5 Neo",
                _ when p.Contains("TZ5R") || p.Contains("TZ5RK") || p.Contains("TZ5RS") => "Trident Z5 RGB",
                _ when p.Contains("TZ5CK") => "Trident Z5 CK",
                _ when p.Contains("TZ5") => "Trident Z5",
                _ when p.Contains("FX5") => "Flare X5",
                _ when p.Contains("RS5") => "Ripjaws S5",
                _ when p.Contains("RM5") => "Ripjaws M5",
                _ => null,
            },
            "Kingston" => p switch
            {
                _ when p.StartsWith("KF") && System.Text.RegularExpressions.Regex.IsMatch(p, @"C\d+R") => "Fury Renegade",
                _ when p.StartsWith("KF") => "Fury Beast",
                _ when p.StartsWith("KVR") => "ValueRAM",
                _ => null,
            },
            "Crucial" => p.StartsWith("CP") ? "Pro" : p.StartsWith("BL") ? "Ballistix" : null,
            _ => null,
        };
        return maker is null ? part : line is null ? $"{maker} {part}" : $"{maker} {line}";
    }

    private static KitInfo Kit(List<JsonElement> mods)
    {
        if (mods.Count == 0) return new(null, false, false, null, null, null, null);
        var sizes = mods.Select(m => m.N("gb") ?? 0).Distinct().ToList();
        var type = mods[0].S("type") ?? "";
        var speeds = mods.Select(m => m.N("configuredSpeed")).Where(v => v is not null).Select(v => v!.Value).ToList();
        double? sp = speeds.Count > 0 ? speeds.Min() : null;
        var kitSpeed = mods[0].N("kitSpeed");
        var line = (sizes.Count == 1 ? $"{mods.Count} × {Palette.Num(sizes[0], 0)} GB" : string.Join(" + ", mods.Select(m => Palette.Num(m.N("gb"), 0))) + " GB")
            + $" {type}";
        var slow = sp is not null && kitSpeed is not null && sp < kitSpeed - 100;
        var ok = sp is not null && kitSpeed is not null && !slow;
        return new(line, slow, ok, sp, kitSpeed, mods[0].S("part"), mods[0].S("maker"));
    }
}

/// <summary>One stutter in the «Por qué» list: its time in a red pill, its cause, how long ago, and the detail below.</summary>
public sealed class EventRow : Grid
{
    private readonly Border _box = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 7, 8, 7) };
    private readonly TextBlock _ago = Ui.Text(12, Palette.Muted, Palette.Mono);
    private readonly TextBlock _detail = Ui.Text(12, Palette.Muted);
    private readonly SolidColorBrush _bg = new(Color.FromArgb(0, 255, 93, 122));
    private readonly TranslateTransform _tt = new();
    private readonly ScaleTransform _sc = new(1, 1);
    private Spring? _in;

    public EventRow(string ms, string cause, string detail)
    {
        var pill = new Pill(false, mono: true);
        pill.Set($"{ms} ms", Pill.Kind.Neg);
        var c = Ui.Text(13, Palette.Text, Palette.SansMedium, cause);
        c.Margin = new Thickness(8, 0, 0, 0);
        var left = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(pill, Dock.Left);
        left.Children.Add(pill); left.Children.Add(c);
        var top = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_ago, Dock.Right); _ago.Margin = new Thickness(12, 0, 0, 0);
        top.Children.Add(_ago); top.Children.Add(left);
        _detail.Text = detail; _detail.Margin = new Thickness(0, 2, 0, 0);
        var sp = new StackPanel();
        sp.Children.Add(top); sp.Children.Add(_detail);
        _box.Child = sp;
        _box.Background = _bg;
        Children.Add(_box);
        Children.Add(Ui.Rule());
        ToolTip = detail;
        var g = new TransformGroup(); g.Children.Add(_sc); g.Children.Add(_tt);
        RenderTransform = g; RenderTransformOrigin = new Point(0.5, 0.5);
    }

    public string Ago { set { if (_ago.Text != value) _ago.Text = value; } }
    public bool Compact { set => _detail.Visibility = value ? Visibility.Collapsed : Visibility.Visible; }

    /// <summary>Slides in from the right, slightly small, on a red wash that fades over 1.8 s.</summary>
    public void Arrive()
    {
        _in = new Spring(360, 28, 0.001, p =>
        {
            _tt.X = 24 * (1 - p);
            _sc.ScaleX = _sc.ScaleY = 0.96 + 0.04 * p;
            Opacity = Math.Clamp(p * 1.4, 0, 1);
        });
        _in.Jump(0); _in.To(1);
        _bg.BeginAnimation(SolidColorBrush.ColorProperty, Motion.Rate(new System.Windows.Media.Animation.ColorAnimation(
            Color.FromArgb(56, 255, 93, 122), Color.FromArgb(0, 255, 93, 122), TimeSpan.FromSeconds(1.8))));
    }
}

/// <summary>One side of the network card (the game server or the internet): what it is, with the look of its line
/// in the chart; the ping, with bars and a word for it; jitter and loss, or why there is no ping.</summary>
public sealed class PingSide : StackPanel
{
    private readonly System.Windows.Shapes.Line _swatch = new() { X1 = 0, Y1 = 5, X2 = 16, Y2 = 5, Width = 16, Height = 10, StrokeThickness = 2, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Val _ping = new(0, 34, "ms", 17) { FontWeight = FontWeights.Bold, LineHeight = 40, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly SignalBars _bars = new() { Margin = new Thickness(10, 0, 0, 8) };
    private readonly TextBlock _sub = Ui.Text(12, Palette.Muted);
    private readonly Run _word = new() { FontFamily = Palette.SansSemi }, _rest = new();

    public PingSide(string name, bool dashed)
    {
        _swatch.Stroke = Palette.Brush(dashed ? Palette.Soft : Palette.Net);
        Dashed = dashed;
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(_swatch); head.Children.Add(Ui.Text(13, Palette.Muted, null, name));
        _ping.NumberRun.FontFamily = Palette.Mono;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(FullView.Halo(_ping, Palette.Net, 0.14)); row.Children.Add(_bars);
        _sub.TextTrimming = TextTrimming.CharacterEllipsis;
        _sub.Inlines.Add(_word); _sub.Inlines.Add(_rest);
        Children.Add(head); Children.Add(row); Children.Add(_sub);
    }

    /// <summary>Drawn as the chart draws it: solid, or dashed for the line beside the main one.</summary>
    public bool Dashed { set => _swatch.StrokeDashArray = value ? [1.5, 1.25] : null; }

    public void Set(double? ping, double? jitter, double? loss, string? why)
    {
        _ping.Set(ping);
        var q = ping is null ? 0 : ping < 30 ? 4 : ping < 60 ? 3 : ping < 100 ? 2 : 1;
        var (word, qc) = q switch { 4 => ("Excelente", Palette.Pos), 3 => ("Bueno", Palette.Net), 2 => ("Alto", Palette.Warn), 1 => ("Muy alto", Palette.Neg), _ => ("", Palette.Muted) };
        _bars.Set(q, qc);
        _word.Text = word; _word.Foreground = Palette.Brush(qc);
        _rest.Text = why ?? (ping is null ? "" : $" · jitter {Palette.Num(jitter, 1)} ms · {Palette.Num(loss ?? 0, 0)} % perdido");
    }
}
