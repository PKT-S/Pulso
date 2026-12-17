using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// «Análisis»: what you played and how it ran, over a period and for every game or one.
/// <list type="bullet">
/// <item>While a game runs, the session in progress on top, live, against your average in that game.</item>
/// <item>A row of games: choosing one filters the whole page to it.</item>
/// <item>Four figures, each with its small chart: time played, sessions, average session, streak.</item>
/// <item>Per game (or the chosen game's sheet) beside its performance per session; hours per day beside when you play.</item>
/// <item>The sessions (of the bar clicked, if one is), each opening its own page.</item>
/// </list>
/// Everything moves rather than jumps when the period or the game changes: figures roll, bars and lines spring.
/// </summary>
public sealed class AnalysisView : Page
{
    private enum Metric { Low, Fps, Stutters, Temp }

    private int _days = 30;
    private string? _game;                         // the game the page is filtered to
    private Metric _metric = Metric.Low;
    private (DateTime From, DateTime To)? _span;   // a bar of «Horas por día» clicked: only its sessions
    private bool _expanded, _loaded;
    private History.Summary _sum = new();

    private readonly Seg<int> _range = new([(7, "7 d"), (30, "30 d"), (90, "90 d"), (180, "6 meses")], 30);
    private readonly Seg<Metric> _metricSeg = new([(Metric.Low, "1% low"), (Metric.Fps, "FPS medio"), (Metric.Stutters, "Tirones/h"), (Metric.Temp, "Temperatura")], Metric.Low);
    private readonly GameFilter _filter = new();
    private readonly Kpi _kTime = new("Tiempo jugado", Palette.Frames, Ui.Duration), _kCount = new("Sesiones", Palette.Gpu, v => Palette.Num(v, 0)),
        _kAvg = new("Media por sesión", Palette.Cpu, Ui.Duration), _kStreak = new("Racha actual", Palette.Net, v => $"{Palette.Num(v, 0)} {(Math.Round(v) == 1 ? "día" : "días")}");
    private readonly SparkBars _sTime = new(Palette.Frames), _sCount = new(Palette.Gpu), _sAvg = new(Palette.Cpu);
    private readonly DayDots _sStreak = new(Palette.Net);
    private readonly DayBars _bars = new();
    private readonly DayHourHeat _heat = new();
    private readonly TrendChart _trend = new();
    private readonly Card _gameCard, _trendCard, _daysCard, _heatCard, _causeCard, _expCard, _sesCard, _empty;
    // «Red»: where the network lags came from, and the latest ones with what was going on
    private readonly Card _netCauseCard, _netListCard;
    // «GPU» and «CPU»: who set the FPS and the GPU's limits; the CPU's limits and the other programs in your games
    private readonly Card _boundCard, _gpuLimCard, _cpuLimCard, _procCard;
    // «Memoria» and «Disco»: how often each was at its limit, and how they are (paging file; space, health)
    private readonly Card _memLimCard, _memCard, _diskLimCard, _diskCard;
    // «Tu PC»: the settings that cost performance, and what went wrong (Windows' event logs)
    private readonly Card _checkCard, _stabCard;
    // «Tus pruebas» (notes and overlays, with and without) and «Qué te haría ganar más» (the causes, per hour)
    private readonly Card _tagCard, _gainCard;
    // «Tu internet por horas» and «Consumo»: a bar per hour of the day, a bar per day
    private readonly Card _hourCard, _energyCard;
    private readonly SparkBars _hourBars = new(Palette.Net) { Height = 72 }, _energyBars = new(Palette.Warn) { Height = 72 };
    private int _pcGen;
    private string? _cpuName, _gpuName;
    private List<CheckItem>? _checks;
    private int _hwGen;
    private int _netGen;
    private readonly Btn _expBtn;
    private int _stutterGen;
    private readonly Border _gameHost = new();
    private readonly WrapPanel _daysLegend = Legend(), _trendLegend = Legend();
    private readonly TextBlock _trendNote = Label("", 12.5), _sesCount = Label(""), _foot = Label("");
    private readonly StackPanel _sesHead = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _sesBody = new();
    private readonly LiveSession _live;
    private string? _gameShown;                     // what the game card shows (null: the list), to animate only on change
    private readonly Dictionary<string, Spring> _bars0 = [];

