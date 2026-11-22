using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// «Análisis», as on the dashboard (views/Analytics.tsx): the period's figures, hours per day, time per game, when you
/// play, performance per session of one game, and every session (click one to open it).
/// </summary>
public sealed class AnalysisView : Page
{
    private int _days = 30;
    private string? _picked;
    private bool _low = true;
    private DateTime? _day;
    private bool _expanded;
    private History.Summary _sum = new();

    private readonly Seg<int> _range = new([(7, "7 d"), (30, "30 d"), (90, "90 d"), (180, "6 meses")], 30);
    private readonly Seg<bool> _metric = new([(true, "1% low"), (false, "FPS medio")], true) { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Kpi _kTime = new("Tiempo jugado", Palette.Frames, Ui.Duration), _kCount = new("Sesiones", Palette.Gpu, v => Palette.Num(v, 0)),
        _kAvg = new("Media por sesión", Palette.Cpu, Ui.Duration), _kLong = new("Sesión más larga", Palette.Muted, Ui.Duration),
        _kStreak = new("Racha actual", Palette.Net, v => Palette.Num(v, 0));
    private readonly SparkBars _spark = new();
    private readonly CalendarHeat _cal = new();
    private readonly DayHourHeat _heat = new();
    private readonly TrendChart _trend = new();
    private readonly Card _calCard, _rankCard, _heatCard, _trendCard, _sesCard;
    private readonly StackPanel _rank = new();
    private readonly TextBlock _trendNote = Label(""), _sesCount = Label(""), _foot = Label("");
    private readonly StackPanel _sesHead = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _sesBody = new();
    private readonly Grid _sesTitle = new() { Margin = new Thickness(0, 22, 0, 0) };
    private readonly Card _empty;
    private readonly Dictionary<string, Spring> _bars = [];

    public AnalysisView(INav nav) : base(nav)
    {
        H1.Text = "Análisis";
        HeadRight.Children.Insert(0, _range);
        _range.Changed += v => { _days = v; _day = null; _expanded = false; Refresh(true); };
        _metric.Changed += v => { _low = v; Trend(true); };

        _calCard = NewCard(Palette.Frames, "Horas por día");
        var legend = new StackPanel { Orientation = Orientation.Horizontal };
        legend.Children.Add(Label("Menos", 12));
        foreach (var p in CalendarHeat.Pieces) legend.Children.Add(new Rectangle { Width = 11, Height = 11, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(p.C), Margin = new Thickness(p.Max == 0 ? 6 : 3, 0, 0, 0), ToolTip = p.Label });
        legend.Children.Add(new TextBlock { Text = "Más", FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        _calCard.MetaElement(legend);
        var calBody = new StackPanel();
        calBody.Children.Add(_cal);
        calBody.Children.Add(Label("Últimos 6 meses; el periodo elegido va a todo color. Pulsa un día para ver sus sesiones.", 12.5));
        _calCard.Body.Children.Add(calBody);
        _cal.DayClicked += d => { _day = _day == d ? null : d; _expanded = false; _cal.Set(_sum.From, _day, false); Sessions(true); };

        _rankCard = NewCard(Palette.Gpu, "Por juego");
        _rankCard.Body.Children.Add(_rank);

        _heatCard = NewCard(Palette.Cpu, "Cuándo juegas");
        _heatCard.Body.Children.Add(_heat);

        _trendCard = NewCard(Palette.Net, "Rendimiento");
        _trendCard.MetaElement(_metric);
        var tb = new StackPanel();
        tb.Children.Add(_trend);
        _trendNote.TextWrapping = TextWrapping.Wrap; _trendNote.Margin = new Thickness(0, 4, 0, 0); _trendNote.FontSize = 12.5;
        tb.Children.Add(_trendNote);
        _trendCard.Body.Children.Add(tb);

        _kTime.Body.Children.Add(_spark);

        _sesTitle.Children.Add(SectionTitle("Sesiones"));
        _sesHead.Children.Add(_sesCount);
        _sesTitle.Children.Add(_sesHead);
        _sesCard = NewCard(Palette.Frames, "");
        _sesCard.Body.Children.Add(_sesBody);
        _sesBody.Margin = new Thickness(-12, -6, -12, -4);
        _foot.Margin = new Thickness(0, 12, 0, 0);

        _empty = NewCard(Palette.Frames, "Tu primera sesión");
        var et = Label("Abre un juego con el agente de Pulso en marcha. Cuando lleve 15 segundos en primer plano a pantalla completa, la sesión se graba sola: FPS, 1% low, temperaturas, ping y cada tirón. Las sesiones de menos de 2 minutos se descartan.", 14, Palette.Soft);
        et.TextWrapping = TextWrapping.Wrap; et.MaxWidth = 640; et.HorizontalAlignment = HorizontalAlignment.Left;
        _empty.Body.Children.Add(et);
    }

    /// <summary>Reads the history again (a session may have ended since) and redraws.</summary>
    public async void Reload()
    {
        if (!History.Loaded) Subline.Set("Cargando el historial…");
        if (!await History.Load()) { Subline.Set("No se pudo leer el historial: ¿está Pulso en marcha?"); return; }
        Refresh(true);
    }

    private double _w = 1200;
    protected override void Layout(double width)
    {
        _w = width;
        Arrange();
    }

    private void Arrange()
    {
        Body.Children.Clear();
        if (History.Loaded && History.Sessions.Count == 0)
        {
            Page.Detach(_empty);
            Body.Children.Add(_empty);
            return;
        }
        var kpiCols = _w >= 630 ? 5 : 2; // the dashboard's breakpoints, less its rail and margins (md 768 → 630 here)
        Body.Children.Add(Columns(kpiCols, 12, [(_kTime, 1), (_kCount, 1), (_kAvg, 1), (_kLong, 1), (_kStreak, kpiCols == 2 ? 2 : 1)]));
        var g = new List<(UIElement, int)>();
        if (_w >= 1140) { g.Add((_calCard, 7)); g.Add((_rankCard, 5)); } else { g.Add((_calCard, 12)); g.Add((_rankCard, 12)); }
        if (_w >= 884) { g.Add((_heatCard, 6)); g.Add((_trendCard, 6)); } else { g.Add((_heatCard, 12)); g.Add((_trendCard, 12)); }
        var cards = Columns(12, 24, g);
        cards.Margin = new Thickness(-12, 12, -12, 0);
        Body.Children.Add(cards);
        Page.Detach(_sesTitle); Body.Children.Add(_sesTitle);
        Page.Detach(_sesCard); Body.Children.Add(_sesCard);
        Page.Detach(_foot); Body.Children.Add(_foot);
        EnterOnce(_kTime, _kCount, _kAvg, _kLong, _kStreak, _calCard, _rankCard, _heatCard, _trendCard, _sesCard);
    }

    private void Refresh(bool animate)
    {
        _sum = History.Summarize(_days);
        Arrange();
        if (History.Sessions.Count == 0) { Subline.Set("Todavía no hay sesiones grabadas."); return; }
        var top = _sum.PerGame.FirstOrDefault();
        var finding = top is not null ? $"{top.Game.Name} se llevó el {Palette.Num(top.Share * 100, 0)} % de tus {Ui.Duration(_sum.Total)}." : $"No jugaste en los últimos {_days} días.";
        if (History.DriverDay is { } dd)
        {
            var moved = History.Games.Values.Select(gm => (gm, e: History.DriverEffect(gm.Id, true))).Where(x => x.e is { } e && Math.Abs(e.Change) > 0.05)
                .OrderByDescending(x => Math.Abs(x.e!.Change)).FirstOrDefault();
            if (moved.e is { } me) finding += $" Desde el driver del {Fmt.ShortDate(dd)}, el 1% low de {moved.gm.Name} {(me.Change > 0 ? "sube" : "baja")} un {Palette.Num(Math.Abs(me.Change) * 100, 0)} %.";
        }
        Subline.Set(finding, null, _days.ToString());

        // figures
        _kTime.Set(_sum.Total);
        var delta = _sum.PrevTotal is { } pt ? _sum.Total - pt : (double?)null;
        _kTime.DeltaText = delta is { } dl ? $"{Ui.Signed(dl / 60, 1)} h vs {_days} días anteriores" : "—";
        _kTime.Delta.Foreground = Palette.Brush(delta is null ? Palette.Muted : delta >= 0 ? Palette.Pos : Palette.Neg);
        var vals = new List<double>();
        for (var d = _sum.From; d <= History.Today; d = d.AddDays(1)) vals.Add(History.MinutesByDay.GetValueOrDefault(d));
        _spark.Set(vals.ToArray(), animate);
        _kCount.Set(_sum.Sessions.Count); _kCount.DeltaText = $"en {_days} días";
        _kAvg.Set(_sum.Avg); _kAvg.DeltaText = "por sesión";
        _kLong.Set(_sum.Longest?.Minutes); _kLong.DeltaText = _sum.Longest is { } lg ? $"{History.Game(lg.Game).Name} · {Fmt.ShortDate(lg.Start)}" : "—";
        var streak = History.Streak();
        _kStreak.Set(streak); _kStreak.DeltaText = streak == 1 ? "día seguido jugando" : "días seguidos jugando";

        _cal.Set(_sum.From, _day, animate);
        Rank(animate);
        var peak = (d: 0, h: 0, m: -1.0);
        for (var d = 0; d < 7; d++) for (var h = 0; h < 24; h++) if (_sum.DayHour[d, h] > peak.m) peak = (d, h, _sum.DayHour[d, h]);
        _heatCard.Meta = peak.m > 0 ? $"Pico: {Fmt.WeekLong[peak.d]} de {peak.h:00}:00 a {(peak.h + 1) % 24:00}:00" : "";
        _heat.Set(_sum.DayHour, _days, animate);
        Trend(animate);
        Sessions(animate);
    }

    private string? GameShown => _picked is not null && _sum.PerGame.Any(g => g.Game.Id == _picked) ? _picked : _sum.PerGame.FirstOrDefault()?.Game.Id;

    private void Rank(bool animate)
    {
        _rankCard.Meta = $"{_sum.PerGame.Count} {Fmt.Plural(_sum.PerGame.Count, "juego", "juegos")} · {Ui.Duration(_sum.Total)}";
        _rank.Children.Clear();
        var max = _sum.PerGame.FirstOrDefault()?.Minutes ?? 1;
        var shown = GameShown;
        foreach (var g in _sum.PerGame)
        {
            var active = g.Game.Id == shown;
            var c = g.Game.Color;
            var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(-10, 0, -10, 0), Background = active ? Palette.Brush(c, 0.09) : Brushes.Transparent };
            var st = new StackPanel();
            var line = new DockPanel();
            var chip = new GameChip(g.Game); DockPanel.SetDock(chip, Dock.Left); line.Children.Add(chip);
            var share = new TextBlock { Text = $"{Palette.Num(g.Share * 100, 0)} %", Width = 44, TextAlignment = TextAlignment.Right, FontFamily = Palette.Mono, FontSize = 12.5, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(share, Dock.Right); line.Children.Add(share);
            var dur = new TextBlock { Text = Ui.Duration(g.Minutes), FontFamily = Palette.Mono, FontSize = 13.5, Foreground = Palette.Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dur, Dock.Right); line.Children.Add(dur);
            var name = Ui.Text(14, active ? Palette.Text : Palette.Soft, null, g.Game.Name);
            name.Margin = new Thickness(12, 0, 8, 0);
            if (active) name.FontWeight = FontWeights.SemiBold;
            line.Children.Add(name);
            st.Children.Add(line);
            var track = new Grid { Height = 6, Margin = new Thickness(36, 7, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Palette.Brush(Draw.Cell0) });
            var fillBrush = new LinearGradientBrush(Palette.A(c, 0.35), c, 0);
            var fill = new Border { CornerRadius = new CornerRadius(3), Background = fillBrush, HorizontalAlignment = HorizontalAlignment.Left, Opacity = active ? 1 : 0.55, Width = 0 };
            track.Children.Add(fill);
            st.Children.Add(track);
            row.Child = st;
            var id = g.Game.Id;
            var target = g.Minutes / max;
            track.SizeChanged += (_, e) =>
            {
                if (!_bars.TryGetValue(id, out var sp)) _bars[id] = sp = new Spring(140, 22, 0.001, v => { });
                var sp2 = new Spring(140, 22, 0.001, v => fill.Width = Math.Max(0, v * e.NewSize.Width));
                sp2.Jump(animate ? sp.Value : target);
                sp2.To(target);
                _bars[id] = sp2;
            };
            Press.Click(row, () => { _picked = id; Rank(false); Trend(true); });
            if (!active) { row.MouseEnter += (_, _) => row.Background = Palette.Brush(c, 0.05); row.MouseLeave += (_, _) => row.Background = Brushes.Transparent; }
            _rank.Children.Add(row);
        }
        if (_sum.PerGame.Count == 0) _rank.Children.Add(Label("No jugaste en este periodo."));
    }

    private void Trend(bool animate)
    {
        var game = GameShown;
        _trendCard.Title = $"Rendimiento · {(game is null ? "—" : History.Game(game).Name)}";
        var rows = _sum.Sessions.Where(s => s.Game == game && (_low ? s.Low : s.Fps) is not null).Select(s => (s.Start, (_low ? s.Low : s.Fps)!.Value)).ToList();
        _trend.Set(rows, _sum.From, game is null ? Palette.Frames : History.Game(game).Color, History.DriverDay, animate);
        var eff = game is null ? null : History.DriverEffect(game, _low);
        _trendNote.Inlines.Clear();
        if (eff is { } e)
        {
            _trendNote.Inlines.Add(new System.Windows.Documents.Run($"Antes del driver {Palette.Num(e.Before, 0)} FPS, después {Palette.Num(e.After, 0)} FPS · "));
            _trendNote.Inlines.Add(new System.Windows.Documents.Run($"{Ui.Signed(e.Change * 100, 1)} %")
            {
                FontFamily = Palette.Mono,
                Foreground = Palette.Brush(e.Change > 0.005 ? Palette.Pos : e.Change < -0.005 ? Palette.Neg : Palette.Muted),
            });
        }
        else _trendNote.Text = History.DriverDay is not null
            ? "Pocas sesiones de este juego para comparar antes y después del driver."
            : "Sin cambio de driver en el historial: cuando actualices el de NVIDIA, aquí verás si mejoró.";
    }

    private void Sessions(bool animate)
    {
        var rows = _sum.Sessions.Where(s => _day is null || s.Day == _day).Reverse().ToList();
        _sesHead.Children.Clear();
        if (_day is { } d)
        {
            var chip = new Btn($"{Fmt.LongDate(d)}  ×", () => { _day = null; _cal.Set(_sum.From, null, false); Sessions(true); }, height: 28) { Margin = new Thickness(0, 0, 12, 0) };
            _sesHead.Children.Add(chip);
        }
        _sesCount.Text = $"{rows.Count} {Fmt.Plural(rows.Count, "sesión", "sesiones")}";
        _sesHead.Children.Add(_sesCount);
        _sesBody.Children.Clear();
        var shown = _expanded ? rows : rows.Take(8).ToList();
        _sesBody.Children.Add(new SessionTable(shown, Nav.Session, stagger: animate ? 12 : 0));
        if (rows.Count == 0) _sesBody.Children.Add(new TextBlock { Text = "No hay sesiones en este periodo.", FontSize = 13, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(12, 12, 0, 12) });
        if (rows.Count > 8)
            _sesBody.Children.Add(new Btn(_expanded ? "Ver menos" : $"Ver las {rows.Count} sesiones", () => { _expanded = !_expanded; Sessions(false); }) { Margin = new Thickness(12, 8, 0, 8) });
        _foot.Text = $"Historial de {History.Sessions.Count} {Fmt.Plural(History.Sessions.Count, "sesión", "sesiones")} en {History.DaysOfHistory} días. Sin ping en juegos sin conexión.";
    }
}
