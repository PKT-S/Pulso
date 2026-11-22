using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pulso.Widget;

/// <summary>
/// One session (views/Session.tsx): its figures, the replay (FPS, temperatures, memory and ping over the session with a
/// cursor that plays or is dragged), the diagnosis in sentences, every stutter (click to jump to it) and how it compares
/// with your usual in that game. The moments marked with the hotkey show in yellow.
/// </summary>
public sealed class SessionView : Page
{
    private static readonly Color WhyTone = Palette.Hex("#ff8aa0");
    private readonly SessionRow _s;
    private SeriesData? _d;
    private List<double> _marks = [];
    private int _pos;
    private readonly DispatcherTimer _play = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly ScrubBar _scrub = new();
    private readonly TimeChart _fps = new(150), _temp = new(130), _mem = new(120), _ping = new(110);
    private readonly Card _replay, _diag, _events;
    private readonly Kpi[] _kpis;
    private readonly TextBlock _meta = new() { FontFamily = Palette.Mono, FontSize = 12, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Btn _playBtn;
    private readonly TextBlock _total = new() { FontFamily = Palette.Mono, FontSize = 12.5, Foreground = Palette.Brush(Palette.Muted), Width = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _eventList = new();
    private readonly List<(StutterEvent E, Border Row, Rectangle Bar)> _eventRows = [];
    private bool _allEvents;
    private double _w = 1200;

    public SessionView(INav nav, SessionRow s) : base(nav)
    {
        _s = s;
        var g = History.Game(s.Game);
        // header: back, the game's chip and name, when, and the finding
        var back = new Btn("Análisis", nav.Back, icon: Icons.Stroke(Icons.Back, Palette.Text, 12), height: 28) { Margin = new Thickness(0, 0, 14, 0) };
        HeadLeft.Children.Insert(0, back);
        HeadLeft.Children.Remove(H1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new GameChip(g, 28) { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        H1.Text = g.Name; H1.Foreground = GradText(g.Color);
        title.Children.Add(H1);
        HeadLeft.Children.Insert(1, title);
        HeadLeft.Children.Add(new TextBlock { Text = $"{Fmt.LongDate(s.Start)} · {Fmt.Clock(s.Start)}–{Fmt.Clock(s.End)}", FontSize = 13, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Subline.Set("Cargando la sesión…");
        HeadRight.Children.Insert(0, new Btn("Comparar", () => nav.PickCompare(_s), icon: Icons.Stroke(Icons.Compare, Palette.Text, 13)));

        _kpis =
        [
            K("Duración", s.Minutes, Ui.Duration, Palette.Frames), K("FPS medio", s.Fps, v => Palette.Num(v, 0), Palette.Frames),
            K("1% low", s.Low, v => Palette.Num(v, 0), Palette.Frames), K("GPU máx.", s.GpuMax, v => $"{Palette.Num(v, 0)} °C", Palette.Gpu),
            K("Ping medio", s.Ping, v => $"{Palette.Num(v, 0)} ms", Palette.Net), K("RAM del juego", s.GameRamMax, v => $"{Palette.Num(v, 1)} GB", Palette.Ram),
            K("Tirones", s.Stutters, v => Palette.Num(v, 0), s.Stutters > 0 ? Palette.Neg : Palette.Muted),
        ];

        _replay = NewCard(Palette.Frames, "Repetición");
        _replay.MetaElement(_meta);
        _playBtn = new Btn("", Toggle, primary: true, icon: Icons.Fill(Icons.Play, Palette.Text, 13), height: 40) { Margin = new Thickness(0, 0, 14, 0) };
        _diag = NewCard(Palette.Pos, "Diagnóstico");
        _events = NewCard(WhyTone, "Tirones");
        _play.Tick += (_, _) => { if (_d is null || _pos >= _d.N - 1) { Stop(); return; } SetPos(_pos + 1); };
        _scrub.Changed += i => { Stop(); SetPos(i, fromScrub: true); };
        foreach (var c in new[] { _fps, _temp, _mem, _ping }) c.Seek += t => { Stop(); if (_d is not null) SetPos(_d.IndexAt(t)); };
        Unloaded += (_, _) => _play.Stop();
        Load();
    }

    private Kpi K(string label, double? v, Func<double, string> f, Color tone) { var k = new Kpi(label, tone, f); k.Set(v); return k; }

    private async void Load()
    {
        if (!History.Loaded) await History.Load();
        _d = await History.Series(_s);
        if (_d is null) { Subline.Set("No hay muestras guardadas de esta sesión."); Arrange(); return; }
        _marks = Marks.For(_s);
        var worst = _d.Events.Where(e => e.Ms < 500).MaxBy(e => e.Ms) ?? _d.Events.MaxBy(e => e.Ms); // ≥ 0,5 s: loading screens
        Subline.Set(worst is null ? "Sin tirones en toda la sesión."
            : $"{_s.Stutters} {Fmt.Plural(_s.Stutters, "tirón", "tirones")}; el peor ({Palette.Num(worst.Ms, 0)} ms) a los {Fmt.Mmss(worst.T)}: {char.ToLower(worst.Cause[0]) + worst.Cause[1..]}.");
        BuildReplay();
        BuildDiagnosis();
        BuildEvents();
        Arrange();
        SetPos(0);
    }

    protected override void Layout(double width) { _w = width; Arrange(); }

    private void Arrange()
    {
        Body.Children.Clear();
        var kc = _w >= 1140 ? 7 : _w >= 630 ? 4 : 2;
        Body.Children.Add(Columns(kc, 12, _kpis.Select(k => ((UIElement)k, 1))));
        var side = new StackPanel();
        foreach (var c in new[] { _diag, _events }) { Page.Detach(c); c.Margin = new Thickness(0, 0, 0, 24); side.Children.Add(c); }
        var grid = _w >= 1140 ? Columns(12, 24, [(_replay, 8), (side, 4)]) : Columns(12, 24, [(_replay, 12), (side, 12)]);
        grid.Margin = new Thickness(-12, 12, -12, 0);
        _replay.VerticalAlignment = VerticalAlignment.Top;
        Body.Children.Add(grid);
        EnterOnce([.. _kpis, _replay, _diag, _events]);
    }

    // ------------------------------------------------------------------ replay
    private void BuildReplay()
    {
        var d = _d!;
        var st = new StackPanel();
        var controls = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(_playBtn, Dock.Left); controls.Children.Add(_playBtn);
        DockPanel.SetDock(_total, Dock.Right); controls.Children.Add(_total);
        controls.Children.Add(_scrub);
        _total.Text = Fmt.Mmss(d.Total);
        _scrub.Set(d.N, d.Events.Select(e => e.I), _marks.Select(d.IndexAt));
        st.Children.Add(controls);

        double[] Nn(double?[] xs) => xs.Where(x => x is not null).Select(x => x!.Value).ToArray();
        // FPS, with every stutter as a red dot
        var fv = Nn(d.Fps);
        double lo = fv.Length > 0 ? fv.Min() : 0, hi = fv.Length > 0 ? fv.Max() : 60, step = hi > 200 ? 100 : hi > 100 ? 25 : 10;
        _fps.Set(d.T, d.Total, [new TimeChart.Line(d.Fps, Palette.Frames, "FPS", Area: 0.32)], Math.Max(0, Math.Floor(lo / step) * step - step), Math.Ceiling(hi / step) * step, step, "",
            d.Events.Where(e => d.Fps[e.I] is not null).Select(e => new TimeChart.Dot(e.I, d.Fps[e.I]!.Value, Palette.Neg)), _marks);
        _fps.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"`{Palette.Num(d.Fps[i], 0)} FPS`", .. d.Events.Where(e => e.I == i).Take(2).Select(e => $"Tirón de `{Palette.Num(e.Ms, 0)} ms` · {e.Cause}")];
        st.Children.Add(Sub("FPS", null));
        st.Children.Add(_fps);

        var tmax = Math.Ceiling((new[] { 40.0 }.Concat(Nn(d.Gpu)).Concat(Nn(d.Cpu)).Max() + 4) / 10) * 10;
        _temp.Set(d.T, d.Total, [new TimeChart.Line(d.Gpu, Palette.Gpu, "GPU", Area: 0.18), new TimeChart.Line(d.Cpu, Palette.Cpu, "CPU", Dashed: true, Glow: false)], 40, tmax, 10, "°C", null, _marks);
        _temp.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"GPU `{Palette.Num(d.Gpu[i], 0)} °C`", $"CPU `{Palette.Num(d.Cpu[i], 0)} °C`"];
        st.Children.Add(Sub("Temperaturas", [("GPU", Palette.Gpu, false), ("CPU", Palette.Cpu, true)]));
        st.Children.Add(_temp);

        var gr = Nn(d.GameRam);
        st.Children.Add(Sub("Memoria", gr.Length > 0 ? [("Juego", Palette.Ram, false), ("Todo el PC", Palette.Muted, true), ("Leyendo del disco", Palette.Warn, false)] : null));
        if (gr.Length > 0)
        {
            var top = Math.Ceiling(gr.Concat(Nn(d.Ram)).Max() * 1.1 / 4) * 4;
            _mem.Set(d.T, d.Total, [new TimeChart.Line(d.GameRam, Palette.Ram, "Juego", Area: 0.22), new TimeChart.Line(d.Ram, Palette.Muted, "Todo el PC", Dashed: true, Width: 1.25, Glow: false)], 0, top, top / 4, "GB",
                Enumerable.Range(0, d.N).Where(i => d.HardFaults[i] >= 300 && d.GameRam[i] is not null).Select(i => new TimeChart.Dot(i, d.GameRam[i]!.Value, Palette.Warn)), _marks);
            _mem.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"Juego `{Palette.Num(d.GameRam[i], 1)} GB`", $"Todo el PC `{Palette.Num(d.Ram[i], 1)} GB`", .. d.HardFaults[i] is { } hf ? new[] { $"Fallos duros del juego `{Palette.Num(hf, 0)}/s`" } : []];
            st.Children.Add(_mem);
        }
        else st.Children.Add(Dashed("Sin datos de memoria: sesión grabada con una versión anterior de Pulso."));

        st.Children.Add(Sub("Ping", null));
        var pv = Nn(d.Ping);
        if (_s.Ping is not null && pv.Length > 0)
        {
            _ping.Set(d.T, d.Total, [new TimeChart.Line(d.Ping, Palette.Net, "Ping", Area: 0.2, Width: 1.5)], 0, Math.Max(50, Math.Ceiling(pv.Max() / 50) * 50), null, "ms",
                d.Events.Where(e => e.Cause == "Pico de ping" && d.Ping[e.I] is not null).Select(e => new TimeChart.Dot(e.I, d.Ping[e.I]!.Value, Palette.Neg)), _marks);
            _ping.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"`{Palette.Num(d.Ping[i], 0)} ms`"];
            st.Children.Add(_ping);
        }
        else st.Children.Add(Dashed("Sin ping al servidor en esta sesión: juego sin conexión o servidor no detectado."));
        _replay.Body.Children.Clear();
        _replay.Body.Children.Add(st);
    }

    private static FrameworkElement Sub(string title, (string Name, Color C, bool Dashed)[]? legend)
    {
        var d = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
        if (legend is not null)
        {
            var l = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (name, c, dashed) in legend)
            {
                var mark = name == "Leyendo del disco"
                    ? (FrameworkElement)new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center }
                    : new Line { X1 = 0, X2 = 14, Y1 = 1, Y2 = 1, Stroke = Palette.Brush(c), StrokeThickness = 2, StrokeDashArray = dashed ? [2.5, 1.5] : null, VerticalAlignment = VerticalAlignment.Center };
                mark.Margin = new Thickness(16, 0, 8, 0);
                l.Children.Add(mark);
                l.Children.Add(Label(name, 12));
            }
            DockPanel.SetDock(l, Dock.Right);
            d.Children.Add(l);
        }
        d.Children.Add(Label(title, 13, Palette.Soft));
        return d;
    }

