using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>Plays a 0 → 1 progress over <paramref name="seconds"/> on the shared motion clock.</summary>
public sealed class Tween(double seconds, Action<double> apply) : IMover
{
    private double _t;
    public void Start() { _t = 0; apply(0); Motion.Start(this); }
    public bool Step(double dt) { _t = Math.Min(1, _t + dt / seconds); apply(_t); return _t < 1; }
}

/// <summary>Drawing helpers shared by the analysis charts (ECharts' look on the dashboard).</summary>
internal static class Draw
{
    public static readonly Color Grid = Palette.Grid, Axis = Palette.Hex("#3a3a3e"), Cell0 = Palette.Hex("#1c1c23");
    public static readonly Color[] Heat = new[] { "#1c1c23", "#1b3358", "#24518f", "#3a7ad0", "#8cbcff" }.Select(Palette.Hex).ToArray();
    private static readonly Dictionary<(string, double, Color, FontFamily, double), FormattedText> Cache = [];

    public static FormattedText Text(Visual v, string s, double size, Color c, FontFamily? f = null)
    {
        f ??= Palette.Sans;
        var dpi = VisualTreeHelper.GetDpi(v).PixelsPerDip;
        var key = (s, size, c, f, dpi);
        if (Cache.TryGetValue(key, out var t)) return t;
        if (Cache.Count > 2000) Cache.Clear();
        t = new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(f), size, Palette.Brush(c), dpi);
        Cache[key] = t;
        return t;
    }

    public static Pen Pen(Color c, double w, double a = 1, double[]? dash = null)
    {
        var p = new Pen(Palette.Brush(c, a), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (dash is not null) p.DashStyle = new DashStyle(dash, 0);
        p.Freeze();
        return p;
    }

    /// <summary>A "nice" step (1, 2, 2.5, 5 × 10ⁿ) near <paramref name="x"/>.</summary>
    public static double Nice(double x)
    {
        if (x <= 0 || !double.IsFinite(x)) return 1;
        var e = Math.Pow(10, Math.Floor(Math.Log10(x)));
        var f = x / e;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10) * e;
    }

    /// <summary>A smooth line through the points (Catmull-Rom as cubic Béziers), like ECharts' smooth: 0.25.</summary>
    public static StreamGeometry Smooth(IReadOnlyList<Point> pts, double k, bool closeTo = false, double baseY = 0)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (pts.Count == 0) return g;
            c.BeginFigure(closeTo ? new Point(pts[0].X, baseY) : pts[0], closeTo, closeTo);
            if (closeTo) c.LineTo(pts[0], false, false);
            for (var i = 0; i < pts.Count - 1; i++)
            {
                Point p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Count - 1, i + 2)];
                var c1 = new Point(p1.X + (p2.X - p0.X) * k / 2, p1.Y + (p2.Y - p0.Y) * k / 2);
                var c2 = new Point(p2.X - (p3.X - p1.X) * k / 2, p2.Y - (p3.Y - p1.Y) * k / 2);
                c.BezierTo(c1, c2, p2, true, true);
            }
            if (closeTo) c.LineTo(new Point(pts[^1].X, baseY), false, false);
        }
        g.Freeze();
        return g;
    }

    public static LinearGradientBrush Fade(Color c, double a)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        b.GradientStops.Add(new GradientStop(Palette.A(c, a), 0));
        b.GradientStops.Add(new GradientStop(Palette.A(c, 0), 1));
        b.Freeze();
        return b;
    }

    public static string Hours(double minutes) => Ui.Duration(minutes);
}