    public AnalysisView(INav nav) : base(nav)
    {
        H1.Text = "Análisis";
        HeadRight.Children.Insert(0, _range);
        HeadRight.Children.Insert(0, new Btn("Exportar", Export, icon: Icons.Stroke(Icons.Export, Palette.Text, 13)) { Margin = new Thickness(0, 0, 10, 0) });
        _range.Changed += v => { _days = v; _span = null; _expanded = false; Refresh(true); };
        _metricSeg.Changed += v => { _metric = v; Trend(true); };
        _filter.Changed += id => SetGame(id);
        _live = new LiveSession(nav.Live);

        _gameCard = NewCard(Palette.Gpu, "Por juego");
        _gameCard.Body.Children.Add(_gameHost);

        _trendCard = NewCard(Palette.Net, "Rendimiento");
        _trendCard.MetaElement(_metricSeg);
        var tb = new StackPanel();
        tb.Children.Add(_trend);
        tb.Children.Add(_trendLegend);
        _trendNote.TextWrapping = TextWrapping.Wrap; _trendNote.Margin = new Thickness(0, 6, 0, 0);
        tb.Children.Add(_trendNote);
        _trendCard.Body.Children.Add(tb);
        _trend.PointClicked += id => { if (History.ById(id) is { } s) Nav.Session(s); };

        _daysCard = NewCard(Palette.Frames, "Horas por día");
        var db = new StackPanel();
        db.Children.Add(_bars);
        db.Children.Add(_daysLegend);
        _daysCard.Body.Children.Add(db);
        _bars.BucketClicked += (from, to) =>
        {
            _span = _span?.From == from ? null : (from, to);
            _expanded = false;
            _bars.Select(_span?.From);
            Sessions(true);
        };

        _heatCard = NewCard(Palette.Cpu, "Cuándo juegas");
        var hb = new StackPanel();
        hb.Children.Add(_heat);
        var heatLegend = Legend();
        heatLegend.Children.Add(Label("Menos", 12));
        foreach (var c in Draw.Heat) heatLegend.Children.Add(new Rectangle { Width = 11, Height = 11, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(c), Margin = new Thickness(c == Draw.Heat[0] ? 8 : 3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        heatLegend.Children.Add(new TextBlock { Text = "Más", FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        hb.Children.Add(heatLegend);
        _heatCard.Body.Children.Add(hb);

        _causeCard = NewCard(Palette.Neg, "Causas de los tirones");
        _netCauseCard = NewCard(Palette.Net, "Causas de los tirones de red");
        _netListCard = NewCard(Palette.Net, "Últimos tirones de red");
        _boundCard = NewCard(Palette.Gpu, "Quién marca tus FPS");
        _gpuLimCard = NewCard(Palette.Gpu, "Límites de la GPU");
        _cpuLimCard = NewCard(Palette.Cpu, "Límites de la CPU");
        _procCard = NewCard(Palette.Cpu, "Programas en tus partidas");
        _memLimCard = NewCard(Palette.Ram, "Límites de la memoria");
        _memCard = NewCard(Palette.Ram, "Memoria y paginación");
        _diskLimCard = NewCard(Palette.Disk, "Límites del disco");
        _diskCard = NewCard(Palette.Disk, "Tu disco");
        _expCard = NewCard(Palette.Warn, "Prueba de tirones");
        _checkCard = NewCard(Palette.Pos, "Revisión del PC");
        _stabCard = NewCard(Palette.Neg, "Estabilidad");
        _tagCard = NewCard(Palette.Warn, "Tus pruebas");
        _gainCard = NewCard(Palette.Pos, "Qué te haría ganar más");
        _hourCard = NewCard(Palette.Net, "Tu internet por horas");
        _energyCard = NewCard(Palette.Warn, "Consumo");
        _expBtn = new Btn("Empezar la prueba", ToggleExperiment, height: 28);
        _expCard.MetaElement(_expBtn);

        _kTime.Body.Children.Add(_sTime);
        _kCount.Body.Children.Add(_sCount);
        _kAvg.Body.Children.Add(_sAvg);
        _kStreak.Body.Children.Add(_sStreak);
        _sAvg.Tip = i => _sum.Sessions.ElementAtOrDefault(i) is { } s ? [$"{History.Game(s.Game).Name} · {Fmt.ShortDate(s.Start)}", $"`{Ui.Duration(s.Minutes)}`"] : [];

        // a card like every other (title, and the count where the others have their meta), not a heading over it
        _sesHead.Children.Add(_sesCount);
        _sesCard = NewCard(Palette.Frames, "Sesiones");
        _sesCard.MetaElement(_sesHead);
        _sesCard.Body.Children.Add(_sesBody);
        _sesBody.Margin = new Thickness(-12, 4, -12, -4);
        _foot.Margin = new Thickness(0, -12, 0, 0);

        _empty = NewCard(Palette.Frames, "Tu primera sesión");
        var et = Label("Abre un juego con el agente de Pulso en marcha. Cuando lleve 15 segundos en primer plano a pantalla completa, la sesión se graba sola: FPS, 1% low, temperaturas, ping y cada tirón. Las sesiones de menos de 2 minutos se descartan.", 14, Palette.Soft);
        et.TextWrapping = TextWrapping.Wrap; et.MaxWidth = 640; et.HorizontalAlignment = HorizontalAlignment.Left;
        _empty.Body.Children.Add(et);
    }

    private static WrapPanel Legend() => new() { Margin = new Thickness(0, 10, 0, 0), MinHeight = 18 };


    /// <summary>Reads the history again (a session may have ended since) and redraws.</summary>
    public async void Reload()
    {
        if (!History.Loaded) Subline.Set("Cargando el historial…");
        if (!await History.Load()) { Subline.Set("No se pudo leer el historial: ¿está Pulso en marcha?"); return; }
        // Test aid (with a demo): PULSO_WIDGET_GAME=<exe> and PULSO_WIDGET_METRIC=low|fps|stutters|temp open the page so.
        if (Program.Demo && !_loaded)
        {
            if (Environment.GetEnvironmentVariable("PULSO_WIDGET_GAME") is { Length: > 0 } tg) { _game = tg; }
            if (Enum.TryParse<Metric>(Environment.GetEnvironmentVariable("PULSO_WIDGET_METRIC"), true, out var tm)) { _metric = tm; _metricSeg.Pick(tm, false); }
        }
        if (_game is not null && !History.Games.ContainsKey(_game)) _game = null;
        Refresh(true);
    }

    /// <summary>The live feed (only while this page is shown): the session in progress.</summary>
    public void Live(Snapshot? s)
    {
        if (s is not null && _cpuName is null && s.Raw.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            _cpuName = s.Raw.O("cpu").S("name");
            _gpuName = s.Raw.O("gpu").S("name");
        }
        var was = _live.On;
        var ended = _live.Update(s);
        if (was != _live.On) Arrange();
        if (_live.On && !was) Ui.Enter(_live, 0);
        // the session just recorded: read the history again once the agent has written it
        if (ended) _ = Task.Delay(2500).ContinueWith(_ => Dispatcher.Invoke(Reload));
    }

    private void SetGame(string? id)
    {
        if (id == _game) return;
        _game = id; _span = null; _expanded = false;
        _filter.Pick(id);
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
            if (_live.On) { _live.Layout(_w >= 884); Detach(_live); _live.Margin = new Thickness(0, 0, 0, 12); Body.Children.Add(_live); }
            Detach(_empty);
            Body.Children.Add(_empty);
            return;
        }
        var wide = _w >= 884;
        if (_live.On)
        {
            _live.Layout(wide);
            Detach(_live); _live.Margin = new Thickness(0, 0, 0, 16);
            Body.Children.Add(_live);
        }
        Detach(_filter); _filter.Margin = new Thickness(0, 0, 0, 14);
        Body.Children.Add(_filter);
        var kpiCols = _w >= 630 ? 4 : 2;
        Body.Children.Add(Columns(kpiCols, 12, [(_kTime, 1), (_kCount, 1), (_kAvg, 1), (_kStreak, 1)]));
        var g = new List<(UIElement, int)>();
        var half = wide ? 6 : 12;
        g.Add((_gameCard, half)); g.Add((_trendCard, half));
        g.Add((_daysCard, half)); g.Add((_heatCard, half));
        g.Add((_causeCard, half)); g.Add((_expCard, half));
        g.Add((_tagCard, half)); g.Add((_gainCard, half));
        // every area a pair of twin cards in the same grid (where from · the latest), then the sessions the full width
        g.Add((_netCauseCard, half)); g.Add((_netListCard, half));
        g.Add((_hourCard, half)); g.Add((_energyCard, half));
        g.Add((_boundCard, half)); g.Add((_gpuLimCard, half));
        g.Add((_cpuLimCard, half)); g.Add((_procCard, half));
        g.Add((_memLimCard, half)); g.Add((_memCard, half));
        g.Add((_diskLimCard, half)); g.Add((_diskCard, half));
        g.Add((_checkCard, half)); g.Add((_stabCard, half));
        g.Add((_sesCard, 12));
        var cards = Columns(12, 24, g);
        cards.Margin = new Thickness(-12, 12, -12, 0);
        Body.Children.Add(cards);
        Detach(_foot); Body.Children.Add(_foot);
        EnterOnce(_filter, _kTime, _kCount, _kAvg, _kStreak, _gameCard, _trendCard, _daysCard, _heatCard, _causeCard, _expCard, _netCauseCard, _netListCard, _boundCard, _gpuLimCard, _cpuLimCard, _procCard, _memLimCard, _memCard, _diskLimCard, _diskCard, _checkCard, _stabCard, _tagCard, _gainCard, _hourCard, _energyCard, _sesCard);
    }

    private void Refresh(bool animate)
    {
        var first = !_loaded;
        _loaded = true;
        _sum = History.Summarize(_days, _game);
        Arrange();
        if (History.Sessions.Count == 0) { Subline.Set("Todavía no hay sesiones grabadas."); return; }
        var chips = _sum.PerGame.Select(p => p.Game).ToList();
        if (_game is { } sel && chips.All(c => c.Id != sel)) chips.Add(History.Game(sel)); // chosen, though not played in this period
        _filter.Set(chips, _game);
        Subline.Set(Finding(), null, $"{_days}{_game}");

        // ---- the four figures, rolling from what they showed
        var roll = !first;
        _kTime.Set(_sum.Total, roll);
        var delta = _sum.PrevTotal is { } pt ? _sum.Total - pt : (double?)null;
        _kTime.DeltaText = delta is { } dl ? $"{Ui.Signed(dl / 60, 1)} h vs {_days} días anteriores" : "sin periodo anterior que comparar";
        _kTime.Delta.Foreground = Palette.Brush(delta is null ? Palette.Muted : delta >= 0 ? Palette.Pos : Palette.Neg);
        var perDay = new double[_days]; var countDay = new double[_days];
        foreach (var s in _sum.Sessions)
        {
            var i = (int)(s.Day - _sum.From).TotalDays;
            if (i >= 0 && i < _days) { perDay[i] += s.Minutes; countDay[i]++; }
        }
        _sTime.Set(perDay, animate);
        _kCount.Set(_sum.Sessions.Count, roll);
        var dc = _sum.PrevCount is { } pc ? _sum.Sessions.Count - pc : (int?)null; // sessions vs the period before
        _kCount.DeltaText = dc is { } dn ? $"{Ui.Signed(dn, 0)} vs {_days} días anteriores" : "sin periodo anterior que comparar";
        _kCount.Delta.Foreground = Palette.Brush(dc is null or 0 ? Palette.Muted : dc > 0 ? Palette.Pos : Palette.Neg);
        _sCount.Set(countDay, animate);
        _sCount.Tip = i => { var day = _sum.From.AddDays(i); var n = _sum.Sessions.Count(s => s.Day == day); return [Fmt.LongDate(day), n > 0 ? $"`{n}` {Fmt.Plural(n, "sesión", "sesiones")}" : "Sin sesiones"]; };
        _sTime.Tip = i => { var day = _sum.From.AddDays(i); return [Fmt.LongDate(day), perDay[i] > 0 ? $"`{Ui.Duration(perDay[i])}`" : "Sin jugar"]; };
        _kAvg.Set(_sum.Sessions.Count > 0 ? _sum.Avg : null, roll);
        _kAvg.DeltaText = _sum.Longest is { } lg ? $"la más larga, {Ui.Duration(lg.Minutes)} · {Fmt.ShortDate(lg.Start)}" : "—";
        _sAvg.Set(_sum.Sessions.Select(s => s.Minutes).ToArray(), animate);
        var streak = History.Streak(_game);
        _kStreak.Set(streak, roll);
        var best = History.BestStreak(_game);
        _kStreak.DeltaText = best > 0 ? $"récord: {best} {Fmt.Plural(best, "día", "días")} seguidos" : "sin días jugados";
        var days = History.DayMinutes(_game);
        _sStreak.Set(Enumerable.Range(0, DayDots.N).Select(i => days.GetValueOrDefault(History.Today.AddDays(i - (DayDots.N - 1)))).ToArray(), animate);

        GameCard(animate);
        Trend(animate);

        // ---- hours per day, when you play
        _bars.Set(_sum.From, _days, _sum.Sessions, _span?.From, animate);
        _daysCard.Title = _bars.Weeks ? "Horas por semana" : "Horas por día";
        _daysCard.Meta = _sum.Total > 0 ? $"{Ui.Duration(_sum.Total)} en {_days} días" : "";
        GameLegend(_daysLegend, _sum.Sessions.Select(s => s.Game).Distinct());
        var peak = (d: 0, h: 0, m: -1.0);
        for (var d = 0; d < 7; d++) for (var h = 0; h < 24; h++) if (_sum.DayHour[d, h] > peak.m) peak = (d, h, _sum.DayHour[d, h]);
        _heatCard.Meta = peak.m > 0 ? $"Pico: {Fmt.WeekLong[peak.d]} de {peak.h:00}:00 a {(peak.h + 1) % 24:00}:00" : "";
        _heat.Set(_sum.DayHour, _days, animate);
        StutterCards();
        NetCards();
        HwCards();
        PcCards();
        TagCard();
        EnergyCard(animate);
        Sessions(animate);
    }

    // ------------------------------------------------------------------ your tests, and what would gain most
    /// <summary>«Tus pruebas»: each note and each overlay of the period, its sessions against the rest of their game.</summary>
    private void TagCard()
    {
        var results = Tags.Compare(_sum.Sessions, History.Sessions);
        var rows = new StackPanel();
        var k = 0;
        foreach (var r in results.Take(6))
        {
            var title = r.Overlay ? $"Con {r.Tag}" : $"«{r.Tag}»";
            string text;
            var tone = Palette.Muted;
            if (r.With < 2)
                text = r.Overlay ? $"En {r.With} sesión: con una más ya se puede comparar." : $"En {r.With} sesión: escríbela en otra más y se podrá comparar.";
            else if (r.Without < 2)
                text = r.Overlay ? $"En todas tus partidas: no hay ninguna sin {r.Tag} con la que comparar. Desactívala unas partidas y aquí saldrá si cambia algo."
                                 : "No hay sesiones del mismo juego sin ella con las que comparar.";
            else if (r.Low is not { } low)
                text = $"{r.With} con y {r.Without} sin, pero sin 1% low que comparar.";
            else
            {
                var range = r.LowLo is { } lo && r.LowHi is { } hi ? $" (entre {Bound(lo)} y {Bound(hi)} %)" : "";
                var verdict = r.Real == true ? "un cambio real" : "cabe en lo que varían tus sesiones";
                var st = r.Stutters is { } s ? $" Tirones por hora, {Ui.Signed(s * 100, 0)} %{(r.StuttersReal == true ? ", también real" : "")}." : "";
                text = $"{r.With} {Fmt.Plural(r.With, "sesión", "sesiones")} con y {r.Without} sin. 1% low {Ui.Signed(low * 100, 0)} %{range}: {verdict}.{st}";
                if (r.Real == true) tone = low > 0 ? Palette.Pos : Palette.Neg;
            }
            rows.Children.Add(PcRow(tone, title, text, k++ > 0));
        }
        if (rows.Children.Count == 0)
            rows.Children.Add(PcRow(Palette.Muted, "Sin pruebas todavía", "Escribe una nota en tus sesiones («sin Discord», «EXPO off», «ratón nuevo») y aquí se compara cómo fueron con y sin ella. Las superposiciones que se enganchan al juego (Discord, Steam, NVIDIA…) salen solas.", false));
        _tagCard.Meta = results.Count > 0 ? $"{results.Count} {Fmt.Plural(results.Count, "prueba", "pruebas")}" : "";
        CardBody(_tagCard, rows, "Cada sesión se compara con las de su juego sin esa nota o superposición, con el mismo intervalo del 95 % que «¿mejoró de verdad?».");
    }

    /// <summary>«Qué te haría ganar más»: the period's stutter causes as stutters per hour, with what to try for each.</summary>
    private void GainCard(PeriodCauses? c)
    {
        var hours = (c?.Minutes is > 0 ? c.Minutes.Value : _sum.Total) / 60;
        var levers = Gains.Of(c?.Causes ?? [], hours);
        var rows = new StackPanel();
        var k = 0;
        foreach (var l in levers)
            rows.Children.Add(PcRow(CauseColor(l.Title), l.Title, $"{Palette.Num(l.PerHour, 1)} tirones por hora, el {Palette.Num(l.Share * 100, 0)} % de todos. {l.Try}", k++ > 0));
        if (rows.Children.Count == 0)
            rows.Children.Add(PcRow(Palette.Muted, "Nada que mejorar a la vista", c is null ? "Sin conexión con el agente de Pulso." : "Sin tirones analizados en este periodo: juega una partida y aquí saldrá qué te costó más.", false));
        _gainCard.Meta = levers.Count > 0 ? $"{Palette.Num(levers.Sum(l => l.PerHour), 1)} tirones/h en estas" : "";
        var warn = _checks?.Count(x => x.Status == "warn") ?? 0;
        CardBody(_gainCard, rows, "De más a menos tirones por hora de juego: lo de arriba es lo que más se notaría." + (warn > 0 ? $" Además, la «Revisión del PC» tiene {warn} {Fmt.Plural(warn, "cosa", "cosas")} para cambiar." : ""));
    }

    // ------------------------------------------------------------------ your internet by the hour, and the energy
    /// <summary>A row of small labels under a bar chart: first, middle and last.</summary>
    private static Grid Axis(string a, string b, string c)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (t, h) in new[] { (a, HorizontalAlignment.Left), (b, HorizontalAlignment.Center), (c, HorizontalAlignment.Right) })
        { var l = Label(t, 11.5); l.HorizontalAlignment = h; g.Children.Add(l); }
        return g;
    }

    /// <summary>«Tu internet por horas»: network lags with a game open, per hour of play at each hour of the day.</summary>
    private void HourCard(List<NetLag> lags, bool offline)
    {
        var games = lags.Where(l => l.Exe is not null).ToList();
        var played = NetHours.Played(_sum.Sessions);
        var rate = NetHours.Rate(played, games.Select(l => l.Start));
        _hourBars.Set(rate.Select(r => r ?? 0).ToArray(), true);
        _hourBars.Tip = i => [$"De {i} a {(i + 1) % 24} h", rate[i] is { } r ? $"`{Palette.Num(r, 1)}` tirones de red por hora" : "Menos de media hora jugada", $"{Ui.Duration(played[i] * 60)} jugadas"];
        var rows = new StackPanel();
        rows.Children.Add(_hourBars.Parent is Panel p0 ? Detached(_hourBars, p0) : _hourBars);
        rows.Children.Add(Axis("0 h", "12 h", "23 h"));
        var foot = new List<string>();
        var known = Enumerable.Range(0, 24).Where(i => rate[i] is not null).ToList();
        if (offline) foot.Add("Sin conexión con el agente de Pulso.");
        else if (known.Count < 3) foot.Add("Juega a distintas horas y aquí se verá si tu internet va peor a alguna.");
        else
        {
            var worst = known.MaxBy(i => rate[i]!.Value);
            var best = known.MinBy(i => rate[i]!.Value);
            foot.Add(rate[worst] is > 0
                ? $"Peor, de {worst} a {(worst + 1) % 24} h: {Palette.Num(rate[worst], 1)} tirones de red por hora de juego; mejor, de {best} a {(best + 1) % 24} h ({Palette.Num(rate[best], 1)})."
                : "Ningún tirón de red jugando, a ninguna hora.");
            // the ping too: sessions that started around the worst hour against the rest
            var near = _sum.Sessions.Where(s => s.Ping is not null && Math.Abs(s.Start.Hour - worst) <= 1).ToList();
            var rest = _sum.Sessions.Where(s => s.Ping is not null && Math.Abs(s.Start.Hour - worst) > 1).ToList();
            if (near.Count >= 2 && rest.Count >= 2 && rate[worst] is > 0)
                foot.Add($"Ping medio a esas horas, {Palette.Num(near.Average(s => s.Ping!.Value), 0)} ms; el resto, {Palette.Num(rest.Average(s => s.Ping!.Value), 0)} ms.");
        }
        _hourCard.Meta = games.Count > 0 ? $"{games.Count} {Fmt.Plural(games.Count, "tirón", "tirones")} jugando" : "";
        CardBody(_hourCard, rows, string.Join(" ", foot));
    }

    /// <summary>An interval's bound as a signed percentage: with a decimal near zero, so «−0,3» is not shown as «0» next
    /// to «un cambio real».</summary>
    private static string Bound(double frac) => Ui.Signed(frac * 100, Math.Abs(frac * 100) < 1.5 ? 1 : 0);

    private static UIElement Detached(UIElement e, Panel from) { from.Children.Remove(e); return e; }

    /// <summary>«Consumo»: kWh of the graphics card and the CPU per day of the period, and what it cost.</summary>
    private void EnergyCard(bool animate)
    {
        var price = Settings.Current?.EnergyPrice ?? 0.15;
        var perDay = new double[_days];
        foreach (var s in _sum.Sessions)
        {
            var i = (int)(s.Day - _sum.From).TotalDays;
            if (i >= 0 && i < _days && Energy.Wh(s) is { } wh) perDay[i] += wh / 1000;
        }
        _energyBars.Set(perDay, animate);
        _energyBars.Tip = i => [Fmt.LongDate(_sum.From.AddDays(i)), perDay[i] > 0 ? $"`{Palette.Num(perDay[i], 2)}` kWh · {Palette.Num(perDay[i] * price, 2)} €" : "Sin jugar"];
        var rows = new StackPanel();
        rows.Children.Add(_energyBars.Parent is Panel p0 ? Detached(_energyBars, p0) : _energyBars);
        rows.Children.Add(Axis(Fmt.ShortDate(_sum.From), "", Fmt.ShortDate(_sum.From.AddDays(_days - 1))));
        var measured = _sum.Sessions.Where(s => Energy.Wh(s) is not null).ToList();
        var kwh = perDay.Sum();
        var foot = new List<string>();
        if (measured.Count == 0) foot.Add("Sin sesiones con el consumo medido en este periodo.");
        else
        {
            var hours = measured.Sum(s => s.Minutes) / 60;
            if (hours > 0) foot.Add($"{Palette.Num(kwh * 1000 / hours, 0)} W de media jugando.");
            var top = measured.GroupBy(s => s.Game).Select(g => (Game: g.Key, W: g.Sum(s => Energy.Wh(s)!.Value) / Math.Max(0.01, g.Sum(s => s.Minutes) / 60))).MaxBy(x => x.W);
            if (_game is null && measured.Select(s => s.Game).Distinct().Count() > 1) foot.Add($"El que más gasta: {History.Game(top.Game).Name}, {Palette.Num(top.W, 0)} W.");
            foot.Add($"Solo la gráfica{(measured.Any(s => s.CpuWh is not null) ? " y la CPU" : "")}: la placa, la RAM, los ventiladores y la pantalla suman algo más.");
            if (measured.Any(s => s.CpuWh is null) && measured.Any(s => s.CpuWh is not null)) foot.Add("La CPU, desde el 17 dic.");
            foot.Add($"A {Palette.Num(price, 2)} €/kWh (se cambia en Ajustes).");
        }
        _energyCard.Meta = kwh > 0 ? $"{Palette.Num(kwh, 1)} kWh · {Palette.Num(kwh * price, 2)} €" : "";
        CardBody(_energyCard, rows, string.Join(" ", foot));
    }

    // ------------------------------------------------------------------ your PC: the review and its stability
    /// <summary>A finding as a row: a dot in its colour, what it is, and a line or two on it.</summary>
    private static FrameworkElement PcRow(Color tone, string title, string text, bool rule)
    {
        var row = new Grid { Margin = new Thickness(0, rule ? 0 : 2, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (rule) { var r = Ui.Rule(); Grid.SetColumnSpan(r, 2); row.Children.Add(r); }
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(tone), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, rule ? 15 : 7, 0, 0) };
        row.Children.Add(dot);
        var txt = new StackPanel { Margin = new Thickness(0, rule ? 9 : 1, 0, 9) };
        Grid.SetColumn(txt, 1);
        txt.Children.Add(Ui.Text(13.5, Palette.Text, Palette.SansSemi, title));
        var t = Label(text, 12.5);
        t.TextWrapping = TextWrapping.Wrap; t.LineHeight = 18; t.Margin = new Thickness(0, 2, 0, 0);
        txt.Children.Add(t);
        row.Children.Add(txt);
        return row;
    }

    /// <summary>Both «Tu PC» cards: the review (read once per run: it does not change between pages) and what went
    /// wrong in the period, drawn when their answers arrive.</summary>
    private async void PcCards()
    {
        var gen = ++_pcGen;
        // the review wants the CPU's and GPU's names (from the live feed): a moment for the first snapshot
        for (var i = 0; i < 10 && _checks is null && _cpuName is null && !Program.Demo; i++) await Task.Delay(300);
        _checks ??= await PcCheck.Run(_cpuName, _gpuName);
        var events = await History.PcEvents(_days);
        if (gen != _pcGen) return;

        var rows = new StackPanel();
        var k = 0;
        foreach (var c in _checks)
            rows.Children.Add(PcRow(c.Status switch { "warn" => Palette.Warn, "info" => Palette.Frames, _ => Palette.Pos }, c.Title, c.Text, k++ > 0));
        var warn = _checks.Count(c => c.Status == "warn");
        _checkCard.Meta = _checks.Count == 0 ? "" : warn > 0 ? $"{warn} para cambiar" : "todo en orden";
        CardBody(_checkCard, rows, _checks.Count == 0 ? "No se ha podido leer la configuración." : "Pulso solo lo lee: no cambia nada. Cada punto dice dónde se cambia.");

        var srows = new StackPanel();
        var list = (events ?? []).Where(e => _game is null || e.Exe is null || e.Exe == _game).ToList();
        k = 0;
        foreach (var kind in PcEvent.Kinds)
        {
            var of = list.Where(e => e.Kind == kind).ToList();
            if (of.Count == 0) continue;
            var parts = new List<string> { $"{of.Count} {Fmt.Plural(of.Count, "vez", "veces")}, la última {Updates.Ago(of[0].When)} ({Fmt.Clock(of[0].When)})." };
            var inGame = of.Where(e => e.Session is not null).ToList();
            if (inGame.Count > 0)
            {
                var games = inGame.Select(e => History.ById(e.Session!.Value)).Where(s => s is not null).Select(s => History.Game(s!.Game).Name).Distinct().ToList();
                parts.Add(inGame.Count == of.Count ? $"Todas jugando ({string.Join(", ", games)})." : $"{inGame.Count} jugando ({string.Join(", ", games)}).");
            }
            var drivers = of.Where(e => e.Driver is not null).Select(e => e.Driver!).Distinct().ToList();
            if (of.Count >= 2 && drivers.Count == 1 && kind is "gpu_reset" or "gpu_error" or "game_crash") parts.Add($"Todas con el driver {drivers[0]}.");
            if (of.Select(e => e.Detail).Where(d => d is not null && kind == "whea").Distinct().ToList() is { Count: > 0 } kinds) parts.Add(Diagnosis.Low(string.Join(", ", kinds!)) + ".");
            parts.Add(PcEvent.Meaning(kind));
            srows.Children.Add(PcRow(PcEvent.Tone(kind), PcEvent.Name(kind), string.Join(" ", parts), k++ > 0));
        }
        if (events is not null && srows.Children.Count == 0)
            srows.Children.Add(PcRow(Palette.Pos, "Sin cuelgues ni errores", $"Ni reinicios del driver de la gráfica, ni errores de hardware, ni apagados inesperados en {_days} días.", false));
        _stabCard.Meta = list.Count > 0 ? $"{list.Count} en {_days} días" : "";
        CardBody(_stabCard, srows, events is null ? "Sin conexión con el agente de Pulso." : "Del registro de eventos de Windows: los reinicios del driver de la gráfica, los errores de hardware (WHEA), los apagados sin cerrar Windows y los cierres de tus juegos.");
    }

    // ------------------------------------------------------------------ export
    /// <summary>Your sessions and every stutter as two CSV files in Documents\\Pulso, in the format a Spanish Excel opens
    /// as is (";" between columns, decimal comma, UTF-8 with its mark). Nothing leaves the PC.</summary>
    private async void Export()
    {
        try
        {
            var es = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
            string N(double? v, int d = 1) => v is { } x ? Math.Round(x, d).ToString(es) : "";
            string Q(string? s) => s is null ? "" : s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Pulso");
            System.IO.Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyy-MM-dd");
            var sb = new System.Text.StringBuilder("Id;Juego;Inicio;Minutos;FPS medio;1% low;0,1% low;GPU máx. °C;CPU máx. °C;Ping ms;Tirones;Tirones/min;Driver;RAM MT/s;Windows;Versión del juego;Latencia de PC ms;Red\r\n");
            foreach (var s in History.Sessions)
                sb.Append(string.Join(';', s.Id, Q(History.Game(s.Game).Name), s.Start.ToString("yyyy-MM-dd HH:mm"), N(s.Minutes), N(s.Fps), N(s.Low), N(s.Low01), N(s.GpuMax, 0), N(s.CpuMax, 0),
                    N(s.Ping, 0), s.Stutters, N(s.Minutes > 0 ? s.Stutters / s.Minutes : null, 2), Q(s.Driver), s.RamSpeed?.ToString() ?? "", Q(s.OsBuild), Q(s.GameVersion), N(s.PcLatency),
                    s.NetLink switch { "wifi" => "Wi-Fi", "cable" => "Cable", _ => "" })).Append("\r\n");
            var sessions = System.IO.Path.Combine(dir, $"pulso-sesiones-{stamp}.csv");
            await System.IO.File.WriteAllTextAsync(sessions, sb.ToString(), new System.Text.UTF8Encoding(true));

            var ev = new System.Text.StringBuilder("Sesión;Juego;Momento;Segundo de la sesión;ms;Causa;Detalle\r\n");
            var byId = History.Sessions.ToDictionary(s => s.Id);
            foreach (var e in await History.AllEvents())
            {
                if (!byId.TryGetValue(e.Session, out var s)) continue;
                ev.Append(string.Join(';', e.Session, Q(History.Game(s.Game).Name), s.Start.AddSeconds(e.T).ToString("yyyy-MM-dd HH:mm:ss"), N(e.T), N(e.Ms), Q(e.Cause), Q(e.Detail))).Append("\r\n");
            }
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(dir, $"pulso-tirones-{stamp}.csv"), ev.ToString(), new System.Text.UTF8Encoding(true));
            Nav.Toast("Exportado a Documentos\\Pulso: tus sesiones y cada tirón, en CSV", Palette.Pos, "Abrir carpeta", () =>
            {
                try
                {
                    var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, $"/select,\"{sessions}\"") { UseShellExecute = false })?.Dispose();
                }
                catch { /* no Explorer */ }
            });
        }
        catch { Nav.Toast("No se ha podido exportar", Palette.Neg); }
    }

    // ------------------------------------------------------------------ causes and the experiment
    private static readonly string[] CondName = ["Todo normal", "Sensores de Pulso en pausa", "Apps en el CCD sin V-Cache", "Las dos cosas"];

    private static Color CauseColor(string c) => c switch
    {
        "Driver" => Palette.Disk,
        "Pico de CPU" => Palette.Cpu,
        "Pico de GPU" => Palette.Gpu,
        "Pico de ping" => Palette.Net,
        "Segundo plano" or "Cambio de presentación" or "Espera al presentar" or "Mantenimiento de Windows" => Palette.Warn,
        _ => Palette.Muted,
    };

    /// <summary>Both cards ask the agent (they are not in the history): drawn when the answers arrive.</summary>
    /// <summary>The network lags of the period (and game): asked of the agent, drawn when they arrive.</summary>
    private async void NetCards()
    {
        var gen = ++_netGen;
        var lags = await History.NetLags(days: _days, exe: _game);
        if (gen != _netGen) return;
        var list = lags ?? [];
        var rows = new StackPanel();
        var max = NetLag.Causes.Select(c => list.Count(l => l.Cause == c)).DefaultIfEmpty(0).Max();
        var k = 0;
        foreach (var cause in NetLag.Causes)
        {
            var of = list.Where(l => l.Cause == cause).ToList();
            var n = of.Count;
            var secs = of.Sum(l => l.Seconds);
            var name = NetLag.Name(cause, list.FirstOrDefault(l => l.Link is not null)?.Link);
            var what = cause switch
            {
                "busy" => "Tu propia conexión iba llena (descargas o subidas) y el ping subió con ella.",
                "local" => "El ping a tu router subió: Wi‑Fi, cable o router, antes de internet.",
                "isp" => "Tu router bien y el ping a internet mal: tu proveedor o la línea.",
                "server" => "Tu internet bien y solo el servidor del juego mal: el servidor o su ruta.",
                _ => "Subidas pequeñas a la vez, sin un tramo que destaque.",
            };
            rows.Children.Add(SessionView.CauseRow(name, n == 0 ? "—" : $"{n} · {(secs < 120 ? $"{Palette.Num(secs, 0)} s" : $"{Palette.Num(secs / 60, 0)} min")}",
                max == 0 ? 0 : (double)n / max, double.NaN, NetLag.Tone(cause), k++ * 0.05, [name, $"`{n}` {Fmt.Plural(n, "tirón", "tirones")}", what]));
        }
        var foot = new List<string>();
        if (lags is null) foot.Add("Sin conexión con el agente de Pulso.");
        else if (list.Count == 0) foot.Add("Ningún tirón de red en este periodo.");
        else
        {
            var top = list.GroupBy(l => l.Cause).MaxBy(g => g.Count())!;
            foot.Add($"La mayoría ({Palette.Num(100.0 * top.Count() / list.Count, 0)} %): {NetLag.Name(top.Key, top.First().Link).ToLowerInvariant()}.");
            var hour = list.GroupBy(l => l.Start.Hour).MaxBy(g => g.Count())!;
            if (hour.Count() >= 3) foot.Add($"La hora con más: de {hour.Key} a {(hour.Key + 1) % 24} h ({hour.Count()}).");
            var during = list.Count(l => l.Exe is not null);
            foot.Add($"{during} de {list.Count} con un juego abierto.");
        }
        _netCauseCard.Meta = list.Count > 0 ? $"{list.Count} {Fmt.Plural(list.Count, "tirón", "tirones")}" : "";
        CardBody(_netCauseCard, rows, string.Join(" ", foot));
        HourCard(list, lags is null);
        _netListCard.Meta = list.Count > 5 ? $"5 de {list.Count}" : "";
        CardBody(_netListCard, new NetLagList(list, 5, showGame: _game is null, "Tu red ha ido estable: ningún tirón."),
            lags is null ? "" : "Pulso mide cada segundo el ping a tu router, a internet y al servidor del juego. El detalle, al pulsar «Red» en En vivo.");
    }

    /// <summary>The GPU and CPU pairs: asked of the agent (they read every second of the games), drawn when they arrive.</summary>
    private async void HwCards()
    {
        var gen = ++_hwGen;
        var h = await History.HwLimits(_days, _game);
        if (gen != _hwGen) return;
        int B(int c) => h?.Bound.GetValueOrDefault(c) ?? 0;
        int L(int c) => h?.GpuLimit.GetValueOrDefault(c) ?? 0;
        var since = h?.Since is { } sn && sn > _sum.From ? $"Medido desde el {Fmt.ShortDate(sn)}: las partidas de antes no lo tienen." : "";
        string Join(params string[] parts) => string.Join(" ", parts.Where(p => p != ""));
        string Pc(double v) => $"{Palette.Num(v, 0)} %";

        // who set the FPS, and per game when there are several
        var games = "";
        if (_game is null && h is { ByGame.Count: > 1 })
            games = string.Join(" · ", h.ByGame.OrderByDescending(g => g.Value.Values.Sum()).Take(3).Select(g =>
            {
                var t = Math.Max(1, g.Value.Values.Sum());
                var top = HwParts.Bounds.MaxBy(b => g.Value.GetValueOrDefault(b.Code));
                return $"{History.Game(g.Key).Name}: {top.Name.ToLowerInvariant()} ({Pc(100.0 * g.Value.GetValueOrDefault(top.Code) / t)})";
            })) + ".";
        var boundTotal = HwParts.Bounds.Sum(b => B(b.Code));
        _boundCard.Meta = boundTotal > 0 ? $"{Ui.Duration(boundTotal / 60.0)} de juego" : "";
        CardBody(_boundCard, HwParts.Rows(HwParts.Bounds, B, "del tiempo de juego"),
            h is null ? "Sin conexión con el agente de Pulso." : Join(HwParts.BoundVerdict(B), games, since));

        // the GPU's limits under load, with its temperatures
        var f = h?.Figures ?? [];
        double? F(string k) => f.TryGetValue(k, out var v) ? v : null;
        var temps = F("gpu_temp") is { } gt ? $"Temperatura media {Palette.Num(gt, 0)} °C, {Palette.Num(F("gpu_temp_max"), 0)} como mucho." : "";
        var limTotal = HwParts.GpuLimits.Sum(b => L(b.Code));
        _gpuLimCard.Meta = limTotal > 0 ? $"{Ui.Duration(limTotal / 60.0)} con carga" : "";
        CardBody(_gpuLimCard, HwParts.Rows(HwParts.GpuLimits, L, "del tiempo con carga"),
            h is null ? "" : Join(HwParts.GpuVerdict(L, F("gpu_clock"), null, F("gpu_power"), null), temps));

        // the CPU's limits, each against the seconds it was measured
        var cpu = h?.Cpu ?? [];
        int C(int code) => cpu.GetValueOrDefault(code switch { 0 => "core_full", 1 => "hot", 2 => "slow", _ => "dpc" });
        int Of(int code) => code == 3 ? h?.DpcSeconds ?? 0 : h?.CpuSeconds ?? 0;
        var cpuFoot = new List<string>();
        if (F("core_max") is { } cm) cpuFoot.Add($"El núcleo más cargado, al {Pc(cm)} de media.");
        if (F("cpu_temp") is { } ct) cpuFoot.Add($"Temperatura media {Palette.Num(ct, 0)} °C, {Palette.Num(F("cpu_temp_max"), 0)} como mucho.");
        if (F("cpu_clock") is { } cc && F("cpu_clock_max") is { } cx) cpuFoot.Add($"Reloj medio {Palette.Num(cc, 0)} MHz de {Palette.Num(cx, 0)}.");
        if (F("dpc_max") is { } dm) cpuFoot.Add($"El DPC más largo, {Palette.Num(dm, 2)} ms.");
        _cpuLimCard.Meta = h is { CpuSeconds: > 0 } ? $"{Ui.Duration(h.CpuSeconds / 60.0)} de juego" : "";
        CardBody(_cpuLimCard, HwParts.Rows(HwParts.CpuLimits, C, "del tiempo de juego", Of), h is null ? "" : Join(string.Join(" ", cpuFoot), cpuFoot.Count == 0 ? "Sin partidas medidas así en este periodo." : ""));

        // the other programs in those games
        var procs = (h?.Procs ?? []).Select(p => (p.Name, p.Normal, 0.0,
            $"En los tirones, `{Palette.Num(p.AtStutters, 1)} %` · señalado en `{p.Flagged}` · en {p.Sessions} {Fmt.Plural(p.Sessions, "partida", "partidas")}")).ToList();
        // (a list of tuples: MaxBy would throw on an empty one, not give null; that closed the widget when no program was flagged)
        var hits = (h?.Procs ?? []).Where(p => p.Flagged > 0).ToList();
        var flagged = hits.Count > 0 ? hits.MaxBy(p => p.Flagged) : default((string Name, double Normal, double AtStutters, int Flagged, int Sessions)?);
        _procCard.Meta = procs.Count > 0 ? "% de toda la CPU" : "";
        CardBody(_procCard, HwParts.ProcRows(procs, 5, "Sin programas medidos en este periodo."),
            h is null ? "" : Join("Lo que usan de media mientras juegas, sin contar el juego.",
                flagged is { } fl ? $"El que más tirones se llevó: {HwParts.Pretty(fl.Name)} ({fl.Flagged})." : "Ninguno se disparó a la vez que un tirón."));
        MemDiskCards(h);
    }

    /// <summary>The memory and disk pairs: how often each hit a limit in your games, and how they are now.</summary>
    private void MemDiskCards(HwLimitsData? h)
    {
        double? F(string k) => h?.Fig(k);
        string Gb(double? v) => $"{Palette.Num(v, 1)} GB";
        var since = h?.MemSince is { } sn && sn > _sum.From ? $"Medido desde el {Fmt.ShortDate(sn)}: las partidas de antes no lo tienen." : "";
        string Join(params string[] parts) => string.Join(" ", parts.Where(p => p != ""));
        static FrameworkElement Bar(string name, string figures, double? frac, Color tone, int k, string tip) =>
            SessionView.CauseRow(name, figures, Math.Clamp(frac ?? 0, 0, 1), double.NaN, tone, k * 0.05, [name, tip]);

        // ---- memory: its limits in your games
        int M(int code) => h?.Mem.GetValueOrDefault(HwParts.MemKeys[code]) ?? 0;
        _memLimCard.Meta = h is { MemSeconds: > 0 } ? $"{Ui.Duration(h.MemSeconds / 60.0)} de juego" : "";
        var memFoot = new List<string>();
        if (F("ram_used") is { } ru) memFoot.Add($"RAM en uso, {Gb(ru)} de media y {Gb(F("ram_used_max"))} como mucho.");
        if (F("faults_max") is { } hm) memFoot.Add($"Fallos duros de todo el PC, también por leer archivos: {Palette.Num(F("faults"), 0)}/s de media, picos de {Palette.Num(hm, 0)}/s.");
        CardBody(_memLimCard, HwParts.Rows(HwParts.MemLimits, M, "del tiempo de juego", c => (HwParts.MemKeys[c] == "hard_faults" ? h?.FaultSeconds : h?.MemSeconds) ?? 0),
            h is null ? "" : Join(memFoot.Count == 0 ? "Sin partidas medidas así en este periodo." : string.Join(" ", memFoot), since));

        // ---- memory and the paging file as they are, with the period's peaks
        var pfSize = h?.PageFiles.Sum(f => f.Size) ?? 0;
        var rows = new StackPanel();
        var total = h?.RamTotal;
        rows.Children.Add(Bar("RAM en uso, el máximo", F("ram_used_max") is { } rm && total is > 0 ? $"{Gb(rm)} de {Palette.Num(total, 0)}" : "—", F("ram_used_max") / total, Palette.Ram, 0,
            "Lo más que llegó a usarse de la RAM en tus partidas del periodo."));
        rows.Children.Add(Bar("Comprometida, el máximo", F("commit_max") is { } cm ? $"{Gb(cm)} de {Gb(F("commit_limit") ?? h?.CommitLimit)}" : "—", F("commit_max") / (F("commit_limit") ?? h?.CommitLimit), Palette.Neg, 1,
            "La memoria pedida por los programas, contra su límite: RAM + archivo de paginación."));
        rows.Children.Add(Bar("Archivo de paginación, en uso", pfSize > 0 ? $"{Gb(F("pf_used_max") ?? h!.PageFiles.Sum(f => f.Peak))} de {Gb(pfSize)}" : "—",
            pfSize > 0 ? (F("pf_used_max") ?? h!.PageFiles.Sum(f => f.Peak)) / pfSize : 0, Palette.Disk, 2, "Lo más usado del archivo de paginación (sin datos de partidas, su pico desde que arrancó Windows)."));
        rows.Children.Add(Bar("RAM del juego, el máximo", F("game_ram_max") is { } gr && total is > 0 ? $"{Gb(gr)} de {Palette.Num(total, 0)}" : "—", F("game_ram_max") / total, Palette.Ram, 3,
            "Lo más que llegó a usar el juego, de su propia RAM."));
        _memCard.Meta = h?.PageFileMode switch { "auto" or "system" => "paginación automática", "none" => "sin paginación", { } m when m.StartsWith("custom:", StringComparison.Ordinal) => "paginación fija", _ => "" };
        CardBody(_memCard, rows, h is null ? "" : Join(HwParts.PageFileText(h.PageFileMode, h.PageFiles, F("commit_max"), F("commit_limit") ?? h.CommitLimit),
            h.Compressed is > 0.05 ? $"Ahora Windows comprime {Gb(h.Compressed)} para que quepa más." : ""));

        // ---- disk: its limits in your games
        int D(int code) => h?.Disk.GetValueOrDefault(HwParts.DiskKeys[code]) ?? 0;
        _diskLimCard.Meta = h is { DiskSeconds: > 0 } ? $"{Ui.Duration(h.DiskSeconds / 60.0)} de juego" : "";
        var diskFoot = new List<string>();
        if (F("disk_lat") is { } dl) diskFoot.Add($"Latencia, {Palette.Num(dl, 1)} ms de media y {Palette.Num(F("disk_lat_max"), 0)} como mucho.");
        if (F("disk_read_max") is { } dr) diskFoot.Add($"Lectura máxima, {Palette.Num(dr, 0)} MB/s.");
        CardBody(_diskLimCard, HwParts.Rows(HwParts.DiskLimits, D, "del tiempo de juego", _ => h?.DiskSeconds ?? 0),
            h is null ? "" : Join(diskFoot.Count == 0 ? "Sin partidas medidas así en este periodo." : string.Join(" ", diskFoot), since));

        // ---- the disk as it is
        var drows = new StackPanel();
        double? used = h is { DiskTotal: > 0, DiskFree: { } fr } ? h.DiskTotal - fr : null;
        drows.Children.Add(Bar("Espacio ocupado", used is { } us ? $"{Palette.Num(us, 0)} de {Palette.Num(h!.DiskTotal, 0)} GB" : "—", used / h?.DiskTotal, Palette.Disk, 0,
            "Un SSD casi lleno escribe más lento: mejor dejar libre un 10 % o más."));
        drows.Children.Add(Bar("Vida gastada", h?.DiskLife is { } life ? $"{Palette.Num(100 - life, 0)} %" : "—", h?.DiskLife is { } l2 ? (100 - l2) / 100 : 0, Palette.Warn, 1,
            "Según el propio disco (SMART): cuánto de su vida de escritura ha gastado."));
        var tmax = F("disk_temp_max") ?? h?.DiskTemp;
        drows.Children.Add(Bar("Temperatura, el máximo", tmax is { } tm ? $"{Palette.Num(tm, 0)}{(h?.DiskTempWarn is { } w ? $" de {Palette.Num(w, 0)}" : "")} °C" : "—", tmax / (h?.DiskTempWarn ?? 85), Palette.Neg, 2,
            "Contra la temperatura a la que el propio disco avisa: cerca de ella, se frena."));
        drows.Children.Add(Bar("Actividad media en partida", F("disk_busy") is { } db ? $"{Palette.Num(db, 0)} %" : "—", F("disk_busy") / 100, Palette.Disk, 3,
            "La parte de cada segundo que estuvo trabajando mientras jugabas."));
        _diskCard.Meta = string.Join(" · ", new[] { h?.DiskKind, h?.DiskLetters }.Where(x => !string.IsNullOrEmpty(x)));
        var info = new List<string>();
        if (h?.DiskName is { } dn) info.Add($"{dn}.");
        if (h?.DiskWritten is { } wr) info.Add($"{Palette.Num(wr, 1)} TB escritos en su vida.");
        if (h?.DiskHours is { } hr) info.Add($"{Palette.Num(hr, 0)} horas encendido.");
        CardBody(_diskCard, drows, h is null ? "" : info.Count == 0 ? "Sin datos de salud del disco (SMART)." : string.Join(" ", info));
    }

    private async void StutterCards()
    {
        var gen = ++_stutterGen;
        var causesT = History.CausesFor(_days, _game);
        var expT = History.Experiment();
        var causes = await causesT;
        var exp = await expT;
        if (gen != _stutterGen) return;
        CausesCard(causes);
        ExperimentCard(exp);
        GainCard(causes);
    }

    private void CausesCard(PeriodCauses? c)
    {
        var rows = new StackPanel();
        var list = c?.Causes ?? [];
        var total = list.Sum(x => x.N);
        // four rows, like the experiment beside it: the three commonest and the rest together
        var shown = list.Take(list.Count > 4 ? 3 : 4).ToList();
        if (list.Count > 4) shown.Add(("Otras", list.Skip(3).Sum(x => x.N)));
        var max = shown.Select(x => x.N).DefaultIfEmpty(1).Max();
        var k = 0;
        foreach (var (cause, n) in shown)
            rows.Children.Add(SessionView.CauseRow(cause, $"{n} · {Palette.Num(100.0 * n / Math.Max(1, total), 0)} %", (double)n / Math.Max(1, max), double.NaN, CauseColor(cause), k++ * 0.05,
                [cause, $"`{n}` {Fmt.Plural(n, "tirón", "tirones")}", $"`{Palette.Num(100.0 * n / Math.Max(1, total), 0)} %` de los analizados"]));
        for (; k < 4; k++) rows.Children.Add(SessionView.CauseRow(k == 0 ? "Sin tirones analizados todavía" : "—", "", 0, double.NaN, Palette.Muted, 0, ["Juega una partida: cada tirón se analiza con su hora exacta."]));
        var foot = new List<string>();
        if (c?.Drivers.FirstOrDefault() is { Name: not null } d && c.Drivers.Count > 0)
            foot.Add($"El driver con más tiempo en la CPU: {DriverNames.Describe(d.Name)}, {Palette.Num(d.MsPerMin, 1)} ms por minuto (la más larga, {Palette.Num(d.MaxMs, 2)} ms).");
        if (c is { Older: > 0 }) foot.Add($"{c.Older} {Fmt.Plural(c.Older, "tirón", "tirones")} de antes del análisis al detalle no cuentan aquí.");
        _causeCard.Meta = total > 0 ? $"{total} analizados" : "";
        CardBody(_causeCard, rows, string.Join(" ", foot));
    }

    private void ExperimentCard(ExperimentData? e)
    {
        _expBtn.Text.Text = e?.On == true ? "Parar la prueba" : "Empezar la prueba";
        // the minutes and stutters of each condition, for the game chosen or all of them
        var mins = new double[4]; var n = new int[4];
        foreach (var g in e?.Games ?? [])
        {
            if (_game is not null && g.Exe != _game) continue;
            foreach (var (cond, m, s) in g.Conds) if (cond is >= 0 and < 4) { mins[cond] += m; n[cond] += s; }
        }
        double Rate(int i) => mins[i] > 0 ? n[i] / mins[i] : 0;
        var max = Enumerable.Range(0, 4).Select(Rate).DefaultIfEmpty(0).Max();
        var rows = new StackPanel();
        for (var i = 0; i < 4; i++)
        {
            var ii = i;
            rows.Children.Add(SessionView.CauseRow(CondName[i] + (e?.Condition == i ? " · ahora" : ""),
                mins[i] > 0 ? $"{Palette.Num(Rate(i), 2)}/min · {Palette.Num(mins[i], 0)} min" : "sin datos",
                max > 0 ? Rate(i) / max : 0, double.NaN, e?.Condition == i ? Palette.Warn : Palette.Soft, i * 0.05,
                [CondName[ii], $"`{n[ii]}` tirones en `{Palette.Num(mins[ii], 0)} min`", mins[ii] > 0 ? $"`{Palette.Num(Rate(ii), 2)}` por minuto" : "Sin datos todavía"]));
        }
        string foot;
        if (mins.Sum() < 1)
            foot = e?.On == true
                ? "En marcha: en tu próxima partida Pulso alternará cada 5 minutos estas cuatro situaciones, en orden aleatorio. Con unas horas se verá si sus sensores o esas apps causan tirones."
                : "Durante tus partidas, Pulso alterna cada 5 minutos: todo normal, sus sensores en pausa, Chrome, Edge, Firefox, Spotify, Discord y Steam en el CCD sin V-Cache, y las dos cosas. Así se ve qué causa tirones.";
        else foot = $"{TestEffect("Pausar los sensores de Pulso", mins[1] + mins[3], n[1] + n[3], mins[0] + mins[2], n[0] + n[2])} {TestEffect("Mover las apps al otro CCD", mins[2] + mins[3], n[2] + n[3], mins[0] + mins[1], n[0] + n[1])}";
        _expCard.Meta = "";
        CardBody(_expCard, rows, foot);
    }

    /// <summary>"Pausar los sensores: −24 % tirones (seguro)" from the rates with and without, with a 95 % interval.</summary>
    private static string TestEffect(string what, double minOn, int nOn, double minOff, int nOff)
    {
        if (minOn < 15 || minOff < 15) return $"{what}: faltan datos ({Palette.Num(Math.Min(minOn, minOff), 0)} de 15 min).";
        if (nOn == 0 || nOff == 0) return $"{what}: muy pocos tirones para comparar.";
        var ratio = nOn / minOn / (nOff / minOff);
        var se = Math.Sqrt(1.0 / nOn + 1.0 / nOff);
        double lo = ratio * Math.Exp(-1.96 * se), hi = ratio * Math.Exp(1.96 * se);
        var pct = (ratio - 1) * 100;
        if (lo > 1) return $"{what}: {Palette.Num(pct, 0)} % más tirones, una diferencia real.";
        if (hi < 1) return $"{what}: {Palette.Num(-pct, 0)} % menos tirones, una diferencia real.";
        return $"{what}: sin diferencia clara ({Ui.Signed(pct, 0)} %, podría ser azar).";
    }

    private static void CardBody(Card card, StackPanel rows, string foot)
    {
        // the footnote at the bottom of the card: twin cards of a row (as tall as each other) line theirs up
        var st = new DockPanel { LastChildFill = false };
        if (foot != "") { var f = Label(foot, 13); f.TextWrapping = TextWrapping.Wrap; f.Margin = new Thickness(0, 6, 0, 0); DockPanel.SetDock(f, Dock.Bottom); st.Children.Add(f); }
        DockPanel.SetDock(rows, Dock.Top);
        st.Children.Add(rows);
        card.Body.Children.Clear();
        card.Body.Children.Add(st);
    }

    private async void ToggleExperiment()
    {
        var on = _expBtn.Text.Text.StartsWith("Empezar", StringComparison.Ordinal);
        _expBtn.Text.Text = on ? "Parar la prueba" : "Empezar la prueba";
        if (!await History.SetExperiment(on)) Subline.Set("No se pudo cambiar la prueba: ¿está Pulso en marcha?");
        StutterCards();
    }

    private string Finding()
    {
        if (_game is { } id)
        {
            var g = History.Game(id);
            if (_sum.Sessions.Count == 0) return $"No jugaste a {g.Name} en los últimos {_days} días.";
            var low = Mean(_sum.Sessions.Select(s => s.Low));
            return $"{g.Name}: {Ui.Duration(_sum.Total)} en {_sum.Sessions.Count} {Fmt.Plural(_sum.Sessions.Count, "sesión", "sesiones")}" + (low is { } l ? $", 1% low medio de {Palette.Num(l, 0)} FPS." : ".");
        }
        var top = _sum.PerGame.FirstOrDefault();
        var finding = top is not null ? $"{top.Game.Name} se llevó el {Palette.Num(top.Share * 100, 0)} % de tus {Ui.Duration(_sum.Total)}." : $"No jugaste en los últimos {_days} días.";
        if (History.DriverDay is { } dd)
        {
            var moved = History.Games.Values.Select(gm => (gm, e: History.DriverEffect(gm.Id, true))).Where(x => x.e is { } e && Math.Abs(e.Change) > 0.05)
                .OrderByDescending(x => Math.Abs(x.e!.Change)).FirstOrDefault();
            if (moved.e is { } me) finding += $" Desde el driver del {Fmt.ShortDate(dd)}, el 1% low de {moved.gm.Name} {(me.Change > 0 ? "sube" : "baja")} un {Palette.Num(Math.Abs(me.Change) * 100, 0)} %.";
        }
        return finding;
    }

    private static double? Mean(IEnumerable<double?> xs)
    {
        var v = xs.Where(x => x is not null).Select(x => x!.Value).ToList();
        return v.Count > 0 ? v.Average() : null;
    }

    // ------------------------------------------------------------------ per game / the game's sheet
    private void GameCard(bool animate)
    {
        var changed = _gameShown != (_game ?? "") || !animate;
        _gameShown = _game ?? "";
        if (_game is { } id)
        {
            _gameCard.Title = "Ficha del juego";
            _gameCard.Meta = $"últimos {_days} días";
            Swap(Sheet(History.Game(id)), changed && animate);
        }
        else
        {
            _gameCard.Title = "Por juego";
            _gameCard.Meta = $"{_sum.PerGame.Count} {Fmt.Plural(_sum.PerGame.Count, "juego", "juegos")} · {Ui.Duration(_sum.Total)}";
            Swap(Ranking(animate), changed && animate);
        }
    }

    /// <summary>Puts the card's new content in, rising and fading in when it is another view (list ↔ sheet).</summary>
    private void Swap(FrameworkElement content, bool animate)
    {
        _gameHost.Child = content;
        if (!animate) return;
        var tt = new TranslateTransform(0, 14);
        content.RenderTransform = tt; content.Opacity = 0;
        var d = new Duration(TimeSpan.FromSeconds(0.45));
        var o = Motion.Rate(new DoubleAnimation(0, 1, d) { EasingFunction = Motion.Spring, FillBehavior = FillBehavior.Stop });
        o.Completed += (_, _) => { content.Opacity = 1; content.RenderTransform = null; };
        content.BeginAnimation(OpacityProperty, o);
        tt.BeginAnimation(TranslateTransform.YProperty, Motion.Rate(new DoubleAnimation(14, 0, d) { EasingFunction = Motion.Spring }));
    }

    private StackPanel Ranking(bool animate)
    {
        var list = new StackPanel();
        var max = _sum.PerGame.FirstOrDefault()?.Minutes ?? 1;
        foreach (var g in _sum.PerGame)
        {
            var c = g.Game.Color;
            var rows = _sum.Sessions.Where(s => s.Game == g.Game.Id).ToList();
            var fps = Mean(rows.Select(s => s.Fps));
            var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 9, 10, 9), Margin = new Thickness(-10, 0, -10, 2), Background = Brushes.Transparent };
            var wash = new Border { CornerRadius = new CornerRadius(10), Background = Palette.Brush(c, 0.08), IsHitTestVisible = false };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var chip = new GameChip(g.Game, 36) { Margin = new Thickness(0, 0, 12, 0) };
            grid.Children.Add(chip);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(Ui.Text(14.5, Palette.Text, Palette.SansMedium, g.Game.Name));
            mid.Children.Add(Ui.Text(12, Palette.Muted, null, $"{g.Count} {Fmt.Plural(g.Count, "sesión", "sesiones")}" + (fps is { } f ? $" · {Palette.Num(f, 0)} FPS de media" : "")));
            Grid.SetColumn(mid, 1); grid.Children.Add(mid);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            right.Children.Add(new TextBlock { Text = Ui.Duration(g.Minutes), FontFamily = Palette.Mono, FontSize = 13.5, Foreground = Palette.Brush(Palette.Text), HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(new TextBlock { Text = $"{Palette.Num(g.Share * 100, 0)} %", FontFamily = Palette.Mono, FontSize = 12, Foreground = Palette.Brush(Palette.Muted), HorizontalAlignment = HorizontalAlignment.Right });
            Grid.SetColumn(right, 2); grid.Children.Add(right);
            var st = new StackPanel();
            st.Children.Add(grid);
            var track = new Grid { Height = 6, Margin = new Thickness(48, 8, 0, 0) };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Palette.Brush(Draw.Cell0) });
            var fill = new Border { CornerRadius = new CornerRadius(3), Background = Palette.Frozen(new LinearGradientBrush(Palette.A(c, 0.35), c, 0)), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Children.Add(fill);
            st.Children.Add(track);
            var layers = new Grid();
            layers.Children.Add(wash); layers.Children.Add(st);
            row.Child = layers;
            Press.Hover(row, wash);
            var id = g.Game.Id;
            var target = g.Minutes / max;
            // the bar springs from where it was to its new length (from zero the first time)
            track.SizeChanged += (_, e) =>
            {
                var from = _bars0.TryGetValue(id, out var old) ? old.Value : 0;
                var sp = new Spring(140, 22, 0.001, v => fill.Width = Math.Max(0, v * e.NewSize.Width));
                sp.Jump(animate ? from : target);
                sp.To(target);
                _bars0[id] = sp;
            };
            Press.Click(row, () => SetGame(id));
            list.Children.Add(row);
        }
        if (_sum.PerGame.Count == 0) list.Children.Add(Label("No jugaste en este periodo."));
        else list.Children.Add(new TextBlock { Text = "Pulsa un juego para ver su ficha y filtrar la página.", FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 8, 0, 0) });
        return list;
    }

    private StackPanel Sheet(GameInfo g)
    {
        var rows = _sum.Sessions;
        var share = _sum.PerGame.FirstOrDefault(p => p.Game.Id == g.Id)?.Share ?? 0;
        var st = new StackPanel();
        var head = new Grid { Margin = new Thickness(0, 2, 0, 16) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new GameChip(g, 60) { Margin = new Thickness(0, 0, 16, 0) });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = g.Name, FontSize = 21, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = GradText(g.Color), TextTrimming = TextTrimming.CharacterEllipsis });
        names.Children.Add(Ui.Text(12.5, Palette.Soft, null, rows.Count == 0 ? "Sin sesiones en este periodo"
            : $"{Ui.Duration(_sum.Total)} en {rows.Count} {Fmt.Plural(rows.Count, "sesión", "sesiones")} · {Palette.Num(share * 100, 0)} % de tu tiempo"));
        Grid.SetColumn(names, 1); head.Children.Add(names);
        var all = new Btn("Todos", () => SetGame(null), icon: Icons.Stroke(Icons.Close, Palette.Text, 10), height: 30) { Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(all, 2); head.Children.Add(all);
        st.Children.Add(head);

        // six figures, three by two, every cell the same size
        var fig = new Grid();
        for (var i = 0; i < 3; i++) fig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fig.RowDefinitions.Add(new RowDefinition()); fig.RowDefinitions.Add(new RowDefinition());
        var minutes = rows.Sum(s => s.Minutes);
        var items = new (string Label, double? V, string Unit, int Dec, Color Tone)[]
        {
            ("FPS medio", Mean(rows.Select(s => s.Fps)), "FPS", 0, Palette.Frames),
            ("1% low", Mean(rows.Select(s => s.Low)), "FPS", 0, Palette.Frames),
            ("Tirones por hora", minutes > 0 ? rows.Sum(s => s.Stutters) / (minutes / 60) : null, "/h", 1, Palette.Neg),
            ("GPU máx.", Mean(rows.Select(s => s.GpuMax)), "°C", 0, Palette.Gpu),
            ("CPU máx.", Mean(rows.Select(s => s.CpuMax)), "°C", 0, Palette.Cpu),
            ("Ping", Mean(rows.Select(s => s.Ping)), "ms", 0, Palette.Net),
        };
        for (var i = 0; i < items.Length; i++)
        {
            var (label, v, unit, dec, tone) = items[i];
            var cell = new Border { CornerRadius = new CornerRadius(10), Background = Palette.Brush(Palette.Hex("#15151b")), BorderBrush = Palette.Brush(Palette.Hex("#22222a")), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(i % 3 == 0 ? 0 : 5, i < 3 ? 0 : 5, i % 3 == 2 ? 0 : 5, i < 3 ? 5 : 0) };
            var cs = new StackPanel();
            var lh = new StackPanel { Orientation = Orientation.Horizontal };
            lh.Children.Add(new Rectangle { Width = 6, Height = 6, RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(tone), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
            lh.Children.Add(Ui.Text(12, Palette.Muted, null, label));
            cs.Children.Add(lh);
            var val = new TextBlock { FontSize = 22, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 3, 0, 0) };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(val);
            if (v is not null) line.Children.Add(new TextBlock { Text = " " + unit, FontSize = 12, FontFamily = Palette.Mono, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) });
            cs.Children.Add(line);
            new Counter(x => Palette.Num(x, dec), t => val.Text = t).Set(v);
            cell.Child = cs;
            Grid.SetColumn(cell, i % 3); Grid.SetRow(cell, i / 3);
            fig.Children.Add(cell);
        }
        st.Children.Add(fig);

        // the best session (highest 1% low), to open
        if (rows.Where(s => s.Low is not null).MaxBy(s => s.Low) is { } bestS)
        {
            var left = Ui.Text(13, Palette.Soft, null, "Mejor sesión");
            var right = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Brush(Palette.Soft) };
            right.Inlines.Add(new System.Windows.Documents.Run($"{Fmt.LongDate(bestS.Start)} · 1% low "));
            right.Inlines.Add(new System.Windows.Documents.Run($"{Palette.Num(bestS.Low, 0)} FPS") { FontFamily = Palette.Mono, Foreground = Palette.Brush(Palette.Text) });
            right.Inlines.Add(new System.Windows.Documents.Run("  ›") { Foreground = Palette.Brush(Palette.Muted) });
            var lineRow = Line(left, right, 40);
            lineRow.Margin = new Thickness(0, 14, 0, -6);
            var wash = new Border { CornerRadius = new CornerRadius(8), Background = Palette.Brush(g.Color, 0.08), Margin = new Thickness(-8, 2, -8, 2), IsHitTestVisible = false };
            Grid.SetColumnSpan(wash, 2); lineRow.Children.Insert(0, wash);
            Press.Hover(lineRow, wash);
            Press.Click(lineRow, () => Nav.Session(bestS));
            st.Children.Add(lineRow);
        }
        return st;
    }

    // ------------------------------------------------------------------ performance
    private void Trend(bool animate)
    {
        var lines = new List<TrendChart.Line>();
        string unit;
        TrendChart.Line Per(GameInfo g, Func<SessionRow, double?> f) =>
            new(g.Name, g.Color, _sum.Sessions.Where(s => s.Game == g.Id && f(s) is not null).Select(s => new TrendChart.Pt(s.Start, f(s)!.Value, s.Id)).ToList());
        // in the games' own order (their colours), as every legend of the page
        var played = _sum.Sessions.Select(s => s.Game).ToHashSet();
        var games = _game is { } id ? new List<GameInfo> { History.Game(id) } : History.Games.Values.Where(g => played.Contains(g.Id)).ToList();
        switch (_metric)
        {
            case Metric.Temp:
                unit = "°C";
                lines.Add(new("GPU", Palette.Gpu, _sum.Sessions.Where(s => s.GpuMax is not null).Select(s => new TrendChart.Pt(s.Start, s.GpuMax!.Value, s.Id)).ToList()));
                lines.Add(new("CPU", Palette.Cpu, _sum.Sessions.Where(s => s.CpuMax is not null).Select(s => new TrendChart.Pt(s.Start, s.CpuMax!.Value, s.Id)).ToList()));
                break;
            case Metric.Stutters:
                unit = "tirones/h";
                lines.AddRange(games.Select(g => Per(g, s => s.Minutes > 0 ? s.StuttersPerHour : null)));
                break;
            default:
                unit = "FPS";
                lines.AddRange(games.Select(g => Per(g, s => _metric == Metric.Low ? s.Low : s.Fps)));
                break;
        }
        lines = lines.Where(l => l.Pts.Count > 0).ToList();
        // the axis starts at the period's first session (a week at least), so a few recent sessions are not squeezed
        // into the right edge of an empty month
        var first = lines.SelectMany(l => l.Pts).Select(p => p.At.Date).DefaultIfEmpty(_sum.From).Min();
        var axisFrom = first > _sum.From ? (first < History.Today.AddDays(-6) ? first : History.Today.AddDays(-6)) : _sum.From;
        if (axisFrom < _sum.From) axisFrom = _sum.From;
        _trend.Set(lines, axisFrom, unit, _metric == Metric.Stutters, History.ChangesFor(_game).Select(c => (c.Day, c.Label)).ToList(), animate);
        _trendLegend.Children.Clear();
        foreach (var l in lines) _trendLegend.Children.Add(Swatch(l.C, l.Name, line: true));
        _trendNote.Inlines.Clear();
        var low = _metric != Metric.Fps;
        // the latest change with enough sessions on both sides to tell its effect
        var change = _game is { } gc && _metric is Metric.Low or Metric.Fps
            ? History.ChangesFor(gc).Where(c => c.Kind != "note").OrderByDescending(c => c.Day).Select(c => (c, e: History.EffectSince(gc, low, c.Day))).FirstOrDefault(x => x.e is not null)
            : default;
        if (change.e is { } e)
        {
            _trendNote.Inlines.Add(new System.Windows.Documents.Run($"Antes de {change.c.Long}, {Palette.Num(e.Before, 0)} FPS; después, {Palette.Num(e.After, 0)} FPS · "));
            _trendNote.Inlines.Add(new System.Windows.Documents.Run($"{Ui.Signed(e.Change * 100, 1)} %")
            {
                FontFamily = Palette.Mono,
                Foreground = Palette.Brush(e.Real == true ? (e.Change > 0 ? Palette.Pos : Palette.Neg) : Palette.Muted),
            });
            // is it real, or within how much sessions vary anyway?
            if (e.Lo is { } lo && e.Hi is { } hi)
            {
                var range = $"entre {Bound(lo)} y {Bound(hi)} %";
                _trendNote.Inlines.Add(new System.Windows.Documents.Run(e.Real == true
                    ? $" · un cambio real ({range}, con {e.NBefore} y {e.NAfter} sesiones)."
                    : $" · cabe en lo que varían tus sesiones ({range}): con más partidas se sabrá si es real."));
            }
        }
        else _trendNote.Text = _metric switch
        {
            Metric.Temp => "La temperatura más alta de cada sesión. Pulsa un punto para abrir la sesión.",
            Metric.Stutters => "Tirones por hora de juego en cada sesión: cuanto más bajo, más estable. Pulsa un punto para abrirla.",
            _ => "Cada punto es una sesión. Pulsa uno para abrirla.",
        };
    }

    private static FrameworkElement Swatch(Color c, string name, bool line = false)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 4) };
        p.Children.Add(line
            ? new Rectangle { Width = 14, Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) }
            : new Rectangle { Width = 10, Height = 10, RadiusX = 2.5, RadiusY = 2.5, Fill = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        p.Children.Add(Ui.Text(12, Palette.Soft, null, name));
        return p;
    }

    private static void GameLegend(WrapPanel legend, IEnumerable<string> games)
    {
        legend.Children.Clear();
        foreach (var id in History.Games.Keys.Where(games.Contains)) legend.Children.Add(Swatch(History.Game(id).Color, History.Game(id).Name));
    }

    // ------------------------------------------------------------------ sessions
    private void Sessions(bool animate)
    {
        var rows = _sum.Sessions.Where(s => _span is not { } sp || (s.Start >= sp.From && s.Start < sp.To)).Reverse().ToList();
        _sesHead.Children.Clear();
        if (_span is { } d)
        {
            var label = (d.To - d.From).TotalDays > 1 ? $"Semana del {Fmt.ShortDate(d.From)}" : Fmt.LongDate(d.From);
            var chip = new Btn(label, () => { _span = null; _bars.Select(null); Sessions(true); }, icon: Icons.Stroke(Icons.Close, Palette.Text, 10), height: 28) { Margin = new Thickness(0, 0, 12, 0) };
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

/// <summary>
/// The row of games over the page: «Todos» and every game of the period, with its icon. The chosen one lights up (the
/// same pill as the period switch) and the page is filtered to it.
/// </summary>
public sealed class GameFilter : WrapPanel
{
    private static readonly Geometry AllIcon = Geometry.Parse("M1 1 H7 V7 H1 Z M9 1 H15 V7 H9 Z M1 9 H7 V15 H1 Z M9 9 H15 V15 H9 Z");
    private readonly Dictionary<string, (Spring Light, TextBlock Text)> _pills = [];
    private List<string> _ids = [];
    private string _on = "";
    public event Action<string?>? Changed;

    public void Set(List<GameInfo> games, string? selected)
    {
        var ids = games.Select(g => g.Id).ToList();
        if (!ids.SequenceEqual(_ids))
        {
            _ids = ids;
            Children.Clear(); _pills.Clear();
            Add("", "Todos los juegos", Icons.Fill(AllIcon, Palette.Soft, 13));
            foreach (var g in games) Add(g.Id, g.Name, new GameChip(g, 20));
        }
        Pick(selected, false);
    }

    public void Pick(string? id, bool animate = true)
    {
        _on = id ?? "";
        foreach (var (k, p) in _pills)
        {
            var on = k == _on;
            if (animate) p.Light.To(on ? 1 : 0); else p.Light.Jump(on ? 1 : 0);
            p.Text.Foreground = Palette.Brush(on ? Palette.Text : Palette.Soft);
        }
    }

    private void Add(string id, string name, FrameworkElement icon)
    {
        var box = new Grid { Height = 36, Margin = new Thickness(0, 0, 8, 8) };
        var idle = new Border { CornerRadius = new CornerRadius(18), Background = Palette.Brush(Palette.Surface), BorderBrush = Palette.Brush(Palette.Hex("#23232b")), BorderThickness = new Thickness(1) };
        var lit = new Border
        {
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Frames, 0.5),
            Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#325689"), Palette.Hex("#4b3e70"), 45)), IsHitTestVisible = false, Opacity = 0,
        };
        var hover = new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Hex("#4b72b1")), IsHitTestVisible = false };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.Margin = new Thickness(id == "" ? 4 : 0, 0, 8, 0);
        var text = new TextBlock { Text = name, FontSize = 13, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Soft), VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon); row.Children.Add(text);
        box.Children.Add(idle); box.Children.Add(lit); box.Children.Add(hover); box.Children.Add(row);
        Press.Hover(box, hover);
        var light = new Spring(300, 30, 0.002, v => lit.Opacity = v);
        _pills[id] = (light, text);
        Press.Click(box, () => { if (_on == id) return; Pick(id); Changed?.Invoke(id == "" ? null : id); });
        Children.Add(box);
    }
}

