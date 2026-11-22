using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>Choosing the session to compare with: the same game's first, newest on top.</summary>
public sealed class ComparePicker : Page
{
    public ComparePicker(INav nav, SessionRow a) : base(nav)
    {
        var g = History.Game(a.Game);
        HeadLeft.Children.Insert(0, new Btn("Sesión", nav.Back, icon: Icons.Stroke(Icons.Back, Palette.Text, 12), height: 28) { Margin = new Thickness(0, 0, 14, 0) });
        H1.Text = "Comparar";
        Subline.Set($"Elige la sesión con la que comparar la de {g.Name} del {Fmt.ShortDate(a.Start)} a las {Fmt.Clock(a.Start)}.");
        var same = History.Sessions.Where(s => s.Id != a.Id && s.Game == a.Game).OrderByDescending(s => s.Start).ToList();
        var other = History.Sessions.Where(s => s.Game != a.Game).OrderByDescending(s => s.Start).ToList();
        if (same.Count > 0)
        {
            Body.Children.Add(SectionTitle($"Otras sesiones de {g.Name}"));
            Body.Children.Add(Table(same, a));
        }
        if (other.Count > 0)
        {
            var t = SectionTitle("Otros juegos"); t.Margin = new Thickness(0, 22, 0, 14);
            Body.Children.Add(t);
            Body.Children.Add(Table(other, a));
        }
        if (same.Count + other.Count == 0) Body.Children.Add(Label("No hay otra sesión con la que comparar todavía."));
    }

    private Card Table(List<SessionRow> rows, SessionRow a)
    {
        var c = NewCard(Palette.Frames, "");
        var b = new StackPanel { Margin = new Thickness(-12, -6, -12, -4) };
        b.Children.Add(new SessionTable(rows, s => Nav.Compare(a, s)));
        c.Body.Children.Add(b);
        Ui.Enter(c, 0.05);
        return c;
    }

    protected override void Layout(double width) { }
}

/// <summary>
/// Two sessions side by side: their figures with the change from A to B, and their FPS, stutters per minute and
/// temperatures over the game on one time axis (A solid, B dashed). Says plainly when a change is within the usual
/// spread between games.
/// </summary>
public sealed class CompareView : Page
{
    private static readonly Color CA = Palette.Frames, CB = Palette.Gpu;
    private readonly SessionRow _a, _b;
    private readonly Card _figs, _over;
    private readonly Grid _who = new();
    private double _w = 1200;

    public CompareView(INav nav, SessionRow a, SessionRow b) : base(nav)
    {
        _a = a; _b = b;
        HeadLeft.Children.Insert(0, new Btn("Sesión", nav.Back, icon: Icons.Stroke(Icons.Back, Palette.Text, 12), height: 28) { Margin = new Thickness(0, 0, 14, 0) });
        H1.Text = "Comparación";
        Subline.Set("Cargando las dos sesiones…");
        _figs = NewCard(Palette.Frames, "Cifras");
        _over = NewCard(Palette.Gpu, "A lo largo de la partida");
        _who.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _who.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var wa = Who("A", CA, a); wa.Margin = new Thickness(0, 0, 6, 0);
        var wb = Who("B", CB, b); wb.Margin = new Thickness(6, 0, 0, 0); Grid.SetColumn(wb, 1);
        _who.Children.Add(wa); _who.Children.Add(wb);
        Load();
    }

    private FrameworkElement Who(string letter, Color c, SessionRow s)
    {
        var g = History.Game(s.Game);
        var k = new Kpi($"Sesión {letter}", c, v => "") { Cursor = System.Windows.Input.Cursors.Hand };
        k.Value.Text = g.Name;
        k.Value.FontFamily = Palette.Sans; k.Value.FontWeight = FontWeights.Bold; k.Value.FontSize = 22;
        k.DeltaText = $"{Fmt.LongDate(s.Start)} · {Fmt.Clock(s.Start)} · {Ui.Duration(s.Minutes)}";
        Press.Click(k, () => Nav.Session(s));
        return k;
    }

    private SeriesData? _da, _db;