/// <summary>Hours played per day over the last six months, as the dashboard's calendar heatmap: a week per column,
/// Monday on top; the chosen period at full colour; hover for the day, click to filter the sessions.</summary>
public sealed class CalendarHeat : FrameworkElement
{
    public static readonly (double Max, Color C, string Label)[] Pieces =
    [
        (0, Palette.Hex("#1c1c23"), "Sin jugar"), (60, Palette.Hex("#1b3358"), "Hasta 1 h"), (120, Palette.Hex("#24518f"), "1–2 h"),
        (240, Palette.Hex("#3a7ad0"), "2–4 h"), (double.MaxValue, Palette.Hex("#8cbcff"), "Más de 4 h"),
    ];
    private const double Left = 26, Top = 22, CellH = 30;
    private DateTime _from, _start, _monday;
    private DateTime? _selected, _hover;
    private double _intro = 1;
    private readonly Tween _tween;
    public event Action<DateTime>? DayClicked;

    public CalendarHeat()
    {
        Height = Top + 7 * CellH + 4;
        _tween = new Tween(0.9, p => { _intro = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) => { if (DayAt(e.GetPosition(this)) is { } d && History.MinutesByDay.GetValueOrDefault(d) > 0) { e.Handled = true; DayClicked?.Invoke(d); } };
        Cursor = Cursors.Hand;
    }

    public void Set(DateTime from, DateTime? selected, bool animate)
    {
        _from = from; _selected = selected;
        _start = History.Today.AddDays(-(History.DaysOfHistory - 1));
        _monday = _start.AddDays(-(((int)_start.DayOfWeek + 6) % 7));
        if (animate) _tween.Start(); else InvalidateVisual();
    }

    private int Cols => (int)((History.Today - _monday).TotalDays / 7) + 1;
    private double CellW => Math.Max(4, (ActualWidth - Left - 2) / Math.Max(1, Cols));

    private Rect CellRect(DateTime d)
    {
        var col = (int)((d - _monday).TotalDays / 7);
        var row = ((int)d.DayOfWeek + 6) % 7;
        return new Rect(Left + col * CellW, Top + row * CellH, CellW, CellH);
    }

    private DateTime? DayAt(Point p)
    {
        if (p.X < Left || p.Y < Top) return null;
        int col = (int)((p.X - Left) / CellW), row = (int)((p.Y - Top) / CellH);
        if (row > 6) return null;
        var d = _monday.AddDays(col * 7 + row);
        return d < _start || d > History.Today ? null : d;
    }

    private void Hover(Point p)
    {
        var d = DayAt(p);
        if (d != _hover) { _hover = d; InvalidateVisual(); }
        if (d is not { } day) { TipLayer.Current?.Hide(); return; }
        var m = History.MinutesByDay.GetValueOrDefault(day);
        TipLayer.Current?.Show(this, p, Fmt.LongDate(day), m > 0 ? $"`{Ui.Duration(m)}`" : "Sin jugar");
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_start == default) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        string[] week = ["L", "M", "X", "J", "V", "S", "D"];
        for (var r = 0; r < 7; r++)
        {
            var t = Draw.Text(this, week[r], 11, Palette.Muted);
            dc.DrawText(t, new Point(Left - 8 - t.Width, Top + r * CellH + (CellH - t.Height) / 2));
        }
        var lastMonth = -1;
        var i = 0;
        var n = (History.Today - _start).TotalDays + 1;
        for (var d = _start; d <= History.Today; d = d.AddDays(1), i++)
        {
            var rc = CellRect(d);
            // a month's name over its first week; the first month only if a couple of its weeks are shown
            if (d.Month != lastMonth && (lastMonth != -1 || (new DateTime(d.Year, d.Month, 1).AddMonths(1) - d).TotalDays >= 14))
            {
                var name = Fmt.Months[d.Month - 1];
                var t = Draw.Text(this, char.ToUpper(name[0]) + name[1..], 11, Palette.Muted);
                if (rc.X + t.Width < ActualWidth) dc.DrawText(t, new Point(rc.X, 2));
            }
            lastMonth = d.Month;
            // each day fades in a little after the one before (animationDelay i * 3 ms)
            var a = Math.Clamp((_intro * (0.9 + n * 0.003) - i * 0.003) / 0.3, 0, 1);
            if (a <= 0) continue;
            var m = History.MinutesByDay.GetValueOrDefault(d);
            var c = Pieces.First(p => m <= p.Max || (p.Max == 0 && m == 0)).C;
            if (m > 0) c = Pieces.Skip(1).First(p => m <= p.Max).C;
            var inner = new Rect(rc.X + 1.5, rc.Y + 1.5, Math.Max(1, rc.Width - 3), rc.Height - 3);
            var op = (d >= _from ? 1 : 0.28) * a;
            dc.PushOpacity(op);
            dc.DrawRoundedRectangle(Palette.Brush(c), null, inner, 4, 4);
            dc.Pop();
            if (d == _selected || d == _hover)
                dc.DrawRoundedRectangle(null, Draw.Pen(Palette.Text, 1.5, d == _selected ? 1 : 0.7), inner, 4, 4);
        }
    }
}

