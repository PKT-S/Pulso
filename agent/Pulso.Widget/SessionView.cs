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
    private readonly Card _replay, _diag, _events, _box, _drv, _prog, _matchCard, _clipCard;
    private List<MatchRow> _matches = [];
    private List<ClipRow> _clips = [];
    private List<PcEvent> _pcEvents = [];
    private readonly BlackBoxChart _boxChart = new();
    private readonly Seg<int> _boxWin = new([(500, "1 s"), (2000, "4 s")], 500);
    private readonly StackPanel _boxBody = new();
    private readonly TextBlock _boxHead = Ui.Text(15, Palette.Text, Palette.SansMedium), _boxWhy = Ui.Text(13, Palette.Muted);
    private readonly TextBlock _boxPos = new() { FontFamily = Palette.Mono, FontSize = 12, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private StutterEvent? _boxEv;
    private CausesData? _causes;
    private readonly Kpi[] _kpis;
    private readonly TextBlock _meta = new() { FontFamily = Palette.Mono, FontSize = 12, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Btn _playBtn;
    private readonly TextBlock _total = new() { FontFamily = Palette.Mono, FontSize = 12.5, Foreground = Palette.Brush(Palette.Muted), Width = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _eventList = new();
    private readonly List<(StutterEvent E, Border Row, Rectangle Bar)> _eventRows = [];
    private bool _allEvents;
    /// <summary>Stutters listed before «Ver los N»: as many as keep the right column no taller than the left one (4–12).</summary>
    private int _shownEvents = 12;
    private StackPanel? _mainCol, _sideCol;
    private int _balancePasses;
    private double _w = 1200;

    public SessionView(INav nav, SessionRow s) : base(nav)
    {
        _s = s;
        var g = History.Game(s.Game);
        // header: the game's chip and name, when, and the finding (the page's own arrow goes back)
        HeadLeft.Children.Remove(H1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new GameChip(g, 28) { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        H1.Text = g.Name; H1.Foreground = GradText(g.Color);
        title.Children.Add(H1);
        HeadLeft.Children.Insert(0, title);
        // when, and with which graphics driver (a new one may explain a session better or worse than usual)
        var when = $"{Fmt.LongDate(s.Start)} · {Fmt.Clock(s.Start)}–{Fmt.Clock(s.End)}" + (s.Driver is { Length: > 0 } dv ? $" · driver {dv}" : "");
        HeadLeft.Children.Add(new TextBlock { Text = when, FontSize = 13, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Subline.Set("Cargando la sesión…");
        HeadRight.Children.Insert(0, new Btn("Comparar", () => nav.PickCompare(_s), icon: Icons.Stroke(Icons.Compare, Palette.Text, 13)));
        HeadRight.Children.Insert(0, new Btn("Imagen", SaveImage, icon: Icons.Stroke(Icons.Image, Palette.Text, 13)) { Margin = new Thickness(0, 0, 8, 0) });

        var length = K("Duración", s.Minutes, Ui.Duration, Palette.Frames);
        if (s.AwayText != "")
        {
            length.DeltaText = s.AwayText;
            length.ToolTip = "Alt+Tab, el menú Inicio u otra ventana delante del juego. Ese rato no cuenta en el FPS medio, el 1% low ni los tirones; en las gráficas sale sombreado.";
        }
        _kpis =
        [
            length, K("FPS medio", s.Fps, v => Palette.Num(v, 0), Palette.Frames),
            K("1% low", s.Low, v => Palette.Num(v, 0), Palette.Frames), K("GPU máx.", s.GpuMax, v => $"{Palette.Num(v, 0)} °C", Palette.Gpu),
            K("Ping medio", s.Ping, v => $"{Palette.Num(v, 0)} ms", Palette.Net), K("RAM del juego", s.GameRamMax, v => $"{Palette.Num(v, 1)} GB", Palette.Ram),
            K("Tirones", s.Stutters, v => Palette.Num(v, 0), s.Stutters > 0 ? Palette.Neg : Palette.Muted),
        ];

        _replay = NewCard(Palette.Frames, "Repetición");
        _replay.MetaElement(_meta);
        _playBtn = new Btn("", Toggle, primary: true, icon: Icons.Fill(Icons.Play, Palette.Text, 13), height: 40) { Margin = new Thickness(0, 0, 14, 0) };
        _diag = NewCard(Palette.Pos, "Diagnóstico");
        _events = NewCard(WhyTone, "Tirones");
        _matchCard = NewCard(Palette.Frames, "Partidas");
        _clipCard = NewCard(Mark.Color, "Tus clips");
        _box = NewCard(Palette.Neg, "Caja negra del tirón");
        _box.MetaElement(_boxWin);
        _boxWin.Changed += v => _boxChart.Window(v);
        _drv = NewCard(Palette.Disk, "Drivers");
        _prog = NewCard(Palette.Cpu, "Otros programas");
        _play.Tick += (_, _) => { if (Motion.Away) return; if (_d is null || _pos >= _d.N - 1) { Stop(); return; } SetPos(_pos + 1); };
        _scrub.Changed += i => { Stop(); SetPos(i, fromScrub: true); };
        foreach (var c in new[] { _fps, _temp, _mem, _ping }) c.Seek += t => { Stop(); if (_d is not null) SetPos(_d.IndexAt(t)); };
        Unloaded += (_, _) => _play.Stop();
        Load();
    }

    /// <summary>The session as a PNG in Pictures\Pulso (only on this PC; nothing is uploaded).</summary>
    private void SaveImage()
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pulso");
            System.IO.Directory.CreateDirectory(dir);
            var name = new string($"{History.Game(_s.Game).Name} {_s.Start:yyyy-MM-dd HH.mm}".Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
            var file = System.IO.Path.Combine(dir, name + ".png");
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Picture()));
            using (var fs = new System.IO.FileStream(file, System.IO.FileMode.Create, System.IO.FileAccess.Write)) enc.Save(fs);
            Nav.Toast("Imagen guardada en Imágenes\\Pulso", Palette.Pos, "Abrir carpeta", () =>
            {
                try
                {
                    var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, $"/select,\"{file}\"") { UseShellExecute = false } /* the name has no quotes: they are not allowed in file names */)?.Dispose();
                }
                catch { /* no Explorer */ }
            });
        }
        catch (Exception)
        {
            Nav.Toast("No se ha podido guardar la imagen", Palette.Neg);
        }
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
        _causes = await History.Causes(_s.Id);
        _matches = await History.Matches(_s.Id);
        BuildMatches();
        _clips = await History.Clips(_s.Id);
        BuildClips();
        _pcEvents = await History.PcEvents(365, _s.Id) ?? [];
        BuildReplay();
        BuildDiagnosis();
        BuildEvents();
        BuildCauses();
        BuildBox();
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
        var main = new StackPanel();
        Page.Detach(_replay); _replay.Margin = new Thickness(0); main.Children.Add(_replay);
        var hasBox = _d?.Events.Any(e => e.HasBox) == true;
        if (hasBox) { Page.Detach(_box); _box.Margin = new Thickness(0, 24, 0, 0); main.Children.Add(_box); }
        // drivers | other programs, side by side under the black box (the left column then matches the right one)
        if (_causes is not null)
        {
            var pair = _w >= 884 ? Columns(2, 24, [(_drv, 1), (_prog, 1)]) : Columns(1, 24, [(_drv, 1), (_prog, 1)]);
            pair.Margin = new Thickness(-12, 24, -12, -24);
            main.Children.Add(pair);
        }
        // the matches under them, across the column (one row each, like a table)
        if (_matches.Count >= 2) { Page.Detach(_matchCard); _matchCard.Margin = new Thickness(0, 24, 0, 0); main.Children.Add(_matchCard); }
        if (_clips.Count > 0) { Page.Detach(_clipCard); _clipCard.Margin = new Thickness(0, 24, 0, 0); main.Children.Add(_clipCard); }
        var grid = _w >= 1140 ? Columns(12, 24, [(main, 8), (side, 4)]) : Columns(12, 24, [(main, 12), (side, 12)]);
        grid.Margin = new Thickness(-12, 12, -12, 0);
        main.VerticalAlignment = VerticalAlignment.Top;
        side.VerticalAlignment = VerticalAlignment.Top;
        Body.Children.Add(grid);
        EnterOnce([.. _kpis, _replay, _diag, _matchCard, _clipCard, _events, _box, _drv, _prog]);
        _mainCol = main; _sideCol = side; _balancePasses = 0;
        Dispatcher.BeginInvoke(Balance, DispatcherPriority.Loaded);
    }

    /// <summary>Side by side, the stutter list is cut (or let grow) so both columns end at about the same height.</summary>
    private void Balance()
    {
        if (_d is null || _allEvents || _w < 1140 || _mainCol is not { ActualHeight: > 0 } main || _sideCol is not { } side || _eventRows.Count == 0) return;
        if (++_balancePasses > 3) return;
        var rowH = _eventRows.Average(r => r.Row.ActualHeight);
        if (rowH <= 0) return;
        var gap = side.ActualHeight - main.ActualHeight; // > 0: the right column is the taller one
        var want = gap > 0 ? _shownEvents - (int)Math.Ceiling(gap / rowH) : _shownEvents + (int)Math.Floor(-gap / rowH);
        want = Math.Clamp(want, 4, 12);
        if (want == _shownEvents) return;
        _shownEvents = want;
        FillEvents();
        SetPos(_pos);
        Dispatcher.BeginInvoke(Balance, DispatcherPriority.Loaded);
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
        _fps.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", d.AwayAt(i) ? "Fuera del juego: no cuenta" : $"`{Palette.Num(d.Fps[i], 0)} FPS`", .. d.Events.Where(e => e.I == i).Take(2).Select(e => $"Tirón de `{Palette.Num(e.Ms, 0)} ms` · {e.Cause}")];
        var away = d.AwaySpans();
        st.Children.Add(Sub("FPS", away.Count > 0 ? [("Fuera del juego", Palette.Muted, false)] : null));
        st.Children.Add(_fps);

        var tmax = Math.Ceiling((new[] { 40.0 }.Concat(Nn(d.Gpu)).Concat(Nn(d.Cpu)).Max() + 4) / 10) * 10;
        _temp.Set(d.T, d.Total, [new TimeChart.Line(d.Gpu, Palette.Gpu, "GPU", Area: 0.18), new TimeChart.Line(d.Cpu, Palette.Cpu, "CPU", Dashed: true, Glow: false)], 40, tmax, 10, "°C", null, _marks);
        _temp.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"GPU `{Palette.Num(d.Gpu[i], 0)} °C`", $"CPU `{Palette.Num(d.Cpu[i], 0)} °C`"];
        st.Children.Add(Sub("Temperaturas", [("GPU", Palette.Gpu, false), ("CPU", Palette.Cpu, true)]));
        st.Children.Add(_temp);

        var gr = Nn(d.GameRam);
        st.Children.Add(Sub("Memoria", gr.Length > 0 ? [("Juego", Palette.Ram, false), ("Todo el PC", Palette.Muted, true), ("Paginando por falta de RAM", Palette.Warn, false)] : null));
        if (gr.Length > 0)
        {
            var top = Math.Ceiling(gr.Concat(Nn(d.Ram)).Max() * 1.1 / 4) * 4;
            _mem.Set(d.T, d.Total, [new TimeChart.Line(d.GameRam, Palette.Ram, "Juego", Area: 0.22), new TimeChart.Line(d.Ram, Palette.Muted, "Todo el PC", Dashed: true, Width: 1.25, Glow: false)], 0, top, top / 4, "GB",
                Enumerable.Range(0, d.N).Where(i => d.Paging.ElementAtOrDefault(i) >= 300 && d.GameRam[i] is not null).Select(i => new TimeChart.Dot(i, d.GameRam[i]!.Value, Palette.Warn)), _marks);
            _mem.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"Juego `{Palette.Num(d.GameRam[i], 1)} GB`", $"Todo el PC `{Palette.Num(d.Ram[i], 1)} GB`", .. d.HardFaults[i] is { } hf ? new[] { $"Fallos duros del juego `{Palette.Num(hf, 0)}/s`" } : []];
            st.Children.Add(_mem);
        }
        else st.Children.Add(Dashed("Sin datos de memoria: sesión grabada con una versión anterior de Pulso."));

        if (d.SplitPing)
        {
            // the server's line and the internet's (dashed): where only the server's rises, the server lagged; each such
            // stretch found second by second is a dot at its worst ping
            st.Children.Add(Sub("Ping", [("Servidor", Palette.Net, false), ("Internet", Palette.Soft, true)]));
            var all = Nn(d.Server).Concat(Nn(d.Internet)).Concat(d.ServerLags.Select(l => l.Peak)).ToArray();
            _ping.Set(d.T, d.Total, [new TimeChart.Line(d.Server, Palette.Net, "Servidor", Area: 0.2, Width: 1.5), new TimeChart.Line(d.Internet, Palette.Soft, "Internet", Dashed: true, Width: 1.25, Glow: false)],
                0, Math.Max(50, Math.Ceiling(all.Max() / 50) * 50), null, "ms",
                d.ServerLags.Select(l => new TimeChart.Dot(d.IndexAt(l.Start), l.Peak, Palette.Warn)), _marks);
            ServerLagSpan? LagAt(int i) => d.ServerLags.FirstOrDefault(l => d.IndexAt(l.Start) == i);
            _ping.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"Servidor `{Palette.Num(d.Server[i], 0)} ms`", $"Internet `{Palette.Num(d.Internet[i], 0)} ms`",
                .. LagAt(i) is { } l ? new[] { $"Tirón del servidor: hasta `{Palette.Num(l.Peak, 0)} ms` (lo normal, {Palette.Num(l.Usual, 0)}) con internet a {Palette.Num(l.Internet, 0)} ms" } : []];
            st.Children.Add(_ping);
            var n = d.ServerLags.Count;
            st.Children.Add(new TextBlock
            {
                Text = n == 0 ? "El servidor no dio tirones: cuando el ping subió, también subió el de internet (tu conexión)."
                    : $"El servidor dio {n} {(n == 1 ? "tirón" : "tirones")} con tu internet bien: " + string.Join(", ", d.ServerLags.Take(6).Select(l => Fmt.Mmss(l.Start))) + (n > 6 ? "…" : "") + ".",
                FontSize = 12.5, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
            });
        }
        else if (_s.Ping is not null && Nn(d.Ping) is { Length: > 0 } pv)
        {
            // recorded before 2026-11-29: one ping (the server's while it answered, otherwise the internet's)
            st.Children.Add(Sub("Ping", null));
            _ping.Set(d.T, d.Total, [new TimeChart.Line(d.Ping, Palette.Net, "Ping", Area: 0.2, Width: 1.5)], 0, Math.Max(50, Math.Ceiling(pv.Max() / 50) * 50), null, "ms",
                d.Events.Where(e => e.Cause == "Pico de ping" && d.Ping[e.I] is not null).Select(e => new TimeChart.Dot(e.I, d.Ping[e.I]!.Value, Palette.Neg)), _marks);
            _ping.Tip = i => [$"`{Fmt.Mmss(d.T[i])}`", $"`{Palette.Num(d.Ping[i], 0)} ms`"];
            st.Children.Add(_ping);
        }
        else
        {
            st.Children.Add(Sub("Ping", null));
            st.Children.Add(Dashed("Sin ping al servidor en esta sesión: juego sin conexión o servidor no detectado."));
        }
        // time out of the game shaded on every chart (it does not count in the figures)
        if (away.Count > 0) foreach (var c in new[] { _fps, _temp, _mem, _ping }) c.Shade = away;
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
                    : name == "Fuera del juego"
                    ? new Rectangle { Width = 14, Height = 10, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(c, 0.3), VerticalAlignment = VerticalAlignment.Center }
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
            + (_d.SplitPing ? $" · servidor {Palette.Num(_d.Server[_pos], 0)} ms, internet {Palette.Num(_d.Internet[_pos], 0)} ms"
               : _s.Ping is not null ? $" · {Palette.Num(_d.Ping[_pos], 0)} ms" : "");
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
        var r = Diagnosis.Of(_s, _d!, History.GameAverages(_s.Game, _s.Id), _marks, _causes?.Composed, _causes?.Covers, _matches, _clips, _pcEvents);
        var st = new StackPanel();
        st.Children.Add(NoteBox());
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

    /// <summary>Your note on the session: typed here, saved on Enter or when you leave the box (empty: removed). It shows
    /// on «Análisis»'s evolution chart, on the session's day, like the changes Pulso finds itself.</summary>
    private FrameworkElement NoteBox()
    {
        var box = new TextBox
        {
            Text = _s.Note ?? "", MaxLength = 200, FontSize = 13, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false,
            Foreground = Palette.Brush(Palette.Text), CaretBrush = Palette.Brush(Palette.Text), SelectionBrush = Palette.Brush(Palette.Frames),
            Background = Palette.Brush(Palette.Surface), BorderBrush = Palette.Brush(Palette.Hex("#34343d")), BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 5, 6, 5),
        };
        var hint = new TextBlock { Text = "Una nota tuya: «ratón nuevo», «con amigos»…", FontSize = 13, Foreground = Palette.Brush(Palette.Muted), IsHitTestVisible = false, Margin = new Thickness(9, 6, 0, 0) };
        var status = new TextBlock { FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        void Hint() => hint.Visibility = box.Text.Length == 0 && !box.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        var saving = false;
        async void Save()
        {
            var text = box.Text.Trim();
            if (saving || text == (_s.Note ?? "")) return;
            saving = true;
            status.Text = "Guardando…";
            var ok = await History.SaveNote(_s, text);
            saving = false;
            status.Text = !ok ? "No se ha podido guardar: ¿está Pulso en marcha?" : _s.Note is null ? "Nota quitada." : "Guardada: sale también en la evolución de «Análisis».";
            status.Foreground = Palette.Brush(ok ? Palette.Muted : Palette.Warn);
        }
        box.TextChanged += (_, _) => Hint();
        box.GotKeyboardFocus += (_, _) => Hint();
        box.LostKeyboardFocus += (_, _) => { Hint(); Save(); };
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Keyboard.ClearFocus(); FocusManager.SetFocusedElement(FocusManager.GetFocusScope(box), null); Save(); } };
        Hint();
        var field = new Grid();
        field.Children.Add(box);
        field.Children.Add(hint);
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        p.Children.Add(field);
        p.Children.Add(status);
        return p;
    }

    // ------------------------------------------------------------------ matches
    /// <summary>Each match on a line (when, how long, FPS, 1% low, stutters a minute); the worst one marked. Click to jump to it.</summary>
    private void BuildMatches()
    {
        _matchCard.Body.Children.Clear();
        if (_matches.Count < 2) return;
        var worst = _matches.Where(m => m.Low1 is not null).MinBy(m => m.Low1);
        _matchCard.Meta = $"{_matches.Count} en la sesión";
        var st = new StackPanel();
        st.Children.Add(Compare4("", "FPS", "1% low", "Tirones/min", true, Palette.Muted));
        foreach (var m in _matches)
        {
            var bad = m == worst && _matches.Count(x => x.Low1 is not null) >= 2;
            var row = Compare4($"{m.N} · {Fmt.Mmss(m.From)} · {Ui.Duration(m.Minutes)}", Palette.Num(m.Fps, 0), Palette.Num(m.Low1, 0), Palette.Num(m.PerMinute, 1), false, Palette.Soft);
            if (bad) foreach (var t in row.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 2)) t.Foreground = Palette.Brush(Palette.Neg);
            row.Background = Brushes.Transparent; // the whole line takes the click
            var at = m.From;
            Press.Click(row, () => { Stop(); if (_d is not null) SetPos(_d.IndexAt(at)); });
            row.Cursor = Cursors.Hand;
            st.Children.Add(row);
        }
        st.Children.Add(new TextBlock
        {
            Text = "Cortadas en cada pantalla de carga. En rojo, la de peor 1% low; pulsa una para ir a ella en la repetición.",
            FontSize = 12, LineHeight = 17, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });
        _matchCard.Body.Children.Add(st);
    }

    // ------------------------------------------------------------------ clips
    /// <summary>Each clip saved during the game: when, how long, the stutters it caught. Click to jump to it in the replay;
    /// «Mostrar» opens its folder with the file selected.</summary>
    private void BuildClips()
    {
        _clipCard.Body.Children.Clear();
        if (_clips.Count == 0 || _d is null) return;
        _clipCard.Meta = $"{_clips.Count} {Fmt.Plural(_clips.Count, "guardado", "guardados")} en la sesión";
        var st = new StackPanel();
        st.Children.Add(Compare4("", "Duración", "Tirones", "El peor", true, Palette.Muted));
        foreach (var c in _clips)
        {
            var inside = _d.Events.Where(e => e.T >= c.Start && e.T <= c.End && e.Ms < 500).ToList();
            var worst = inside.MaxBy(e => e.Ms);
            var row = Compare4($"{Fmt.Mmss(c.Start)}–{Fmt.Mmss(c.End)}", c.Seconds is { } sec ? $"{Palette.Num(sec, 0)} s" : "—", inside.Count.ToString(),
                worst is null ? "—" : $"{Palette.Num(worst.Ms, 0)} ms", false, worst is { Ms: >= 50 } ? Palette.Neg : Palette.Soft);
            row.Background = Brushes.Transparent;
            row.Cursor = Cursors.Hand;
            var at = c.Start;
            Press.Click(row, () => { Stop(); if (_d is not null) SetPos(_d.IndexAt(at)); });
            var line = new DockPanel();
            if (c.Path.Length > 0)
            {
                var path = c.Path;
                var show = new Btn("Mostrar", () => ShowClip(path), height: 26) { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(show, Dock.Right); line.Children.Add(show);
            }
            line.Children.Add(row);
            st.Children.Add(line);
        }
        st.Children.Add(new TextBlock
        {
            Text = "Los clips de tu carpeta de Vídeos guardados durante la partida. Pulsa uno para ir a ese momento de la repetición.",
            FontSize = 12, LineHeight = 17, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });
        _clipCard.Body.Children.Add(st);
    }

    /// <summary>The clip's folder with it selected, only for an .mp4 inside your Videos folder (the path comes from the agent).</summary>
    private void ShowClip(string path)
    {
        try
        {
            var videos = System.IO.Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)).TrimEnd('\\') + "\\";
            var full = System.IO.Path.GetFullPath(path);
            var fi = new System.IO.FileInfo(full);
            if (!full.StartsWith(videos, StringComparison.OrdinalIgnoreCase) || !fi.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                || !fi.Exists || fi.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint) || full.Contains('"'))
            {
                Nav.Toast("Ese clip ya no está en tu carpeta de Vídeos", Palette.Muted);
                return;
            }
            var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, $"/select,\"{full}\"") { UseShellExecute = false })?.Dispose();
        }
        catch { Nav.Toast("No se ha podido abrir la carpeta del clip", Palette.Neg); }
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
        var list = _allEvents ? d.Events : d.Events.Take(_shownEvents).ToList();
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
            Press.Click(wrap, () => { Stop(); SetPos(ev.I); if (ev.HasBox) ShowBox(ev); });
            _eventRows.Add((e, row, bar));
            _eventList.Children.Add(wrap);
        }
        if (d.Events.Count > _shownEvents)
            _eventList.Children.Add(new Btn(_allEvents ? "Ver menos" : $"Ver los {d.Events.Count} tirones", () => { _allEvents = !_allEvents; FillEvents(); SetPos(_pos); }) { Margin = new Thickness(0, 10, 0, 0) });
    }

    // ------------------------------------------------------------------ the black box
    private void BuildBox()
    {
        _boxBody.Children.Clear();
        _boxBody.Children.Add(_boxHead);
        _boxWhy.TextWrapping = TextWrapping.Wrap; _boxWhy.Margin = new Thickness(0, 4, 0, 14);
        _boxBody.Children.Add(_boxWhy);
        _boxBody.Children.Add(_boxChart);
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var nav = new StackPanel { Orientation = Orientation.Horizontal };
        nav.Children.Add(new Btn("‹", () => StepBox(-1), height: 28));
        nav.Children.Add(_boxPos);
        nav.Children.Add(new Btn("›", () => StepBox(1), height: 28));
        DockPanel.SetDock(nav, Dock.Right); foot.Children.Add(nav);
        var legend = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        void Key(string name, Color c, double a, bool line = false)
        {
            FrameworkElement m = line
                ? new Line { X1 = 0, X2 = 14, Y1 = 1, Y2 = 1, Stroke = Palette.Brush(c), StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Center }
                : new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(c, a), VerticalAlignment = VerticalAlignment.Center };
            m.Margin = new Thickness(0, 0, 7, 0);
            var it = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 16, 2) };
            it.Children.Add(m); it.Children.Add(Label(name, 12));
            legend.Children.Add(it);
        }
        Key("CPU trabajando", Palette.Cpu, 0.7); Key("CPU esperando", Palette.Frames, 0.32); Key("GPU ocupada", Palette.Gpu, 1, true);
        Key("Compuesto por Windows", Palette.Warn, 0.3); Key("Drivers", Palette.Neg, 0.8);
        foot.Children.Add(legend);
        _boxBody.Children.Add(foot);
        _box.Body.Children.Clear();
        _box.Body.Children.Add(_boxBody);
        // the worst stutter that has its black box (not a loading screen) opens first
        var first = _d?.Events.Where(e => e.HasBox && e.Ms < 500).MaxBy(e => e.Ms) ?? _d?.Events.FirstOrDefault(e => e.HasBox);
        if (first is not null) ShowBox(first);
    }

    private List<StutterEvent> Boxed => _d?.Events.Where(e => e.HasBox).ToList() ?? [];

    private void StepBox(int dir)
    {
        var list = Boxed;
        if (list.Count == 0) return;
        var i = _boxEv is null ? 0 : list.FindIndex(e => e.Id == _boxEv.Id);
        ShowBox(list[Math.Clamp(i + dir, 0, list.Count - 1)]);
    }

    private async void ShowBox(StutterEvent e)
    {
        _boxEv = e;
        var list = Boxed;
        _boxPos.Text = $"{list.FindIndex(x => x.Id == e.Id) + 1} de {list.Count}";
        _boxHead.Text = $"{Fmt.Mmss(e.T)} · {Palette.Num(e.Ms, 0)} ms · {e.Cause}";
        _boxWhy.Text = BoxSentence(e);
        var d = await History.Box(_s.Id, e.Id);
        if (_boxEv?.Id != e.Id || d is null) return;
        _boxChart.Set(d, _boxWin.Value);
    }

    /// <summary>What the frame was made of, in one sentence.</summary>
    private string BoxSentence(StutterEvent e)
    {
        var parts = new List<string>();
        if (e.CpuBusy is { } cb) parts.Add($"la CPU trabajó {Palette.Num(cb, 1)} ms" + (e.CpuWait is { } cw && cw >= 0.5 ? $" y esperó {Palette.Num(cw, 1)} ms" : ""));
        if (e.GpuBusy is { } gb) parts.Add($"la GPU, {Palette.Num(gb, 1)} ms");
        var excess = _s.Start >= StutterEvent.DpcExcessSince;
        if (e.DpcMs is { } dm)
            parts.Add(excess
                ? (dm >= 0.5 ? $"los drivers ocuparon una CPU {Palette.Num(dm, 1)} ms más de lo normal" + (e.DpcDriver is { } dd && dm >= 1 ? $" ({DriverNames.Describe(dd)})" : "") : "ningún driver por encima de lo normal")
                : $"los drivers ocuparon hasta {Palette.Num(dm, 1)} ms una CPU, contando lo que ocupan siempre");
        if (e.Mode == 2) parts.Add("Windows estaba componiendo el juego (algo encima)");
        var s = parts.Count > 0 ? char.ToUpper(parts[0][0]) + string.Join("; ", parts)[1..] + "." : "";
        if ((e.Overlap & 1) != 0) s += " Coincidió con una lectura de sensores de Pulso.";
        return (e.Detail.Length > 0 ? char.ToUpper(e.Detail[0]) + e.Detail[1..] + ". " : "") + s;
    }

    // ------------------------------------------------------------------ drivers and other programs
    private void BuildCauses()
    {
        var c = _causes;
        if (c is null || _d is null) return;
        var minutes = Math.Max(1, c.Seconds / 60);
        var precise = _d.Events.Where(e => e.Precise && e.Ms < 500).ToList();

        // Drivers: time per minute holding a CPU, and the longest single one
        var drvRows = new StackPanel();
        var drv = c.Drivers.Take(5).ToList();
        var dmax = drv.Select(x => x.TotalMs / minutes).DefaultIfEmpty(1).Max();
        var k = 0;
        foreach (var (name, _, total, max, over1) in drv)
            drvRows.Children.Add(CauseRow(DriverNames.Describe(name), $"{Palette.Num(total / minutes, 1)} ms/min · máx. {Palette.Num(max, 2)} ms",
                total / minutes / Math.Max(1e-9, dmax), double.NaN, max >= 1 ? Palette.Warn : Palette.Disk, k++ * 0.05,
                [$"{DriverNames.Describe(name)}", $"`{Palette.Num(total / minutes, 1)} ms` por minuto", $"La más larga, `{Palette.Num(max, 2)} ms`", $"`{over1}` de 1 ms o más"]));
        if (drv.Count == 0) drvRows.Children.Add(Label("Sin medir: hace falta el agente como administrador."));
        var hit = precise.Count(e => e.DpcMs >= 3);
        var longest = c.Drivers.Select(x => x.MaxMs).DefaultIfEmpty(0).Max();
        var drvFoot = precise.Count == 0 ? ""
            : _s.Start < StutterEvent.DpcExcessSince
                ? $"Ningún driver retuvo una CPU más de {Palette.Num(longest, 1)} ms de una vez: ninguno basta para un tirón por sí solo."
            : hit == 0
                ? $"En ninguno de los {precise.Count} tirones un driver ocupó una CPU 3 ms más de lo normal: los drivers quedan descartados."
                : $"En {hit} de {precise.Count} tirones un driver ocupó una CPU 3 ms más de lo normal.";
        Fill(_drv, drvRows, drvFoot, "por minuto de juego");

        // Other programs: their usual share of a core against the share in the moments of the stutters
        var progRows = new StackPanel();
        var procs = c.Procs.Where(p => p.Normal >= 1 || p.Flagged > 0).OrderByDescending(p => p.AtStutters - p.Normal).Take(5).ToList();
        var pmax = procs.Select(p => Math.Max(p.Normal, p.AtStutters)).DefaultIfEmpty(1).Max();
        k = 0;
        foreach (var (name, normal, at, flagged) in procs)
        {
            var up = at - normal >= 5 && at >= normal * 1.5;
            progRows.Children.Add(CauseRow(name, $"{Palette.Num(normal, 0)} % → {Palette.Num(at, 0)} %", at / Math.Max(1e-9, pmax), normal / Math.Max(1e-9, pmax),
                up ? Palette.Warn : Palette.Cpu, k++ * 0.05,
                [name, $"Normal `{Palette.Num(normal, 1)} %` de un núcleo", $"En los tirones `{Palette.Num(at, 1)} %`", $"Muy por encima en `{flagged}` tirones"]));
        }
        if (procs.Count == 0) progRows.Children.Add(Label("Ningún otro programa usó CPU de forma notable."));
        string progFoot = "";
        if (c.Precise > 0 && c.SensorDuty is { } duty)
        {
            var avgMs = precise.Count > 0 ? precise.Average(e => e.Ms) : 30;
            var expected = c.Precise * Math.Min(1, duty + avgMs / 1000);
            progFoot = $"Las lecturas de sensores de Pulso coincidieron con {c.DuringSensors} de {c.Precise} tirones; por azar serían unas {Palette.Num(expected, 0)}.";
        }
        // and the graphics card: who took it from the game (hardware acceleration in Chrome, Discord…)
        var gpuNote = GpuNote(c.Gpu);
        if (gpuNote != "") progFoot = (progFoot + " " + gpuNote).Trim();
        Fill(_prog, progRows, progFoot, "normal → en los tirones");
    }

    /// <summary>One sentence on the other programs' use of the graphics card: the one that rose most at the stutters, or
    /// the busiest; "" when it was not measured.</summary>
    public static string GpuNote(List<(string Name, double Normal, double At)> gpu)
    {
        if (gpu.Count == 0) return "";
        var up = gpu.Where(g => g.At >= 3 && g.At - g.Normal >= 2 && g.At >= g.Normal * 1.5).MaxBy(g => g.At - g.Normal);
        if (up.Name is not null)
            return $"En la gráfica, {up.Name} subió de {Palette.Num(up.Normal, 0)} % a {Palette.Num(up.At, 0)} % en los tirones: si tiene «aceleración por hardware» en sus ajustes, prueba a quitarla.";
        var busy = gpu.MaxBy(g => g.Normal);
        return busy.Normal >= 3 ? $"En la gráfica, el que más: {busy.Name}, un {Palette.Num(busy.Normal, 0)} %, igual en los tirones." : "Ningún otro programa usó la gráfica de forma notable.";
    }

    private static void Fill(Card card, StackPanel rows, string foot, string meta)
    {
        card.Meta = meta;
        var st = new StackPanel();
        st.Children.Add(rows);
        if (foot != "") { var f = Label(foot, 13); f.TextWrapping = TextWrapping.Wrap; f.Margin = new Thickness(0, 14, 0, 0); st.Children.Add(f); }
        card.Body.Children.Clear();
        card.Body.Children.Add(st);
    }

    /// <summary>A name, its figures on the right, and a bar (with the usual level as a tick) that springs in.</summary>
    public static FrameworkElement CauseRow(string name, string figures, double frac, double mark, Color c, double delay, string[] tip)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var n = Ui.Text(13.5, Palette.Text, null, name); n.TextTrimming = TextTrimming.CharacterEllipsis;
        var v = new TextBlock { Text = figures, FontFamily = Palette.Mono, FontSize = 12.5, Foreground = Palette.Brush(Palette.Soft), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        var head = new DockPanel();
        DockPanel.SetDock(v, Dock.Right); head.Children.Add(v); head.Children.Add(n);
        g.Children.Add(head);
        var bar = new ShareBar(c) { Margin = new Thickness(0, 7, 0, 0) };
        Grid.SetRow(bar, 1); g.Children.Add(bar);
        bar.Loaded += (_, _) => bar.Set(frac, mark, delay);
        g.MouseMove += (_, e) => TipLayer.Current?.Show(g, e.GetPosition(g), tip);
        g.MouseLeave += (_, _) => TipLayer.Current?.Hide();
        return g;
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
