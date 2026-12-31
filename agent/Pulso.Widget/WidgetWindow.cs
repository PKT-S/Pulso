using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pulso.Widget;

/// <summary>
/// A borderless, translucent, always-on-top window drawn like the dashboard (same fonts, cards, gauges and chart).
/// It never takes focus away from the game, stays out of Alt+Tab and the taskbar, and lays itself out for its shape:
/// a bar, wide, normal or tall (a portrait monitor). Behaviour (move, resize, menu) is in WidgetWindow.Chrome.cs.
/// </summary>
public sealed partial class WidgetWindow : Window
{
    private enum Mode { Bar, Band, Wide, Normal, Tall, Full }

    private readonly Settings _set = Settings.Load();
    private readonly bool _preview;
    private readonly CancellationTokenSource _cts = new();

    private readonly Border _shell = new();
    private readonly Grid _root = new();
    // Collapsed between flashes: a full-window element at opacity 0 is still composed on every frame.
    private readonly Border _flash = new() { IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed };
    private readonly StackPanel _offline = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

    // header
    private readonly MarkView _mark = new();
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _sub = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _titleBlock = new() { VerticalAlignment = VerticalAlignment.Center };

    // frames
    private readonly Card _framesCard = new(Palette.Frames, null);
    private readonly TextBlock _fpsLabel = new() { Text = "FPS" };
    private readonly TextBlock _fps = new() { Text = "—" };
    private readonly Roller _fpsRoll;
    private readonly StatusPill _pill = new();
    private readonly Fig _low1 = new("1% low", "FPS", true), _low01 = new("0,1% low", "FPS", true), _ft = new("Frametime", "ms", false, 1);
    private readonly FrameChart _chart = new();
    private BarLayout? _bar;
    private readonly FanBadge _gpuFanC = new(Palette.Gpu), _cpuFanC = new(Palette.Cpu);
    /// <summary>The frames card's row when it is stacked over the gauges, and its share with a game and without one (an
    /// empty chart gives its height to the gauges).</summary>
    private (RowDefinition Row, double Game, double Idle)? _framesRow;
    // text-shadow 0 0 32px rgba(91,156,255,.45), as a fixed soft light behind the number: a real blur would be
    // recomputed on the CPU at every change (it cost ~5–14 % of a core during a game)
    private readonly Border _fpsHalo = new() { IsHitTestVisible = false };
    private readonly Grid _fpsWrap = new();

    // system
    private readonly Gauge _gpuTemp = new("Temperatura", "°C", 100, Palette.Gpu, 80, 87);
    private readonly Gauge _gpuLoad = new("Carga", "%", 100, Palette.Gpu);
    private readonly Gauge _cpuTemp = new("Temperatura", "°C", 100, Palette.Cpu, 80, 87);
    private readonly Gauge _cpuLoad = new("Carga", "%", 100, Palette.Cpu);
    private readonly Gauge _ram = new("En uso", "GB", 32, Palette.Ram, 0.85, 0.95, 1) { RelativeThresholds = true };
    private readonly Gauge _ping = new("Ping", "ms", 150, Palette.Net, 60, 100);
    private readonly Card _gpuCard = new(Palette.Gpu, "GPU"), _cpuCard = new(Palette.Cpu, "CPU"), _ramCard = new(Palette.Ram, "RAM"), _netCard = new(Palette.Net, "Red");

    // the dashboard's «En vivo» page, when the widget is big enough for it
    private readonly FullView _full = new();
    private readonly ScaleTransform _fullScale = new(1, 1);
    private Snapshot? _last;
    private LiveClient? _client;

    private Mode _mode = (Mode)(-1);
    private double _scale = -1;
    private long _lastEvent = -1;