/// <summary>Minutes played by weekday and hour (the dashboard's "Cuándo juegas" heatmap).</summary>
public sealed class DayHourHeat : FrameworkElement
{
    private const double L = 22, R = 2, T = 4, B = 24;
    private double[,] _m = new double[7, 24];
    private double _max = 1, _intro = 1;
    private int _days;
    private (int D, int H)? _hover;
    private readonly Tween _tween;

    public DayHourHeat()
    {
        Height = 196;
        _tween = new Tween(1.3, p => { _intro = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    public void Set(double[,] m, int days, bool animate)
    {
        _m = m; _days = days; _max = 1;
        foreach (var v in m) _max = Math.Max(_max, v);
        if (animate) _tween.Start(); else InvalidateVisual();
    }

    private double CW => (ActualWidth - L - R) / 24;
    private double CH => (ActualHeight - T - B) / 7;

    private void Hover(Point p)
    {
        int h = (int)((p.X - L) / CW), d = (int)((p.Y - T) / CH);
        if (p.X < L || p.Y < T || h > 23 || d > 6) { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); return; }
        if (_hover != (d, h)) { _hover = (d, h); InvalidateVisual(); }
        TipLayer.Current?.Show(this, p, $"{Fmt.WeekLong[d]}, {h:00}:00–{(h + 1) % 24:00}:00", $"`{Ui.Duration(_m[d, h])}` en {_days} días");
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        string[] week = ["L", "M", "X", "J", "V", "S", "D"];
        for (var d = 0; d < 7; d++)
        {
            var t = Draw.Text(this, week[d], 11, Palette.Muted);
            dc.DrawText(t, new Point(L - 8 - t.Width, T + d * CH + (CH - t.Height) / 2));
        }
        for (var h = 0; h < 24; h += 3)
        {
            var t = Draw.Text(this, $"{h:00}", 11, Palette.Muted, Palette.Mono);
            dc.DrawText(t, new Point(L + h * CW + (CW - t.Width) / 2, ActualHeight - B + 6));
        }
        for (var d = 0; d < 7; d++)
            for (var h = 0; h < 24; h++)
            {
                var delay = (h * 18 + d * 30) / 1000.0;
                var a = Math.Clamp((_intro * 1.3 - delay) / 0.35, 0, 1);
                if (a <= 0) continue;
                var v = _m[d, h];
                var c = v <= 0 ? Draw.Heat[0] : v <= _max * 0.25 ? Draw.Heat[1] : v <= _max * 0.5 ? Draw.Heat[2] : v <= _max * 0.75 ? Draw.Heat[3] : Draw.Heat[4];
                var rc = new Rect(L + h * CW + 1, T + d * CH + 1, Math.Max(1, CW - 2), Math.Max(1, CH - 2));
                dc.PushOpacity(a);
                dc.DrawRoundedRectangle(Palette.Brush(c), _hover == (d, h) ? Draw.Pen(Palette.Text, 1) : null, rc, 3, 3);
                dc.Pop();
            }
    }
}

/// <summary>A metric per session over the period, for one game (the dashboard's "Rendimiento" chart): a smooth glowing
/// line with a fading area, the day of the last driver change marked.</summary>
public sealed class TrendChart : FrameworkElement
{
    private const double L = 46, R = 8, T = 22, B = 24;
    private List<(DateTime At, double V)> _pts = [];
    private DateTime _from, _to;
    private Color _c = Palette.Frames;
    private DateTime? _driver;
    private double _lo, _hi, _step, _intro = 1;
    private int? _hover;
    private readonly Tween _tween;

    public TrendChart()
    {
        Height = 176;
        _tween = new Tween(0.9, p => { _intro = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    public void Set(List<(DateTime At, double V)> pts, DateTime from, Color c, DateTime? driver, bool animate)
    {
        _pts = pts; _from = from; _to = History.Today.AddDays(1); _c = c; _driver = driver is { } d && d >= from ? d : null;
        var vals = pts.Count > 0 ? pts.Select(p => p.V).ToList() : [0];
        double lo = vals.Min(), hi = vals.Max(), pad = Math.Max(4, (hi - lo) * 0.25);
        _lo = Math.Max(0, Math.Floor((lo - pad) / 10) * 10); _hi = Math.Ceiling((hi + pad) / 10) * 10;
        if (_hi <= _lo) _hi = _lo + 10;
        _step = Draw.Nice((_hi - _lo) / 4);
        _hover = null;
        if (animate) _tween.Start(); else InvalidateVisual();
    }

    private double X(DateTime t) => L + (ActualWidth - L - R) * (t - _from).TotalMilliseconds / Math.Max(1, (_to - _from).TotalMilliseconds);
    private double Y(double v) => T + (ActualHeight - T - B) * (1 - (v - _lo) / (_hi - _lo));

    private void Hover(Point p)
    {
        if (_pts.Count == 0) return;
        var i = 0; var best = double.MaxValue;
        for (var k = 0; k < _pts.Count; k++) { var dx = Math.Abs(X(_pts[k].At) - p.X); if (dx < best) { best = dx; i = k; } }
        if (_hover != i) { _hover = i; InvalidateVisual(); }
        var pt = _pts[i];
        TipLayer.Current?.Show(this, p, $"{Fmt.LongDate(pt.At)} · {Fmt.Clock(pt.At)}", $"`{Palette.Num(pt.V, 0)} FPS`");
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W < 60 || _from == default) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        for (var v = _lo; v <= _hi + 0.001; v += _step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(Draw.Pen(Draw.Grid, 1), new Point(L, y), new Point(W - R, y));
            var t = Draw.Text(this, Palette.Num(v, 0), 11, Palette.Muted, Palette.Mono);
            dc.DrawText(t, new Point(L - 8 - t.Width, y - t.Height / 2));
        }
        dc.DrawLine(Draw.Pen(Draw.Axis, 1), new Point(L, H - B + 0.5), new Point(W - R, H - B + 0.5));
        var days = Math.Max(1, (_to - _from).TotalDays);
        var every = Math.Max(1, Math.Ceiling(days / 5));
        double lastRight = -1;
        for (var d = _from; d < _to; d = d.AddDays(every))
        {
            var t = Draw.Text(this, Fmt.ShortDate(d), 11, Palette.Muted, Palette.Mono);
            var x = X(d) - t.Width / 2;
            if (x < lastRight + 8 || x + t.Width > W) continue;
            dc.DrawText(t, new Point(Math.Max(L - 8, x), H - B + 6)); lastRight = x + t.Width;
        }
        if (_driver is { } drv)
        {
            var x = Math.Round(X(drv)) + 0.5;
            dc.DrawLine(Draw.Pen(Palette.Muted, 1, 1, [3, 3]), new Point(x, T), new Point(x, H - B));
            var t = Draw.Text(this, "Driver nuevo", 11, Palette.Soft);
            dc.DrawText(t, new Point(Math.Min(x + 4, W - R - t.Width), T - t.Height - 2));
        }
        if (_pts.Count == 0) return;
        var pts = _pts.Select(p => new Point(X(p.At), Y(p.V))).ToList();
        // revealed from the left as the chart opens
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, L + (W - L) * Motion.SpringAt(_intro), H)));
        if (pts.Count > 1)
        {
            dc.DrawGeometry(Draw.Fade(_c, 0.3), null, Draw.Smooth(pts, 0.25, true, H - B));
            var line = Draw.Smooth(pts, 0.25);
            dc.DrawGeometry(null, Draw.Pen(_c, 10, 0.08), line);
            dc.DrawGeometry(null, Draw.Pen(_c, 6, 0.15), line);
            dc.DrawGeometry(null, Draw.Pen(_c, 2.5), line);
        }
        var symbols = pts.Count < 24;
        for (var i = 0; i < pts.Count; i++)
        {
            if (!symbols && _hover != i) continue;
            var r = _hover == i ? 6 : 3.5;
            dc.DrawEllipse(Palette.Brush(_c), Draw.Pen(Palette.Surface, 2), pts[i], r, r);
        }
        dc.Pop();
        if (_hover is { } h) dc.DrawLine(Draw.Pen(Palette.Muted, 1), new Point(pts[h].X, T), new Point(pts[h].X, H - B));
    }
}

/// <summary>Minutes per day across the period, as small bars that grow in from the left (Spark in Analytics.tsx).</summary>
public sealed class SparkBars : FrameworkElement
{
    private double[] _v = [];
    private double _intro = 1;
    private readonly Tween _tween;
    public SparkBars() { Height = 26; Margin = new Thickness(0, 8, 0, 0); _tween = new Tween(1.4, p => { _intro = p; InvalidateVisual(); }); }
    public void Set(double[] v, bool animate) { _v = v; if (animate) _tween.Start(); else InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        if (_v.Length == 0) return;
        double W = ActualWidth, H = ActualHeight, max = Math.Max(1, _v.Max()), w = W / _v.Length;
        for (var k = 0; k < _v.Length; k++)
        {
            var delay = 0.25 + k * (0.6 / _v.Length);
            var p = Motion.SpringAt(Math.Clamp((_intro * 1.4 - delay) / 0.5, 0, 1));
            if (p <= 0) continue;
            var h = Math.Max(1, _v[k] / max * H) * p;
            var c = _v[k] > 0 ? Palette.Frames : Palette.TickOff;
            var a = _v[k] > 0 ? 0.45 + _v[k] / max * 0.55 : 1;
            dc.DrawRoundedRectangle(Palette.Brush(c, a), null, new Rect(k * w + w * 0.15, H - h, Math.Max(1, w * 0.7), h), 0.6, 0.6);
        }
    }
}

/// <summary>
/// A session's series against its elapsed time (the session page's ECharts lines): any number of lines, dots on the
/// moments that matter, the user's marks, and a bright cursor that the replay moves. Clicking jumps the replay there.
/// </summary>
public sealed class TimeChart : Grid
{
    public sealed record Line(double?[] V, Color C, string Name, bool Dashed = false, double Area = 0, double Width = 1.75, bool Glow = true);
    public sealed record Dot(int I, double V, Color C);
    public const double L = 52, R = 10, Tp = 10, B = 22;

