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

    /// <summary>A smooth line through points in time order that never runs back or overshoots them (monotone cubic,
    /// Fritsch–Carlson): two sessions close together stay a steep step, not a loop.</summary>
    public static StreamGeometry Monotone(IReadOnlyList<Point> p, bool closeTo = false, double baseY = 0)
    {
        var g = new StreamGeometry();
        var n = p.Count;
        using (var c = g.Open())
        {
            if (n == 0) return g;
            c.BeginFigure(closeTo ? new Point(p[0].X, baseY) : p[0], closeTo, closeTo);
            if (closeTo) c.LineTo(p[0], false, false);
            if (n > 1)
            {
                var d = new double[n - 1];
                for (var i = 0; i < n - 1; i++) d[i] = (p[i + 1].Y - p[i].Y) / Math.Max(1e-6, p[i + 1].X - p[i].X);
                var t = new double[n];
                t[0] = d[0]; t[n - 1] = d[n - 2];
                for (var i = 1; i < n - 1; i++) t[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
                for (var i = 0; i < n - 1; i++)
                {
                    if (d[i] == 0) { t[i] = t[i + 1] = 0; continue; }
                    double a = t[i] / d[i], b = t[i + 1] / d[i], s = a * a + b * b;
                    if (s > 9) { var k = 3 / Math.Sqrt(s); t[i] = k * a * d[i]; t[i + 1] = k * b * d[i]; }
                }
                for (var i = 0; i < n - 1; i++)
                {
                    var h = p[i + 1].X - p[i].X;
                    c.BezierTo(new Point(p[i].X + h / 3, p[i].Y + t[i] * h / 3), new Point(p[i + 1].X - h / 3, p[i + 1].Y - t[i + 1] * h / 3), p[i + 1], true, true);
                }
            }
            if (closeTo) c.LineTo(new Point(p[^1].X, baseY), false, false);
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

/// <summary>Minutes played by weekday and hour (the dashboard's "Cuándo juegas" heatmap). The first time the cells fade in
/// one after the other; after that (another period or game) each cell blends into its new colour.</summary>
public sealed class DayHourHeat : FrameworkElement
{
    private const double L = 22, R = 2, T = 4, B = 24;
    private double[,] _m = new double[7, 24];
    private Color[,] _was = new Color[7, 24], _now = new Color[7, 24];
    private double _max = 1, _intro = 1, _blend = 1;
    private bool _shown;
    private int _days;
    private (int D, int H)? _hover;
    private readonly Tween _tween, _morph;

    public DayHourHeat()
    {
        Height = 196;
        _tween = new Tween(1.3, p => { _intro = p; InvalidateVisual(); });
        _morph = new Tween(0.55, p => { _blend = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    public static Color Piece(double v, double max) =>
        v <= 0 ? Draw.Heat[0] : v <= max * 0.25 ? Draw.Heat[1] : v <= max * 0.5 ? Draw.Heat[2] : v <= max * 0.75 ? Draw.Heat[3] : Draw.Heat[4];

    public void Set(double[,] m, int days, bool animate)
    {
        _m = m; _days = days; _max = 1;
        foreach (var v in m) _max = Math.Max(_max, v);
        _was = _now; _now = new Color[7, 24];
        for (var d = 0; d < 7; d++) for (var h = 0; h < 24; h++) _now[d, h] = Piece(m[d, h], _max);
        if (!animate) { _blend = 1; InvalidateVisual(); }
        else if (_shown) _morph.Start();
        else { _shown = true; _blend = 1; _tween.Start(); }
    }

    private double CW => (ActualWidth - L - R) / 24;
    private double CH => (ActualHeight - T - B) / 7;

    private void Hover(Point p)
    {
        int h = (int)((p.X - L) / CW), d = (int)((p.Y - T) / CH);
        if (p.X < L || p.Y < T || h > 23 || d > 6) { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); return; }
        if (_hover != (d, h)) { _hover = (d, h); InvalidateVisual(); }
        TipLayer.Current?.Show(this, p, $"{Fmt.WeekLong[d]}, {h:00}:00–{(h + 1) % 24:00}:00", _m[d, h] > 0 ? $"`{Ui.Duration(_m[d, h])}` en {_days} días" : "Sin jugar");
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
        var k = Motion.SpringAt(_blend);
        for (var d = 0; d < 7; d++)
            for (var h = 0; h < 24; h++)
            {
                var delay = (h * 18 + d * 30) / 1000.0;
                var a = Math.Clamp((_intro * 1.3 - delay) / 0.35, 0, 1);
                if (a <= 0) continue;
                var rc = new Rect(L + h * CW + 1, T + d * CH + 1, Math.Max(1, CW - 2), Math.Max(1, CH - 2));
                dc.PushOpacity(a);
                // the old colour under the new one fading in (no brush per blended colour)
                var was = _was[d, h];
                if (k < 1 && was.A > 0 && was != _now[d, h]) dc.DrawRoundedRectangle(Palette.Brush(was), null, rc, 3, 3);
                if (k < 1 && was.A > 0 && was != _now[d, h]) dc.PushOpacity(k);
                dc.DrawRoundedRectangle(Palette.Brush(_now[d, h]), null, rc, 3, 3);
                if (k < 1 && was.A > 0 && was != _now[d, h]) dc.Pop();
                if (_hover == (d, h)) dc.DrawRoundedRectangle(null, Draw.Pen(Palette.Text, 1), rc, 3, 3);
                dc.Pop();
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

    /// <summary>A new height (a page that fills the window with its charts).</summary>
    public void Resize(double height)
    {
        Height = height;
        foreach (var r in new[] { _cursor, _cursorGlow, _hover }) r.Height = Math.Max(0, height - Tp - B);
        _plot.InvalidateVisual();
    }

    public TimeChart(double height)
    {
        _plot = new Plot { CacheMode = new BitmapCache { SnapsToDevicePixels = false } };
        Children.Add(_plot); Children.Add(_hover); Children.Add(_cursorGlow); Children.Add(_cursor);
        foreach (var r in new[] { _cursor, _cursorGlow, _hover }) { r.VerticalAlignment = VerticalAlignment.Top; r.Margin = new Thickness(0, Tp, 0, 0); }
        Resize(height);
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
        _plot.Shade = [];
        _plot.InvalidateVisual();
        PlaceCursor();
    }

    /// <summary>How the time axis and tooltips name a moment (seconds from the start); by default «mm:ss» into the session.</summary>
    public Func<double, string>? XLabel { set { _plot.XLabel = value; _plot.InvalidateVisual(); } }

    /// <summary>Stretches (s) shaded behind the lines and labelled «fuera»: time out of the game, which does not count.</summary>
    public List<(double From, double To)> Shade { set { _plot.Shade = value; _plot.InvalidateVisual(); } }
    /// <summary>The word over each shaded stretch («fuera» by default) and its colour.</summary>
    public (string Text, Color C) ShadeLabel { set { _plot.ShadeText = value.Text; _plot.ShadeC = value.C; _plot.InvalidateVisual(); } }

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
        public List<(double From, double To)> Shade = [];
        public Func<double, string>? XLabel;
        public string ShadeText = "fuera";
        public Color ShadeC = Palette.Muted;

        public double X(double t, double w) => L + (w - L - R) * Math.Clamp(t / Total, 0, 1);
        public double TimeAt(double x) => Math.Clamp((x - L) / Math.Max(1, ActualWidth - L - R), 0, 1) * Total;
        private double Y(double v) => Tp + (ActualHeight - Tp - B) * (1 - (Math.Clamp(v, Min, Max) - Min) / (Max - Min));

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            if (W < 80 || T.Length == 0) return;
            foreach (var (from, to) in Shade)
            {
                double x0 = X(from, W), x1 = Math.Max(X(to, W), x0 + 2);
                dc.DrawRectangle(Palette.Brush(ShadeC, 0.13), null, new Rect(x0, Tp, x1 - x0, Math.Max(0, H - Tp - B)));
                var lab = Draw.Text(this, ShadeText, 10.5, ShadeC, Palette.Sans);
                if (x1 - x0 >= lab.Width + 8) dc.DrawText(lab, new Point((x0 + x1 - lab.Width) / 2, Tp + 3));
            }
            for (var v = Min; v <= Max + 1e-6; v += Step)
            {
                var y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(Draw.Pen(Draw.Grid, 1, 1, [2, 4]), new Point(L, y), new Point(W - R, y));
                var lab = Draw.Text(this, $"{Palette.Num(v, Step < 1 ? 1 : 0)} {Unit}".Trim(), 11, Palette.Muted, Palette.Mono);
                dc.DrawText(lab, new Point(L - 8 - lab.Width, y - lab.Height / 2));
            }
            dc.DrawLine(Draw.Pen(Palette.Hex("#34343d"), 1), new Point(L, H - B + 0.5), new Point(W - R, H - B + 0.5));
            // x axis: about six times, rounded to whole minutes
            double[] steps = [10, 15, 30, 60, 120, 300, 600, 900, 1200, 1800, 3600, 7200, 10800, 14400];
            var st = steps.FirstOrDefault(s => Total / s <= 6, 21600);
            double lastRight = -1;
            for (var s = 0.0; s <= Total + 0.1; s += st)
            {
                var lab = Draw.Text(this, (XLabel ?? Fmt.Mmss)(s), 11, Palette.Muted, Palette.Mono);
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
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Raised), null, new Rect(Pad, cy - 3, Math.Max(0, W - 2 * Pad), 6), 3, 3);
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