    public WidgetWindow(bool preview = false)
    {
        _preview = preview;
        _fpsRoll = new Roller(0, t => _fps.Text = t);
        Title = "Pulso";
        CoolerFans.Choice = _set.CpuFan;
        WindowStyle = WindowStyle.None;
        // An ordinary (not per-pixel transparent) window: only what changes is redrawn, so the animations cost next to
        // nothing. Windows 11 rounds its corners (see Chrome.cs); the menu's opacity uses whole-window alpha.
        AllowsTransparency = false;
        Background = Palette.Brush(Palette.Ground);
        ShowInTaskbar = false;
        // No system frame at all (no snap, no maximise): moving and resizing are done by hand (Chrome.cs).
        ResizeMode = ResizeMode.NoResize;
        MinWidth = 220; MinHeight = 70;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        FontFamily = Palette.Sans;
        Topmost = _set.Topmost;
        Width = _set.Width; Height = _set.Height;
        var area = SystemParameters.WorkArea;
        Left = double.IsNaN(_set.Left) ? area.Right - Width - 24 : _set.Left;
        Top = double.IsNaN(_set.Top) ? area.Top + 24 : _set.Top;
        if (Left > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40 || Top > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40
            || Left + Width < SystemParameters.VirtualScreenLeft + 40 || Top < SystemParameters.VirtualScreenTop - 10)
        { Left = area.Right - Width - 24; Top = area.Top + 24; } // off every screen (monitor unplugged)

        BuildShell();
        BuildPieces();
        InitMinimize();
        ContextMenu = BuildMenu();
        HookMouse();

        InitPages();
        SizeChanged += (_, _) => Relayout();
        Loaded += (_, _) =>
        {
            Relayout();
            Render(null);
            if (_preview && Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO") == "1") { Demo(); return; }
            if (Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO") == "live") { DemoLive(); return; }
            if (Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO") == "full") { DemoFull(); return; }
            var client = _client = new LiveClient(s => Dispatcher.InvokeAsync(() => Render(s)), ok => Dispatcher.InvokeAsync(() => SetOnline(ok)));
            _ = Task.Run(() => client.RunAsync(_cts.Token));
        };
        // Some games push other windows down: stay on top when anything else takes the foreground.
        Deactivated += (_, _) => { if (_set.Topmost && !_interactive) { Topmost = false; Topmost = true; } };
        Closing += (_, _) => { _cts.Cancel(); Undock(false); if (!_preview) Save(); };
        Closed += (_, _) => ForgetTray();
    }

    // ------------------------------------------------------------------ building
    /// <summary>The panel: the dashboard's ground with its ambient light, a hairline edge, and the stutter flash.</summary>
    private void BuildShell()
    {
        _shell.Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#131318"), Palette.Ground, 90));

        var layer = new Grid();
        var ambient = new Grid { IsHitTestVisible = false, CacheMode = new BitmapCache() }; // still: drawn once, not on every frame
        layer.Children.Add(ambient);
        // .ambient: soft fields of the frames and GPU colours behind everything
        Border Field(Color c, double a, Point at) => new()
        {
            IsHitTestVisible = false,
            Background = Palette.Frozen(new RadialGradientBrush(Palette.A(c, a), Palette.A(c, 0)) { Center = at, GradientOrigin = at, RadiusX = 0.6, RadiusY = 0.8 }),
        };
        ambient.Children.Add(Field(Palette.Frames, 0.10, new Point(0.1, 0)));
        ambient.Children.Add(Field(Palette.Gpu, 0.07, new Point(0.95, 1)));
        layer.Children.Add(_root);

        var offline = new TextBlock { Text = "Pulso no está en marcha", FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(Palette.Text), HorizontalAlignment = HorizontalAlignment.Center };
        _offline.Children.Add(offline);
        InitStart();
        layer.Children.Add(_offline);

        // .widget-flash: a red edge and inner glow that fades after each new stutter
        var inner = new RadialGradientBrush { RadiusX = 0.75, RadiusY = 0.75 };
        inner.GradientStops.Add(new GradientStop(Palette.A(Palette.Neg, 0), 0.55));
        inner.GradientStops.Add(new GradientStop(Palette.A(Palette.Neg, 0.30), 1));
        _flash.Background = Palette.Frozen(inner);
        _flash.BorderBrush = Palette.Brush(Palette.Neg, 0.8);
        layer.Children.Add(_flash);
        InitToast(layer);

        _shell.Child = layer;
        Content = _shell;
    }

    private void BuildPieces()
    {
        _title.FontFamily = Palette.Sans; _title.FontWeight = FontWeights.Bold; _title.Foreground = Palette.Brush(Palette.Text);
        _sub.FontFamily = Palette.Sans; _sub.Foreground = Palette.Brush(Palette.Muted);
        _titleBlock.Children.Add(_title); _titleBlock.Children.Add(_sub);

        _fpsLabel.FontFamily = Palette.Sans; _fpsLabel.Foreground = Palette.Brush(Palette.Muted);
        _fps.FontFamily = Palette.Mono; _fps.FontWeight = FontWeights.Bold; _fps.Foreground = Palette.Brush(Palette.Text);
        _fps.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _chart.EmptyText = "Abre un juego para ver los frames";
        var halo = new RadialGradientBrush { RadiusX = 0.5, RadiusY = 0.5 };
        halo.GradientStops.Add(new GradientStop(Palette.A(Palette.Frames, 0.26), 0));
        halo.GradientStops.Add(new GradientStop(Palette.A(Palette.Frames, 0.10), 0.55));
        halo.GradientStops.Add(new GradientStop(Palette.A(Palette.Frames, 0), 1));
        _fpsHalo.Background = Palette.Frozen(halo);
        _fpsWrap.Children.Add(_fpsHalo); _fpsWrap.Children.Add(_fps);

        // each area card holds a row of gauges (filled in by Relayout)
        static UniformGrid Row(int n) => new() { Rows = 1, Columns = n };
        _gpuCard.Body.Children.Add(Row(2));
        _cpuCard.Body.Children.Add(Row(2));
        _ramCard.Body.Children.Add(Row(1));
        _netCard.Body.Children.Add(Row(1));
        _gpuCard.HeadExtra(_gpuFanC, 8); _cpuCard.HeadExtra(_cpuFanC, 8);
    }

    // ------------------------------------------------------------------ data
    private void SetOnline(bool ok)
    {
        _offline.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        _root.Opacity = ok ? 1 : 0.12;
        if (!ok) { Motion.SetPlaying(false); OfflineSeen(); PassClicks(false); }
    }

    private void Render(Snapshot? s)
    {
        _last = s;
        Watch(s);
        // the red edge belongs to the live view: not over «Análisis» or a session
        if (s is { LastEventId: > 0 } && _lastEvent >= 0 && s.LastEventId != _lastEvent && _page == PageKind.Live && !Motion.Away) Flash();
        if (s is not null) _lastEvent = s.LastEventId;
        if (_mode == Mode.Full) { if (_page == PageKind.Live) _full.Update(s ?? new Snapshot()); else if (_page == PageKind.Analysis) _analysis?.Live(s); return; }
        if (_bar is not null) _bar.ChartOn = s?.Game is not null;
        if (_framesRow is { } fr)
        {
            var star = s?.Game is null ? fr.Idle : fr.Game;
            if (Math.Abs(fr.Row.Height.Value - star) > 0.001) fr.Row.Height = new GridLength(star, GridUnitType.Star);
        }
        var g = s?.Game;

        // Header: the game and what Pulso is doing with it; the latest stutter, named for 6 seconds.
        var showEvent = s is { LastEventAt: > 0, LastEventCause: not null } && g is not null && s.Now - s.LastEventAt < 6000;
        _title.Text = g ?? "Pulso";
        if (showEvent)
        {
            _sub.Text = $"Tirón de {s!.LastEventMs:0} ms · {s.LastEventCause!.ToLower(Palette.Es)}";
            _sub.Foreground = Palette.Brush(Palette.Neg);
        }
        else if (s is { Background: true } && g is not null)
        {
            _sub.Text = "En segundo plano · no cuenta tirones";
            _sub.Foreground = Palette.Brush(Palette.Muted);
        }
        else
        {
            _sub.Text = g is null ? "Esperando un juego" : (s!.Recording ? "Grabando sesión" + (ExperimentText.Of(s.Raw) is { } ex ? $" · {ex}" : "") : "Juego detectado")
                + (s!.Stutters60 > 0 ? $" · {s.Stutters60} {(s.Stutters60 == 1 ? "tirón" : "tirones")} en el último minuto" : "");
            _sub.Foreground = Palette.Brush(Palette.Muted);
        }
        // Verdict, as on the dashboard's status pill
        var recent = s is { LastEventAt: > 0 } && s.Now - s.LastEventAt < 10_000;
        if (g is null || s!.Fps is null) _pill.Show(null, Palette.Pos);
        else if (s.Background) _pill.Show("En pausa", Palette.Muted, ripple: false);
        else if (recent) _pill.Show("Tirones", Palette.Neg);
        else if (s.Pacing is < 0.95) _pill.Show("Irregular", Palette.Warn);
        else _pill.Show("Fluido", Palette.Pos);

        _fpsRoll.Set(s?.Fps);
        _fps.Foreground = Palette.Brush(s?.Fps is null ? Palette.Hex("#34343d") : Palette.Text);
        _fps.FontWeight = s?.Fps is null ? FontWeights.Normal : FontWeights.Bold;
        _fpsHalo.Visibility = s?.Fps is null ? Visibility.Hidden : Visibility.Visible;
        _low1.Set(s?.Low1, s is { Fps: > 0, Low1: not null } ? s.Low1 / s.Fps : null);
        _low01.Set(s?.Low01, s is { Fps: > 0, Low01: not null } ? s.Low01 / s.Fps : null);
        _ft.Set(s?.Frametime);

        _chart.EmptyText = g is null ? "Abre un juego para ver los frames" : "Esperando frames…";
        _chart.Push(s?.Pid ?? 0, s?.Frames ?? []);

        _gpuTemp.Set(s?.GpuTemp);
        _gpuLoad.Set(s?.GpuLoad);
        _cpuTemp.Set(s?.CpuTemp);
        _cpuLoad.Set(s?.CpuLoad);
        if (s?.RamTotal is > 0) { _ram.Max = s.RamTotal.Value; _ram.LabelOverride = $"de {s.RamTotal.Value:0} GB"; }
        _ram.Set(s?.RamUsed);
        // the game's own RAM, where the card is wide enough to say it
        _ramCard.Meta = s?.GameRam is { } gr && _mode is Mode.Normal or Mode.Tall ? $"Juego {Palette.Num(gr, 1)} GB" : "";
        _ping.Set(s?.Ping);

        // the fans in the card headers: the GPU's, and the CPU cooler's fans (or its pump when they cannot be told)
        var raw = s?.Raw ?? default;
        var gpu = raw.Is() ? raw.O("gpu") : default;
        var gfan = gpu.Is() ? gpu.N("fanRpm") : null;
        _gpuFanC.Set(gfan, gfan == 0 ? "Ventiladores de la GPU parados: se paran solos en reposo" : null);
        _gpuFanC.Visibility = gfan is null ? Visibility.Collapsed : Visibility.Visible;
        var heads = raw.Is() ? CoolerFans.Read(raw.O("cpu")) : [];
        var (pump, fan) = CoolerFans.Pick(heads);
        var shown = fan ?? pump;
        _cpuFanC.Set(shown?.Rpm, heads.Length > 0 ? CoolerFans.Tip(heads) : null);
        _cpuFanC.Visibility = shown is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Flash()
    {
        // @keyframes flash: 0 → 1 at 12 %, → 0 at 1.1 s, with the --spring easing
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(1.1) };
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.132)), Motion.Spring));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.1)), Motion.Spring));
        a.Completed += (_, _) => { if (_flash.Opacity <= 0.001) _flash.Visibility = Visibility.Collapsed; };
        _flash.Visibility = Visibility.Visible;
        Timeline.SetDesiredFrameRate(a, Motion.Hz); // not Motion.Rate: it is a light, not a movement, so it stays without animations too
        _flash.BeginAnimation(OpacityProperty, a);
    }

    // ------------------------------------------------------------------ layout
    /// <summary>Picks the arrangement for the window's shape and scales everything to its size.</summary>
    private void Relayout()
    {
        double w = Math.Max(1, ActualWidth - 2 * Margin0), h = Math.Max(1, ActualHeight - 2 * Margin0);

        // Big enough for the dashboard's page: laid out at its own pixel sizes (two rows from 1280 px wide, four rows on
        // a tall window) and scaled as a whole to the window.
        // Three designs: 1280 × 800 (two rows), 1280 × 1150 (three rows, for a window about as tall as it is wide) and
        // 1000 × 1550 (four rows); the window takes the one whose shape is nearest to its own.
        var r = w / h;
        var shape = r >= 1.33 ? FullView.Shape.Wide : r >= 0.85 ? FullView.Shape.Mid : FullView.Shape.Tall;
        var fs = shape switch
        {
            FullView.Shape.Wide => Math.Min(w / 1280, h / 800),
            FullView.Shape.Mid => Math.Min(w / 1280, h / 1150),
            _ => Math.Min(w / 1000, h / 1550),
        };
        if (fs >= 0.6)
        {
            // Never larger than its own size: on a big window the text stays as Windows sizes it and the page gets the
            // room instead (wider charts, bigger gauges, the extras of the 1600 px desktop).
            fs = Math.Min(fs, 1.0);
            var wasFull = _mode == Mode.Full;
            if (!wasFull)
            {
                foreach (var el in new FrameworkElement[] { _mark, _titleBlock, _fpsLabel, _fpsWrap, _pill, _low1, _low01, _ft, _chart, _framesCard, _gpuCard, _cpuCard, _ramCard, _netCard,
                             _gpuTemp, _gpuLoad, _cpuTemp, _cpuLoad, _ram, _ping, _minBtn })
                    Detach(el);
                _root.Children.Clear(); _root.RowDefinitions.Clear(); _root.ColumnDefinitions.Clear();
                _root.Margin = new Thickness(0);
                _root.Children.Add(_app);
                PagesEnteredFull();
            }
            _mode = Mode.Full; _scale = fs;
            _fullScale.ScaleX = _fullScale.ScaleY = fs;
            _full.Layout(shape, shape != FullView.Shape.Tall && w / fs < 1600);
            _full.CacheScale = fs;
            if (_current is not null) _current.CacheScale = fs;
            _flash.BorderThickness = new Thickness(2);
            if (!wasFull) { _full.Enter(); Render(_last); }
            return;
        }
        var fromFull = _mode == Mode.Full;
        if (fromFull) { PagesLeftFull(); _root.Children.Clear(); _mode = (Mode)(-1); }

        // Under 130 high it is a bar whatever its width (what does not fit is left out); very wide and still low, a band
        // of cards; then wide, normal and tall by shape.
        var mode = h < 130 ? Mode.Bar : w / h >= 3 ? Mode.Band : w / h >= 1.8 ? Mode.Wide : h / w >= 1.5 ? Mode.Tall : Mode.Normal;
        var s = mode switch
        {
            Mode.Bar => Math.Min(h / 84, Math.Max(w, 700) / 1000),
            Mode.Band => Math.Min(h / 190, w / 880),
            Mode.Wide => Math.Min(w / 780, h / 360),
            Mode.Tall => Math.Min(w / 320, h / 660),
            _ => Math.Min(w / 440, h / 500),
        };
        s = Math.Clamp(s, 0.55, 2.4);
        if (mode == _mode && Math.Abs(s - _scale) < 0.02) return;
        _mode = mode; _scale = s;
        Dispatcher.InvokeAsync(() => { if (_framesRow is { } fr) fr.Row.Height = new GridLength(_last?.Game is null ? fr.Idle : fr.Game, GridUnitType.Star); });
        if (fromFull) Dispatcher.InvokeAsync(() => Render(_last));

        // Everything is re-placed: take the pieces out of their old containers first.
        foreach (var el in new FrameworkElement[] { _mark, _titleBlock, _fpsLabel, _fpsWrap, _pill, _low1, _low01, _ft, _chart, _framesCard, _gpuCard, _cpuCard, _ramCard, _netCard,
                     _gpuTemp, _gpuLoad, _cpuTemp, _cpuLoad, _ram, _ping, _minBtn })
        {
            Detach(el);
            if (el.Clip == BarLayout.Hidden) el.Clip = null;
        }
        _root.Children.Clear(); _root.RowDefinitions.Clear(); _root.ColumnDefinitions.Clear();
        _framesCard.Body.Children.Clear();
        _bar = null; _framesRow = null;

        var gap = 10 * s;
        var pad = 12 * s;
        _root.Margin = new Thickness(pad, pad * 0.9, pad, pad);
        _flash.BorderThickness = new Thickness(2);

        // type and pieces at this size
        _mark.Width = _mark.Height = 28 * s; _mark.Margin = new Thickness(0, 0, 10 * s, 0); _mark.VerticalAlignment = VerticalAlignment.Center;
        _title.FontSize = 14.5 * s; _sub.FontSize = 11.5 * s; _sub.Margin = new Thickness(0, 1 * s, 0, 0);
        _fpsLabel.FontSize = 12 * s;
        var fpsSize = mode switch { Mode.Bar => 36, Mode.Band => 42, Mode.Tall => 46, _ => 52 } * s;
        _fps.FontSize = fpsSize; _fps.LineHeight = fpsSize * 1.02;
        _fpsHalo.Margin = new Thickness(-22 * s, -10 * s, -22 * s, -12 * s);
        _pill.Scale(s); _pill.Margin = new Thickness(12 * s, 0, 0, 6 * s); _pill.VerticalAlignment = VerticalAlignment.Bottom;
        foreach (var f in new[] { _low1, _low01, _ft }) { f.Scale(s); f.Margin = new Thickness(0, 0, 18 * s, 0); f.VerticalAlignment = VerticalAlignment.Bottom; }
        _chart.Scale = s;
        foreach (var c in new[] { _framesCard, _gpuCard, _cpuCard, _ramCard, _netCard }) c.Scale(s, 11 * s);
        _gpuFanC.Scale(s); _cpuFanC.Scale(s);
        _offline.Children.OfType<TextBlock>().First().FontSize = 14 * Math.Min(s, 1.5);
        _offHint.FontSize = 12 * Math.Min(s, 1.5); _offHint.MaxWidth = 300 * Math.Min(s, 1.5);

        void Row(GridLength len) => _root.RowDefinitions.Add(new RowDefinition { Height = len });
        void Col(GridLength len) => _root.ColumnDefinitions.Add(new ColumnDefinition { Width = len });
        void Put(Grid grid, UIElement e, int r, int c, int cs = 1, int rs = 1) { Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, cs); Grid.SetRowSpan(e, rs); grid.Children.Add(e); }
        GridLength Star(double v = 1) => new(v, GridUnitType.Star);
        var auto = GridLength.Auto;

        DockPanel Header()
        {
            var d = new DockPanel { LastChildFill = true, Margin = new Thickness(2 * s, 0, 0, gap) };
            DockPanel.SetDock(_mark, Dock.Left);
            var min = MinButton(s, new Thickness(10 * s, 0, 0, 0));
            DockPanel.SetDock(min, Dock.Right);
            d.Children.Add(_mark); d.Children.Add(min); d.Children.Add(_titleBlock);
            return d;
        }
        StackPanel FpsBlock(bool label)
        {
            var sp = new StackPanel();
            if (label) sp.Children.Add(_fpsLabel);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_fpsWrap); row.Children.Add(_pill);
            sp.Children.Add(row);
            return sp;
        }
        StackPanel Figs()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(_low1); sp.Children.Add(_low01);
            if (mode is not (Mode.Bar or Mode.Band)) sp.Children.Add(_ft);
            return sp;
        }
        void PutGauges()
        {
            ((Panel)_gpuCard.Body.Children[0]).Children.Add(_gpuTemp); ((Panel)_gpuCard.Body.Children[0]).Children.Add(_gpuLoad);
            ((Panel)_cpuCard.Body.Children[0]).Children.Add(_cpuTemp); ((Panel)_cpuCard.Body.Children[0]).Children.Add(_cpuLoad);
            ((Panel)_ramCard.Body.Children[0]).Children.Add(_ram);
            ((Panel)_netCard.Body.Children[0]).Children.Add(_ping);
        }
        Thickness Gap(double l = 0, double t = 0, double r = 0, double b = 0) => new(l * gap, t * gap, r * gap, b * gap);

        switch (mode)
        {
            case Mode.Bar:
            {
                // One line: mark · FPS + verdict · lows · frametime chart · six small gauges (BarLayout leaves out what
                // does not fit rather than cutting it).
                _root.Margin = new Thickness(pad, pad * 0.6, pad, pad * 0.6);
                _mark.Margin = new Thickness(0, 0, 14 * s, 0);
                var fps = FpsBlock(false); fps.VerticalAlignment = VerticalAlignment.Center;
                var figs = Figs(); figs.VerticalAlignment = VerticalAlignment.Center; figs.Margin = new Thickness(18 * s, 0, 0, 0);
                _chart.Margin = new Thickness(6 * s, 4 * s, 12 * s, 4 * s);
                _bar = new BarLayout(_mark, fps, figs, _chart, [_gpuTemp, _gpuLoad, _cpuTemp, _cpuLoad, _ram, _ping],
                    [_gpuTemp, _cpuTemp, _ram, _ping, _gpuLoad, _cpuLoad], 100 * s) { ChartOn = _last?.Game is not null };
                Col(Star()); Col(auto);
                Put(_root, _bar, 0, 0);
                Put(_root, MinButton(s, new Thickness(8 * s, 0, 0, 0)), 0, 1);
                break;
            }
            case Mode.Band:
            {
                // Very wide and low: one row of cards, the frames first (FPS, verdict and lows; no room for the chart).
                foreach (var v in new[] { 2.5, 2.2, 2.2, 1.2, 1.2 }) Col(Star(v));
                Col(auto);
                Put(_root, MinButton(s, new Thickness(gap, 0, 0, 0), VerticalAlignment.Top), 0, 5);
                _framesCard.Body.Children.Add(FramesBand());
                _framesCard.Margin = Gap(r: 1);
                _gpuCard.Margin = Gap(r: 1); _cpuCard.Margin = Gap(r: 1); _ramCard.Margin = Gap(r: 1); _netCard.Margin = new Thickness(0);
                Put(_root, _framesCard, 0, 0); Put(_root, _gpuCard, 0, 1); Put(_root, _cpuCard, 0, 2); Put(_root, _ramCard, 0, 3); Put(_root, _netCard, 0, 4);
                PutGauges();
                break;
            }
            case Mode.Wide:
            {
                Row(auto); Row(Star(1.3)); Row(Star(1)); Col(Star());
                Put(_root, Header(), 0, 0);
                var body = new Grid();
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = auto });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18 * s, 0) };
                left.Children.Add(FpsBlock(true));
                var figs = Figs(); figs.Margin = new Thickness(0, 10 * s, 0, 0);
                left.Children.Add(figs);
                Put(body, left, 0, 0); Put(body, _chart, 0, 1);
                _framesCard.Body.Children.Add(body);
                _framesCard.Margin = Gap(b: 1);
                Put(_root, _framesCard, 1, 0);
                var sys = new Grid();
                foreach (var v in new[] { 2.0, 2, 1.05, 1.05 }) sys.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(v) });
                _gpuCard.Margin = Gap(r: 1); _cpuCard.Margin = Gap(r: 1); _ramCard.Margin = Gap(r: 1); _netCard.Margin = new Thickness(0);
                Put(sys, _gpuCard, 0, 0); Put(sys, _cpuCard, 0, 1); Put(sys, _ramCard, 0, 2); Put(sys, _netCard, 0, 3);
                Put(_root, sys, 2, 0);
                PutGauges();
                break;
            }
            case Mode.Tall:
            {
                Row(auto); Row(Star(1.75)); Row(Star(0.75)); Row(Star(0.75)); Row(Star(0.8)); Col(Star()); Col(Star());
                _framesRow = (_root.RowDefinitions[1], 1.75, 1.05);
                Put(_root, Header(), 0, 0, 2);
                FramesStacked();
                Put(_root, _framesCard, 1, 0, 2);
                _gpuCard.Margin = Gap(b: 1); _cpuCard.Margin = Gap(b: 1);
                _ramCard.Margin = new Thickness(0, 0, gap / 2, 0); _netCard.Margin = new Thickness(gap / 2, 0, 0, 0);
                Put(_root, _gpuCard, 2, 0, 2); Put(_root, _cpuCard, 3, 0, 2); Put(_root, _ramCard, 4, 0); Put(_root, _netCard, 4, 1);
                PutGauges();
                break;
            }
            default:
            {
                // Wider than the design's shape: the chart goes beside the FPS instead of under it, and the height it
                // leaves goes to the gauges.
                var beside = w >= 520 && w / h >= 0.95;
                if (beside) { Row(auto); Row(auto); Row(Star()); Row(Star()); }
                else { Row(auto); Row(Star(1.5)); Row(Star(0.8)); Row(Star(0.8)); _framesRow = (_root.RowDefinitions[1], 1.5, 1.0); }
                Col(Star()); Col(Star());
                Put(_root, Header(), 0, 0, 2);
                if (beside) FramesBeside(); else FramesStacked();
                Put(_root, _framesCard, 1, 0, 2);
                _gpuCard.Margin = new Thickness(0, 0, gap / 2, gap); _cpuCard.Margin = new Thickness(gap / 2, 0, 0, gap);
                _ramCard.Margin = new Thickness(0, 0, gap / 2, 0); _netCard.Margin = new Thickness(gap / 2, 0, 0, 0);
                Put(_root, _gpuCard, 2, 0); Put(_root, _cpuCard, 2, 1); Put(_root, _ramCard, 3, 0); Put(_root, _netCard, 3, 1);
                PutGauges();
                break;
            }
        }

        // FPS and figures beside the chart (a wide normal window)
        void FramesBeside()
        {
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = Star() });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20 * s, 0) };
            left.Children.Add(FpsBlock(true));
            var figs = Figs(); figs.Margin = new Thickness(0, 10 * s, 0, 0);
            left.Children.Add(figs);
            _chart.Margin = new Thickness(0, 6 * s, 0, 0);
            Put(body, left, 0, 0); Put(body, _chart, 0, 1);
            _framesCard.Body.Children.Add(body);
            _framesCard.Margin = Gap(b: 1);
        }

        // FPS, verdict and the lows, stacked (the band's first card)
        StackPanel FramesBand()
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(FpsBlock(true));
            var figs = Figs(); figs.Margin = new Thickness(0, 6 * s, 0, 0);
            sp.Children.Add(figs);
            return sp;
        }

        // FPS and figures above the chart (normal and tall)
        void FramesStacked()
        {
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = auto });
            body.RowDefinitions.Add(new RowDefinition { Height = auto });
            body.RowDefinitions.Add(new RowDefinition { Height = Star() });
            var figs = Figs(); figs.Margin = new Thickness(0, 8 * s, 0, 8 * s);
            Put(body, FpsBlock(true), 0, 0); Put(body, figs, 1, 0); Put(body, _chart, 2, 0);
            _chart.Margin = new Thickness(0);
            _framesCard.Body.Children.Add(body);
            _framesCard.Margin = Gap(b: 1);
        }
    }

    private static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
        }
    }

    /// <summary>Test aid (--render with PULSO_WIDGET_DEMO=1): a few seconds of a game at ~140 FPS with one stutter.</summary>
    private void Demo()
    {
        var r = new Random(7);
        var frames = new List<(double, double)>();
        double t = 100;
        while (t < 110) { var ms = 7 + r.NextDouble() * 1.4 + (r.NextDouble() < 0.01 ? 6 : 0); if (Math.Abs(t - 106) < 0.004) ms = 41; frames.Add((t, ms)); t += ms / 1000; }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Render(new Snapshot
        {
            Game = "Cyberpunk 2077", Pid = 42, Recording = true, Fps = 138, Low1 = 96, Low01 = 71, Frametime = 7.2, Pacing = 0.97,
            GpuTemp = 68, GpuLoad = 97, CpuTemp = 83, CpuLoad = 31, RamUsed = 21.4, RamTotal = 32, GameRam = 9.8, Ping = 23,
            LastEventId = 9, LastEventAt = now - 2500, LastEventCause = "Carga desde disco", LastEventMs = 41, Stutters60 = 1, Now = now, Frames = frames,
        });
    }

    /// <summary>Test aid (PULSO_WIDGET_DEMO=live): a synthetic game fed at 10 updates a second (as the live feed during a game), to measure the widget's
    /// own cost while a game runs.</summary>
    private void DemoLive()
    {
        var r = new Random(3);
        double t = 0; long id = 0, at = 0; var tick = 0;
        (double, double, double, double, double, double) sensors = default;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var frames = new List<(double, double)>();
            var end = t + 0.1;
            while (t < end) { var ms = 4.2 + r.NextDouble() * 0.8 + (r.NextDouble() < 0.002 ? 30 : 0); frames.Add((t, ms)); t += ms / 1000; }
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (r.NextDouble() < 0.004) { id++; at = now; }
            var fps = 225 + r.NextDouble() * 10;
            // sensors are read once a second; the frame figures change at every update
            if (tick++ % 10 == 0) sensors = (55 + r.Next(3), 55 + r.Next(10), 58 + r.Next(3), 20 + r.Next(8), 21.7 + r.NextDouble() * 0.2, 17 + r.Next(3));
            Render(new Snapshot
            {
                Game = "deadlock", Pid = 7, Recording = true, Fps = fps, Low1 = 150 + r.NextDouble() * 10, Low01 = 110 + r.NextDouble() * 10, Frametime = 1000 / fps, Pacing = 0.97,
                GpuTemp = sensors.Item1, GpuLoad = sensors.Item2, CpuTemp = sensors.Item3, CpuLoad = sensors.Item4, RamUsed = sensors.Item5, RamTotal = 32, GameRam = 5.1, Ping = sensors.Item6,
                LastEventId = id, LastEventAt = at, LastEventCause = "Pico de CPU", LastEventMs = 31, Stutters60 = 1, Now = now, Frames = frames,
            });
        };
        timer.Start();
    }

    /// <summary>Draws the window into a PNG (test aid for --render).</summary>
    public void RenderTo(string path)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(70, 40, 60)), null, new Rect(0, 0, ActualWidth, ActualHeight)); // stand-in wallpaper
        bmp.Render(bg);
        bmp.Render(_shell);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }
}