    private readonly Plot _plot;
    private readonly Rectangle _cursor = new() { Width = 1.5, Fill = Palette.Brush(Palette.Text, 0.85), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    private readonly Rectangle _cursorGlow = new() { Width = 7, Fill = Palette.Brush(Palette.Text, 0.12), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, RadiusX = 3, RadiusY = 3 };
    private readonly Rectangle _hover = new() { Width = 1, Fill = Palette.Brush(Palette.Muted), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, Visibility = Visibility.Hidden };
    private double _cursorT = -1;
    public Func<int, string[]>? Tip { get; set; }
    public event Action<double>? Seek;

    public TimeChart(double height)
    {
        Height = height;
        _plot = new Plot { CacheMode = new BitmapCache { SnapsToDevicePixels = false } };
        Children.Add(_plot); Children.Add(_hover); Children.Add(_cursorGlow); Children.Add(_cursor);
        foreach (var r in new[] { _cursor, _cursorGlow, _hover }) { r.VerticalAlignment = VerticalAlignment.Top; r.Margin = new Thickness(0, Tp, 0, 0); r.Height = Math.Max(0, height - Tp - B); }
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        MouseMove += (_, e) => MoveHover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover.Visibility = Visibility.Hidden; TipLayer.Current?.Hide(); };
        MouseLeftButtonDown += (_, e) => { e.Handled = true; if (_plot.T.Length > 0) Seek?.Invoke(_plot.TimeAt(e.GetPosition(this).X)); };
        SizeChanged += (_, _) => PlaceCursor();
    }