    private async void Load()
    {
        _da = await History.Series(_a);
        _db = await History.Series(_b);
        Subline.Set(Verdict());
        BuildFigures();
        BuildOver();
        Arrange();
    }

    protected override void Layout(double width) { _w = width; Arrange(); }

    private void Arrange()
    {
        Body.Children.Clear();
        Page.Detach(_who); _who.Margin = new Thickness(0, 0, 0, 24);
        Body.Children.Add(_who);
        var g = _w >= 1140 ? Columns(12, 24, [(_figs, 5), (_over, 7)]) : Columns(12, 24, [(_figs, 12), (_over, 12)]);
        g.Margin = new Thickness(-12, 0, -12, 0);
        _figs.VerticalAlignment = VerticalAlignment.Top;
        Body.Children.Add(g);
        EnterOnce(_who, _figs, _over);
    }

    private static double Rate(SessionRow s) => s.Minutes > 0 ? s.Stutters / s.Minutes : 0;

    /// <summary>One sentence: what changed from A to B beyond the usual spread (±5 % for frame figures, ±15 % for stutters).</summary>
    private string Verdict()
    {
        var parts = new List<string>();
        string Ch(double? a, double? b, double noise, bool higherBetter, string name)
        {
            if (a is not { } x || b is not { } y || x == 0) return "";
            var ch = (y - x) / x;
            if (Math.Abs(ch) < noise) return "";
            var better = ch > 0 == higherBetter;
            return $"{name} {Ui.Signed(ch * 100, 0)} % ({(better ? "mejor" : "peor")})";
        }
        foreach (var p in new[] { Ch(_a.Low, _b.Low, 0.05, true, "1% low"), Ch(_a.Fps, _b.Fps, 0.05, true, "FPS medio"), Ch(Rate(_a), Rate(_b), 0.15, false, "tirones por minuto") })
            if (p != "") parts.Add(p);
        var head = parts.Count == 0
            ? "B y A rindieron igual: ninguna diferencia pasa de lo que varía de una partida a otra (±5 % en FPS, ±15 % en tirones)."
            : $"B frente a A: {string.Join(", ", parts)}. Lo demás, dentro de lo que varía entre partidas.";
        if (_a.Game != _b.Game) head += " Son juegos distintos: para medir un cambio, compara sesiones del mismo juego.";
        return head;
    }

    private void BuildFigures()
    {
        var st = new StackPanel();
        st.Children.Add(SessionView.Compare4("", "A", "B", "Cambio", true, Palette.Muted));
        void Row(string k, double? a, double? b, int good, int dec, string unit = "", bool pct = false)
        {
            string U(double? v) => v is null ? "—" : Palette.Num(v, dec) + unit;
            if (a is null || b is null) { st.Children.Add(SessionView.Compare4(k, U(a), U(b), "—", false, Palette.Muted)); return; }
            double x = Math.Round(a.Value, dec), y = Math.Round(b.Value, dec), dl = y - x;
            var c = good == 0 || Math.Abs(dl) < Math.Pow(10, -dec) / 2 ? Palette.Muted : dl * good > 0 ? Palette.Pos : Palette.Neg;
            var delta = pct && x != 0 ? $"{Ui.Signed(dl / x * 100, 0)} %" : Ui.Signed(dl, dec) + unit;
            st.Children.Add(SessionView.Compare4(k, Palette.Num(x, dec) + unit, Palette.Num(y, dec) + unit, delta, false, c));
        }
        Row("FPS medio", _a.Fps, _b.Fps, 1, 0, pct: true);
        Row("1% low", _a.Low, _b.Low, 1, 0, pct: true);
        Row("0,1% low", _a.Low01, _b.Low01, 1, 0, pct: true);
        Row("Tirones por minuto", Rate(_a), Rate(_b), -1, 1, pct: true);
        Row("Peor tirón", _da?.Events.Select(e => (double?)e.Ms).Max(), _db?.Events.Select(e => (double?)e.Ms).Max(), -1, 0, " ms");
        Row("GPU máx.", _a.GpuMax, _b.GpuMax, -1, 0, " °C");
        Row("CPU máx.", _a.CpuMax, _b.CpuMax, -1, 0, " °C");
        Row("Ping medio", _a.Ping, _b.Ping, -1, 0, " ms");
        Row("RAM del juego", _a.GameRamMax, _b.GameRamMax, 0, 1, " GB");
        Row("Duración (min)", _a.Minutes, _b.Minutes, 0, 0);
        var note = Label("En verde lo que mejora de A a B y en rojo lo que empeora. Entre dos partidas normales del mismo juego, el FPS varía en torno a un ±5 % y los tirones un ±15 %.", 12.5);
        note.TextWrapping = TextWrapping.Wrap; note.Margin = new Thickness(0, 12, 0, 0);
        st.Children.Add(note);
        _figs.Body.Children.Clear();
        _figs.Body.Children.Add(st);
    }