/// <summary>
/// The session being played, live, over «Análisis»: the game, how long it has run, and its FPS, 1% low, stutters and GPU
/// temperature rolling with every reading, each against your average in that game. Clicking it opens «En vivo».
/// </summary>
public sealed class LiveSession : Grid
{
    private readonly Card _card = new(Palette.Neg, "Jugando ahora");
    private readonly Grid _grid = new();
    private readonly Border _chipSlot = new() { Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontSize = 20, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Palette.Brush(Palette.Text) };
    private readonly TextBlock _since = Ui.Text(12.5, Palette.Soft);
    private readonly StackPanel _game = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Fig _fps = new("FPS", "FPS"), _low = new("1% low", "FPS"), _stut = new("Tirones, último minuto", ""), _gpu = new("GPU", "°C");
    private string? _exe;
    private bool _recording, _wide = true;
    public bool On { get; private set; }

    public LiveSession(Action open)
    {
        _card.Web(false);
        _card.ClipToBounds = true;
        Children.Add(_card);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(_name); names.Children.Add(_since);
        _game.Children.Add(_chipSlot); _game.Children.Add(names);
        _card.Body.Children.Add(_grid);
        Cursor = System.Windows.Input.Cursors.Hand;
        Press.Click(this, open);
        Visibility = Visibility.Collapsed;
    }