    public void Set(double[] t, double total, IEnumerable<Line> lines, double min, double max, double? step, string unit, IEnumerable<Dot>? dots = null, IEnumerable<double>? marks = null)
    {
        if (max <= min) max = min + 1;
        if (step is null)
        {
            // about four lines, on round values
            var st = Draw.Nice((max - min) / 4);
            min = Math.Floor(min / st) * st; max = Math.Ceiling(max / st) * st;
            step = st;
        }
        _plot.T = t; _plot.Total = Math.Max(1, total); _plot.Lines = lines.ToList(); _plot.Min = min; _plot.Max = max;
        _plot.Step = step.Value; _plot.Unit = unit;
        _plot.Dots = dots?.ToList() ?? []; _plot.Marks = marks?.ToList() ?? [];
        _plot.InvalidateVisual();
        PlaceCursor();
    }

    public double CacheScale { set { if (_plot.CacheMode is BitmapCache c && Math.Abs(c.RenderAtScale - value) > 0.01) c.RenderAtScale = value; } }

    /// <summary>Where the replay is, in seconds.</summary>
    public double CursorAt { set { _cursorT = value; PlaceCursor(); } }

    private void PlaceCursor()
    {
        var on = _cursorT >= 0 && _plot.T.Length > 0 && ActualWidth > 0;
        _cursor.Visibility = _cursorGlow.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        if (!on) return;
        var x = _plot.X(_cursorT, ActualWidth);
        _cursor.RenderTransform = new TranslateTransform(x - 0.75, 0);
        _cursorGlow.RenderTransform = new TranslateTransform(x - 3.5, 0);
    }