    private static Border Dashed(string text) => new()
    {
        BorderBrush = Palette.Brush(Palette.Hex("#34343d")), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10, 12, 10),
        Child = new TextBlock { Text = text, FontSize = 13, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap },
    };

    private void Toggle()
    {
        if (_d is null) return;
        if (_play.IsEnabled) { Stop(); return; }
        if (_pos >= _d.N - 1) SetPos(0);
        _play.Start();
        ((Btn)_playBtn).Child = Icon(Icons.Pause);
    }

    private void Stop() { _play.Stop(); _playBtn.Child = Icon(Icons.Play); }
    private static UIElement Icon(Geometry g) { var p = Icons.Fill(g, Palette.Text, 13); p.HorizontalAlignment = HorizontalAlignment.Center; return p; }

    private void SetPos(int i, bool fromScrub = false)
    {
        if (_d is null) return;
        _pos = Math.Clamp(i, 0, _d.N - 1);
        if (!fromScrub) _scrub.Pos = _pos;
        var t = _d.T[_pos];
        foreach (var c in new[] { _fps, _temp, _mem, _ping }) c.CursorAt = t;
        _meta.Text = $"{Fmt.Mmss(t)} · {Palette.Num(_d.Fps[_pos], 0)} FPS · GPU {Palette.Num(_d.Gpu[_pos], 0)} °C · CPU {Palette.Num(_d.Cpu[_pos], 0)} °C"
            + (_s.Ping is not null ? $" · {Palette.Num(_d.Ping[_pos], 0)} ms" : "");
        foreach (var (e, row, bar) in _eventRows)
        {
            var near = Math.Abs(e.I - _pos) <= 2;
            row.Background = near ? Palette.Brush(Palette.Neg, 0.12) : Brushes.Transparent;
            bar.Opacity = near ? 1 : 0;
        }
    }

    public override void Key(KeyEventArgs e)
    {
        if (_d is null) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 6 : 1;
        switch (e.Key)
        {
            case System.Windows.Input.Key.Space: Toggle(); e.Handled = true; break;
            case System.Windows.Input.Key.Left: Stop(); SetPos(_pos - step); e.Handled = true; break;
            case System.Windows.Input.Key.Right: Stop(); SetPos(_pos + step); e.Handled = true; break;
            case System.Windows.Input.Key.Home: Stop(); SetPos(0); e.Handled = true; break;
            case System.Windows.Input.Key.End: Stop(); SetPos(_d.N - 1); e.Handled = true; break;
        }
    }

    // ------------------------------------------------------------------ diagnosis
    private void BuildDiagnosis()
    {
        var r = Diagnosis.Of(_s, _d!, History.GameAverages(_s.Game, _s.Id), _marks);
        var st = new StackPanel();
        var first = true;
        foreach (var it in r.Items)
        {
            var row = new Grid { Margin = new Thickness(-8, 0, -8, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (!first) { var rule = Ui.Rule(); Grid.SetColumnSpan(rule, 2); rule.Margin = new Thickness(8, 0, 8, 0); row.Children.Add(rule); }
            first = false;
            var tone = Diagnosis.Tone(it.Kind);
            var dot = new Grid { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            dot.Children.Add(new Ellipse { Width = 16, Height = 16, Margin = new Thickness(-4), Fill = Palette.Brush(tone, 0.22) });
            dot.Children.Add(new Ellipse { Fill = Palette.Brush(tone) });
            row.Children.Add(dot);
            var text = new StackPanel { Margin = new Thickness(6, 10, 8, 10) };
            var head = new DockPanel();
            if (it.SeekT is { } t)
            {
                var go = new TextBlock { Text = $"→ {Fmt.Mmss(t)}", FontFamily = Palette.Mono, FontSize = 12, Foreground = Palette.Brush(Palette.Frames), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(go, Dock.Right); head.Children.Add(go);
            }
            head.Children.Add(new TextBlock { Text = it.Title, FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text) });
            text.Children.Add(head);
            text.Children.Add(new TextBlock { Text = it.Text, FontSize = 13, LineHeight = 19, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(text, 1); row.Children.Add(text);
            if (it.SeekT is { } seek)
            {
                var wash = new Border { Background = Palette.Brush(Palette.Frames, 0.07), CornerRadius = new CornerRadius(8), IsHitTestVisible = false };
                Grid.SetColumnSpan(wash, 2); row.Children.Insert(0, wash);
                Press.Hover(row, wash);
                Press.Click(row, () => { Stop(); SetPos(_d!.IndexAt(seek)); });
            }
            st.Children.Add(row);
        }
        if (r.Try.Count > 0)
        {
            st.Children.Add(new TextBlock { Text = "Qué probar", FontSize = 14, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 18, 0, 6) });
            foreach (var t in r.Try)
            {
                var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var arrow = new TextBlock { Text = "→", Foreground = Palette.Brush(Palette.Pos), FontSize = 13, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(arrow, Dock.Left); line.Children.Add(arrow);
                line.Children.Add(new TextBlock { Text = t, FontSize = 13, LineHeight = 19, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap });
                st.Children.Add(line);
            }
        }
        _diag.Meta = r.Items.Count(i => i.Kind is Diagnosis.Kind.Warn or Diagnosis.Kind.Bad) is var n and > 0 ? $"{n} {Fmt.Plural(n, "aviso", "avisos")}" : "todo en orden";
        _diag.Body.Children.Clear();
        _diag.Body.Children.Add(st);
    }

    // ------------------------------------------------------------------ stutters and the usual
    private void BuildEvents()
    {
        var d = _d!;
        _events.Meta = $"{d.Events.Count} en {Ui.Duration(_s.Minutes)}";
        var st = new StackPanel();
        if (d.Events.Count == 0) st.Children.Add(Label("Ningún frame pasó de 25 ms en toda la sesión."));
        st.Children.Add(_eventList);
        FillEvents();
        var avg = History.GameAverages(_s.Game, _s.Id);
        if (avg is not null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 24, 0, 4) };
            var meta = Label($"{avg.Count} {Fmt.Plural(avg.Count, "sesión", "sesiones")}", 12);
            DockPanel.SetDock(meta, Dock.Right); head.Children.Add(meta);
            head.Children.Add(new TextBlock { Text = "Frente a tu media en este juego", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(Palette.Text) });
            st.Children.Add(head);
            st.Children.Add(Compare4("", "Esta", "Media", "Cambio", true, Palette.Muted));
            void Row(string k, double? mine, double? refv, int good, int dec)
            {
                if (mine is null || refv is null) { st.Children.Add(Compare4(k, Palette.Num(mine, dec), Palette.Num(refv, dec), "—", false, Palette.Muted)); return; }
                double a = Math.Round(mine.Value, dec), b = Math.Round(refv.Value, dec), dl = a - b;
                var c = Math.Abs(dl) < Math.Pow(10, -dec) / 2 ? Palette.Muted : dl * good > 0 ? Palette.Pos : Palette.Neg;
                st.Children.Add(Compare4(k, Palette.Num(a, dec), Palette.Num(b, dec), Ui.Signed(dl, dec), false, c));
            }
            Row("FPS medio", _s.Fps, avg.Fps, 1, 0);
            Row("1% low", _s.Low, avg.Low, 1, 0);
            Row("GPU máx. °C", _s.GpuMax, avg.GpuMax, -1, 0);
            Row("CPU máx. °C", _s.CpuMax, avg.CpuMax, -1, 0);
            Row("Tirones por hora", _s.StuttersPerHour, avg.StuttersPerHour, -1, 1);
        }
        _events.Body.Children.Clear();
        _events.Body.Children.Add(st);
    }

    private void FillEvents()
    {
        var d = _d!;
        _eventList.Children.Clear(); _eventRows.Clear();
        var list = _allEvents ? d.Events : d.Events.Take(12).ToList();
        foreach (var e in list)
        {
            var row = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(-6, 0, -6, 0), Padding = new Thickness(6, 9, 6, 9) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = Fmt.Mmss(e.T), FontFamily = Palette.Mono, FontSize = 12.5, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center });
            var pill = new Pill(false, true); pill.Set($"{Palette.Num(e.Ms, 0)} ms", Pill.Kind.Neg); pill.VerticalAlignment = VerticalAlignment.Center; pill.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(pill, 1); g.Children.Add(pill);
            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(Ui.Text(13.5, Palette.Text, null, e.Cause));
            if (e.Detail != "") txt.Children.Add(Ui.Text(12.5, Palette.Muted, null, e.Detail));
            Grid.SetColumn(txt, 2); g.Children.Add(txt);
            var bar = new Rectangle { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Fill = Palette.Brush(Palette.Neg), RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(-6, -9, 0, -9), Opacity = 0 };
            Grid.SetColumnSpan(bar, 3); g.Children.Add(bar);
            row.Child = g;
            var wrap = new Grid();
            wrap.Children.Add(Ui.Rule()); wrap.Children.Add(row);
            var ev = e;
            Press.Click(wrap, () => { Stop(); SetPos(ev.I); });
            _eventRows.Add((e, row, bar));
            _eventList.Children.Add(wrap);
        }
        if (d.Events.Count > 12)
            _eventList.Children.Add(new Btn(_allEvents ? "Ver menos" : $"Ver los {d.Events.Count} tirones", () => { _allEvents = !_allEvents; FillEvents(); SetPos(_pos); }) { Margin = new Thickness(0, 10, 0, 0) });
    }

    /// <summary>A row of a four-column comparison table: label, this, the reference, the change.</summary>
    public static Grid Compare4(string k, string a, string b, string delta, bool head, Color deltaColor)
    {
        var g = new Grid { Height = head ? 32 : 38 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        for (var i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!head) { var r = Ui.Rule(); Grid.SetColumnSpan(r, 4); g.Children.Add(r); }
        TextBlock T(string s, int col, Color c, FontFamily f, double size)
        {
            var t = new TextBlock { Text = s, FontFamily = f, FontSize = size, Foreground = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(t, col); g.Children.Add(t); return t;
        }
        if (head) { T(k, 0, Palette.Muted, Palette.SansMedium, 12); T(a, 1, Palette.Muted, Palette.SansMedium, 12); T(b, 2, Palette.Muted, Palette.SansMedium, 12); T(delta, 3, Palette.Muted, Palette.SansMedium, 12); }
        else { T(k, 0, Palette.Muted, Palette.Sans, 13); T(a, 1, Palette.Text, Palette.Mono, 13.5); T(b, 2, Palette.Soft, Palette.Mono, 13.5); T(delta, 3, deltaColor, Palette.Mono, 13.5); }
        return g;
    }
}