    private void BuildOver()
    {
        var st = new StackPanel();
        if (_da is null || _db is null) { st.Children.Add(Label("Falta alguna de las dos series de muestras.")); _over.Body.Children.Clear(); _over.Body.Children.Add(st); return; }
        var n = Math.Max(_da.N, _db.N);
        var step = _da.Step;
        var t = Enumerable.Range(0, n).Select(i => (double)i * step).ToArray();
        double?[] Pad(double?[] v) { var r = new double?[n]; Array.Copy(v, r, Math.Min(v.Length, n)); return r; }
        double?[] PerMin(SeriesData d)
        {
            var r = new double?[n];
            for (var i = 0; i < d.N; i++) { var ti = d.T[i]; r[i] = d.Events.Count(e => e.T > ti - 60 && e.T <= ti); }
            return r;
        }
        var total = t[^1];
        void Chart(string title, double?[] a, double?[] b, string unit, double? min = null)
        {
            var all = a.Concat(b).Where(v => v is not null).Select(v => v!.Value).ToList();
            if (all.Count == 0) return;
            double lo = min ?? Math.Max(0, Math.Floor(all.Min() * 0.9 / 10) * 10), hi = Math.Ceiling(all.Max() * 1.08 / 10) * 10;
            if (hi <= lo) hi = lo + 10;
            var c = new TimeChart(130);
            c.Set(t, total, [new TimeChart.Line(a, CA, "A", Area: 0.18), new TimeChart.Line(b, CB, "B", Dashed: true, Glow: false)], lo, hi, null, unit);
            c.Tip = i => [$"`{Fmt.Mmss(t[i])}`", $"A `{Palette.Num(a[i], 0)} {unit}`", $"B `{Palette.Num(b[i], 0)} {unit}`"];
            var head = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
            var lg = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (name, col, dashed) in new[] { ("A", CA, false), ("B", CB, true) })
            {
                lg.Children.Add(new Line { X1 = 0, X2 = 14, Y1 = 1, Y2 = 1, Stroke = Palette.Brush(col), StrokeThickness = 2, StrokeDashArray = dashed ? [2.5, 1.5] : null, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
                lg.Children.Add(Label(name, 12));
            }
            DockPanel.SetDock(lg, Dock.Right); head.Children.Add(lg);
            head.Children.Add(Label(title, 13, Palette.Soft));
            st.Children.Add(head);
            st.Children.Add(c);
        }
        Chart("FPS", Pad(_da.Fps), Pad(_db.Fps), "FPS");
        Chart("Tirones en el último minuto", PerMin(_da), PerMin(_db), "", 0);
        Chart("Temperatura de la CPU", Pad(_da.Cpu), Pad(_db.Cpu), "°C");
        Chart("Temperatura de la GPU", Pad(_da.Gpu), Pad(_db.Gpu), "°C");
        var note = Label("Las dos sesiones, desde su primer minuto: el eje es el tiempo jugado, no la hora.", 12.5);
        note.Margin = new Thickness(0, 10, 0, 0); note.TextWrapping = TextWrapping.Wrap;
        st.Children.Add(note);
        _over.Body.Children.Clear();
        _over.Body.Children.Add(st);
    }
}