    private void MoveHover(Point p)
    {
        if (_plot.T.Length == 0 || p.X < L || p.X > ActualWidth - R) { _hover.Visibility = Visibility.Hidden; TipLayer.Current?.Hide(); return; }
        var t = _plot.TimeAt(p.X);
        var i = Math.Clamp((int)Math.Round(t / Math.Max(1, _plot.Total) * (_plot.T.Length - 1)), 0, _plot.T.Length - 1);
        _hover.Visibility = Visibility.Visible;
        _hover.RenderTransform = new TranslateTransform(_plot.X(_plot.T[i], ActualWidth), 0);
        if (Tip?.Invoke(i) is { } lines) TipLayer.Current?.Show(this, p, lines);
    }

    private sealed class Plot : FrameworkElement
    {
        public double[] T = [];
        public double Total = 1, Min, Max = 1, Step = 1;
        public string Unit = "";
        public List<Line> Lines = [];
        public List<Dot> Dots = [];
        public List<double> Marks = [];

        public double X(double t, double w) => L + (w - L - R) * Math.Clamp(t / Total, 0, 1);
        public double TimeAt(double x) => Math.Clamp((x - L) / Math.Max(1, ActualWidth - L - R), 0, 1) * Total;
        private double Y(double v) => Tp + (ActualHeight - Tp - B) * (1 - (Math.Clamp(v, Min, Max) - Min) / (Max - Min));

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            if (W < 80 || T.Length == 0) return;
            for (var v = Min; v <= Max + 1e-6; v += Step)
            {
                var y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(Draw.Pen(Draw.Grid, 1, 1, [2, 4]), new Point(L, y), new Point(W - R, y));
                var lab = Draw.Text(this, $"{Palette.Num(v, Step < 1 ? 1 : 0)} {Unit}".Trim(), 11, Palette.Muted, Palette.Mono);
                dc.DrawText(lab, new Point(L - 8 - lab.Width, y - lab.Height / 2));
            }
            dc.DrawLine(Draw.Pen(Palette.Hex("#34343d"), 1), new Point(L, H - B + 0.5), new Point(W - R, H - B + 0.5));
            // x axis: about six times, rounded to whole minutes
            double[] steps = [30, 60, 120, 300, 600, 900, 1200, 1800, 3600];
            var st = steps.FirstOrDefault(s => Total / s <= 6, 7200);
            double lastRight = -1;
            for (var s = 0.0; s <= Total + 0.1; s += st)
            {
                var lab = Draw.Text(this, Fmt.Mmss(s), 11, Palette.Muted, Palette.Mono);
                var x = X(s, W) - lab.Width / 2;
                if (x < lastRight + 6 || x + lab.Width > W) continue;
                dc.DrawText(lab, new Point(x, H - B + 5)); lastRight = x + lab.Width;
            }
            foreach (var m in Marks)
            {
                var x = Math.Round(X(m, W)) + 0.5;
                dc.DrawLine(Draw.Pen(Mark.Color, 1.25, 0.9, [3, 3]), new Point(x, Tp), new Point(x, H - B));
                dc.DrawGeometry(Palette.Brush(Mark.Color), null, Mark.Flag(x, Tp));
            }
            foreach (var line in Lines)
            {
                // a gap where there is no sample (the line breaks, as ECharts does with nulls)
                var runs = new List<List<Point>>();
                List<Point>? cur = null;
                for (var i = 0; i < T.Length && i < line.V.Length; i++)
                {
                    if (line.V[i] is not { } v) { cur = null; continue; }
                    if (cur is null) { cur = []; runs.Add(cur); }
                    cur.Add(new Point(X(T[i], W), Y(v)));
                }
                var pen = Draw.Pen(line.C, line.Width, 1, line.Dashed ? [5 / line.Width, 3 / line.Width] : null);
                foreach (var run in runs)
                {
                    if (run.Count < 2) continue;
                    var geo = PolyLine(run);
                    if (line.Area > 0) dc.DrawGeometry(Draw.Fade(line.C, line.Area), null, Area(run, H - B));
                    if (line.Glow) dc.DrawGeometry(null, Draw.Pen(line.C, line.Width + 5, 0.10), geo);
                    dc.DrawGeometry(null, pen, geo);
                }
            }
            // many dots (hundreds of stutters in a long session) are drawn smaller, so the line still shows
            var dense = Dots.Count > 60;
            foreach (var d in Dots)
            {
                if (d.I < 0 || d.I >= T.Length) continue;
                var p = new Point(X(T[d.I], W), Y(d.V));
                if (!dense) dc.DrawEllipse(Palette.Brush(d.C, 0.35), null, p, 6.5, 6.5);
                dc.DrawEllipse(Palette.Brush(d.C, dense ? 0.85 : 1), null, p, dense ? 2.6 : 4.5, dense ? 2.6 : 4.5);
            }
        }