    public void Layout(bool wide)
    {
        _wide = wide;
        _grid.Children.Clear(); _grid.ColumnDefinitions.Clear(); _grid.RowDefinitions.Clear();
        var cols = wide ? 6 : 4;
        for (var i = 0; i < cols; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (!wide) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Page.Detach(_game);
        Grid.SetColumn(_game, 0); Grid.SetColumnSpan(_game, wide ? 2 : 4); Grid.SetRow(_game, 0);
        _grid.Children.Add(_game);
        var figs = new[] { _fps, _low, _stut, _gpu };
        for (var i = 0; i < 4; i++)
        {
            Page.Detach(figs[i]);
            Grid.SetColumn(figs[i], wide ? 2 + i : i); Grid.SetRow(figs[i], wide ? 0 : 1);
            figs[i].Margin = new Thickness(wide || i > 0 ? 16 : 0, wide ? 0 : 14, 0, 0);
            _grid.Children.Add(figs[i]);
        }
    }

    /// <summary>Shows the live feed; true when a recorded session has just ended.</summary>
    public bool Update(Snapshot? s)
    {
        var g = s?.Raw is { } raw && raw.Is() ? raw.O("game") : default;
        var has = g.Is();
        var ended = On && !has && _recording;
        On = has;
        Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (!has) { _recording = false; _exe = null; return ended; }
        var exe = (g.S("exe") ?? g.S("name") ?? "?").ToLowerInvariant();
        // the name the history knows it by (the store's, from the agent), else the feed's
        var name = History.Games.TryGetValue(exe, out var seen) ? seen.Name : g.S("name") ?? exe;
        _recording = g.B("recording") == true;
        var info = seen is not null ? seen : new GameInfo(exe, name, History.Initials(name), Palette.Neg, true);
        // again when the name changes too: the first readings can come before the history (and its names) has loaded
        if (exe != _exe || name != _name.Text)
        {
            _exe = exe;
            _chipSlot.Child = new GameChip(info, 48);
            _name.Text = name;
            _name.Foreground = Page.GradText(info.Color);
        }
        var now = s!.Raw.N("now") ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var start = g.N("sessionStart") ?? now;
        var mins = (now - start) / 60000;
        _since.Text = _recording
            ? $"Grabando desde las {Fmt.Clock(DateTimeOffset.FromUnixTimeMilliseconds((long)start).LocalDateTime)} · {Ui.Duration(mins)}"
            : "Detectando el juego: la sesión se grabará en unos segundos";
        _card.Meta = _recording ? "en directo · pulsa para ir a «En vivo»" : "";

        // against this game's other sessions
        var rows = History.Sessions.Where(x => x.Game == exe).ToList();
        double? Avg(Func<SessionRow, double?> f) { var v = rows.Select(f).Where(x => x is not null).Select(x => x!.Value).ToList(); return v.Count > 0 ? v.Average() : null; }
        var minutes = rows.Sum(x => x.Minutes);
        _fps.Set(s.Fps, Avg(x => x.Fps), 0, higherIsBetter: true);
        _low.Set(s.Low1, Avg(x => x.Low), 0, higherIsBetter: true);
        _stut.Set(s.Stutters60, minutes > 0 ? rows.Sum(x => x.Stutters) / minutes : null, 1, higherIsBetter: false, avgLabel: "por minuto");
        _gpu.Set(s.GpuTemp, Avg(x => x.GpuMax), 0, higherIsBetter: false, avgLabel: "máx.");
        return false;
    }

    /// <summary>One live figure: label, rolling value and unit, and the average it is compared with.</summary>
    private sealed class Fig : StackPanel
    {
        private readonly TextBlock _value = new() { FontSize = 24, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text) };
        private readonly TextBlock _avg = Ui.Text(12, Palette.Muted);
        private readonly Roller _roll;
        private readonly Roller _roll1;

        public Fig(string label, string unit)
        {
            VerticalAlignment = VerticalAlignment.Center;
            Children.Add(Ui.Text(12, Palette.Muted, null, label));
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            line.Children.Add(_value);
            if (unit != "") line.Children.Add(new TextBlock { Text = " " + unit, FontSize = 12, FontFamily = Palette.Mono, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5) });
            Children.Add(line);
            Children.Add(_avg);
            _roll = new Roller(0, t => _value.Text = t);
            _roll1 = new Roller(1, t => _value.Text = t);
        }

        public void Set(double? v, double? avg, int dec, bool higherIsBetter, string avgLabel = "")
        {
            (dec == 0 ? _roll : _roll1).Set(v is { } x ? Math.Round(x, dec) : null);
            if (avg is not { } a) { _avg.Text = "sin media todavía"; _avg.Foreground = Palette.Brush(Palette.Muted); return; }
            _avg.Text = $"tu media{(avgLabel == "" ? "" : " " + avgLabel)}: {Palette.Num(a, dec)}";
            var better = v is { } y && (higherIsBetter ? y >= a * 0.97 : y <= a * 1.03 + (dec == 1 ? 0.05 : 0));
            _avg.Foreground = Palette.Brush(v is null ? Palette.Muted : better ? Palette.Pos : Palette.Warn);
        }
    }
}