        private static StreamGeometry PolyLine(List<Point> pts)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(pts[0], false, false); c.PolyLineTo(pts.Skip(1).ToList(), true, true); }
            g.Freeze();
            return g;
        }

        private static StreamGeometry Area(List<Point> pts, double baseY)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(pts[0].X, baseY), true, true);
                c.PolyLineTo(pts, false, false);
                c.LineTo(new Point(pts[^1].X, baseY), false, false);
            }
            g.Freeze();
            return g;
        }
    }
}

/// <summary>The marks the user leaves with the hotkey: their own colour (no other area uses yellow) and a small flag.</summary>
public static class Mark
{
    public static readonly Color Color = Palette.Hex("#ffd84d");
    public static Geometry Flag(double x, double top)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x, top - 1), true, true);
            c.LineTo(new Point(x + 7, top + 2.5), true, false);
            c.LineTo(new Point(x, top + 6), true, false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>The replay's slider: a track with every stutter (red) and mark (yellow) on it, filled up to the thumb.</summary>
public sealed class ScrubBar : FrameworkElement
{
    private int _n = 1, _pos;
    private List<int> _events = [], _marks = [];
    private bool _drag;
    private readonly Spring _thumb;
    private double _thumbScale = 1;
    public event Action<int>? Changed;

    public ScrubBar()
    {
        Height = 32; Cursor = Cursors.Hand;
        _thumb = new Spring(500, 28, 0.002, v => { _thumbScale = v; InvalidateVisual(); });
        _thumb.Jump(1);
        MouseLeftButtonDown += (_, e) => { _drag = true; CaptureMouse(); _thumb.To(1.25); Pick(e.GetPosition(this).X); e.Handled = true; };
        MouseMove += (_, e) => { if (_drag) Pick(e.GetPosition(this).X); };
        MouseLeftButtonUp += (_, _) => { _drag = false; ReleaseMouseCapture(); _thumb.To(1); };
        LostMouseCapture += (_, _) => { _drag = false; _thumb.To(1); };
    }

    public void Set(int n, IEnumerable<int> events, IEnumerable<int> marks) { _n = Math.Max(1, n); _events = events.Distinct().ToList(); _marks = marks.ToList(); InvalidateVisual(); }
    public int Pos { get => _pos; set { if (_pos == value) return; _pos = Math.Clamp(value, 0, _n - 1); InvalidateVisual(); } }

    private const double Pad = 9;
    private double X(int i) => Pad + (ActualWidth - 2 * Pad) * (_n <= 1 ? 0 : (double)i / (_n - 1));

    private void Pick(double x)
    {
        var i = (int)Math.Round((x - Pad) / Math.Max(1, ActualWidth - 2 * Pad) * (_n - 1));
        i = Math.Clamp(i, 0, _n - 1);
        if (i == _pos) return;
        _pos = i; InvalidateVisual(); Changed?.Invoke(i);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, cy = ActualHeight / 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, ActualHeight));
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Raised), null, new Rect(Pad, cy - 3, W - 2 * Pad, 6), 3, 3);
        foreach (var e in _events)
        {
            var x = X(e);
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Neg, 0.25), null, new Rect(x - 3, cy - 9, 6, 18), 3, 3);
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Neg), null, new Rect(x - 1.5, cy - 7, 3, 14), 1.5, 1.5);
        }
        var tx = X(_pos);
        var fill = new LinearGradientBrush(Palette.A(Palette.Frames, 0.3), Palette.Frames, 0);
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Frames, 0.18), null, new Rect(Pad, cy - 6, Math.Max(0, tx - Pad), 12), 6, 6);
        dc.DrawRoundedRectangle(fill, null, new Rect(Pad, cy - 3, Math.Max(0, tx - Pad), 6), 3, 3);
        foreach (var m in _marks)
        {
            var x = X(m);
            dc.DrawRoundedRectangle(Palette.Brush(Mark.Color), null, new Rect(x - 1.5, cy - 10, 3, 20), 1.5, 1.5);
            dc.DrawGeometry(Palette.Brush(Mark.Color), null, Mark.Flag(x, cy - 12));
        }
        var r = 9 * _thumbScale;
        dc.DrawEllipse(Palette.Brush(Palette.Frames, 0.18), null, new Point(tx, cy), r + 8, r + 8);
        dc.DrawEllipse(Palette.Brush(Palette.Frames, 0.35), null, new Point(tx, cy), r + 4, r + 4);
        dc.DrawEllipse(Palette.Brush(Palette.Text), null, new Point(tx, cy), r, r);
    }
}
