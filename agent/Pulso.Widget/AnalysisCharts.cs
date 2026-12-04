using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// A figure's small chart (the four figures of «Análisis» each carry one): a bar per day or per session. The first time
/// the bars grow in from the left; after that (another period or game) each bar springs from its old height to its new
/// one. Hover shows the bar's value.
/// </summary>
public sealed class SparkBars : FrameworkElement
{
    private double[] _v = [], _was = [], _to = [];
    private double _intro = 1, _morph = 1;
    private bool _shown;
    private int _hover = -1;
    private readonly Color _c;
    private readonly Tween _tween, _spring;
    /// <summary>The tooltip's lines for bar i.</summary>
    public Func<int, string[]>? Tip { get; set; }

    public SparkBars(Color c)
    {
        _c = c;
        Height = 30; Margin = new Thickness(0, 10, 0, 0);
        _tween = new Tween(1.4, p => { _intro = p; InvalidateVisual(); });
        _spring = new Tween(0.7, p => { _morph = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = -1; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    private double[] Shown()
    {
        var k = Motion.SpringAt(_morph);
        return _to.Select((t, i) => i < _was.Length ? _was[i] + (t - _was[i]) * k : t).ToArray();
    }

    public void Set(double[] v, bool animate)
    {
        var max = Math.Max(1e-9, v.DefaultIfEmpty(0).Max());
        var to = v.Select(x => x / max).ToArray();
        if (animate && _shown && to.Length == _to.Length) { _was = Shown(); _to = to; _v = v; _spring.Start(); return; }
        _v = v; _to = to; _was = to; _morph = 1;
        if (animate) { _shown = true; _tween.Start(); } else InvalidateVisual();
    }

    private void Hover(Point p)
    {
        if (_v.Length == 0) return;
        var i = Math.Clamp((int)(p.X / Math.Max(1, ActualWidth) * _v.Length), 0, _v.Length - 1);
        if (i != _hover) { _hover = i; InvalidateVisual(); }
        if (Tip?.Invoke(i) is { } lines) TipLayer.Current?.Show(this, p, lines);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (_to.Length == 0) return;
        var f = Shown();
        var w = W / f.Length;
        for (var k = 0; k < f.Length; k++)
        {
            var delay = 0.25 + k * (0.6 / f.Length);
            var p = Motion.SpringAt(Math.Clamp((_intro * 1.4 - delay) / 0.5, 0, 1));
            if (p <= 0) continue;
            var on = f[k] > 0.001;
            var h = Math.Max(2, f[k] * H) * p;
            var a = on ? 0.45 + f[k] * 0.55 : 1;
            if (_hover >= 0 && _hover != k) a *= 0.55;
            var bw = Math.Max(1.5, w * (f.Length > 40 ? 0.62 : 0.7));
            dc.DrawRoundedRectangle(Palette.Brush(on ? _c : Palette.TickOff, a), null, new Rect(k * w + (w - bw) / 2, H - h, bw, h), Math.Min(2, bw / 2), Math.Min(2, bw / 2));
        }
    }
}

/// <summary>The streak's small chart: the last two weeks as a row of days, lit where you played; today outlined.</summary>
public sealed class DayDots : FrameworkElement
{
    public const int N = 14;
    private bool[] _was = new bool[N], _on = new bool[N];
    private double[] _min = new double[N];
    private double _intro = 1, _morph = 1;
    private bool _shown;
    private int _hover = -1;
    private readonly Color _c;
    private readonly Tween _tween, _blend;

    public DayDots(Color c)
    {
        _c = c;
        Height = 30; Margin = new Thickness(0, 10, 0, 0);
        _tween = new Tween(0.9, p => { _intro = p; InvalidateVisual(); });
        _blend = new Tween(0.45, p => { _morph = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = -1; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    /// <summary>Minutes played on each of the last 14 days, oldest first.</summary>
    public void Set(double[] minutes, bool animate)
    {
        _was = _on; _min = minutes; _on = minutes.Select(m => m > 0).ToArray();
        if (!animate) { _morph = 1; InvalidateVisual(); }
        else if (_shown) _blend.Start();
        else { _shown = true; _morph = 1; _tween.Start(); }
    }

    private double Slot => ActualWidth / N;

    private void Hover(Point p)
    {
        var i = Math.Clamp((int)(p.X / Math.Max(1, Slot)), 0, N - 1);
        if (i != _hover) { _hover = i; InvalidateVisual(); }
        var day = History.Today.AddDays(i - (N - 1));
        TipLayer.Current?.Show(this, p, i == N - 1 ? $"Hoy, {Fmt.LongDate(day)}" : Fmt.LongDate(day), _min[i] > 0 ? $"`{Ui.Duration(_min[i])}`" : "Sin jugar");
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        var s = Math.Min(Slot - 4, H);
        var k = Motion.SpringAt(_morph);
        for (var i = 0; i < N; i++)
        {
            var p = Motion.SpringAt(Math.Clamp((_intro * 0.9 - i * 0.025) / 0.45, 0, 1));
            if (p <= 0) continue;
            var cx = i * Slot + Slot / 2;
            var size = s * (0.6 + 0.4 * p);
            var rc = new Rect(cx - size / 2, H - s + (s - size) / 2, size, size);
            var dim = _hover >= 0 && _hover != i ? 0.6 : 1;
            var lit = _on[i] ? (_was[i] ? 1 : k) : (_was[i] ? 1 - k : 0);
            dc.PushOpacity(p * dim);
            dc.DrawRoundedRectangle(Palette.Brush(Palette.TickOff), null, rc, 3, 3);
            if (lit > 0) { dc.PushOpacity(lit); dc.DrawRoundedRectangle(Palette.Brush(_c), null, rc, 3, 3); dc.Pop(); }
            if (i == N - 1) dc.DrawRoundedRectangle(null, Draw.Pen(Palette.Text, 1.25, 0.7), rc, 3, 3);
            dc.Pop();
        }
    }
}

/// <summary>
/// Hours played per day of the period (per week over 90 days and more), each bar stacked by game in the game's colour.
/// The bars grow in the first time; after that each segment springs to its new size. Hover for the day's games, click
/// a bar to see its sessions.
/// </summary>
public sealed class DayBars : FrameworkElement
{
    private const double L = 40, R = 4, T = 10, B = 24;
    public sealed record Bucket(DateTime From, DateTime To, Dictionary<string, double> Minutes)
    {
        public double Total => Minutes.Values.Sum();
    }

    private List<Bucket> _b = [];
    private List<string> _order = [];        // stacking order: the history's order of games, so a game keeps its place
    private Dictionary<(int, string), double> _was = [];
    private double _maxWas = 1, _max = 1, _step = 60, _intro = 1, _morph = 1;
    private bool _weeks, _shown;
    private int _hover = -1;
    private DateTime? _selected;
    private readonly Tween _tween, _spring;
    public event Action<DateTime, DateTime>? BucketClicked;
    public bool Weeks => _weeks;

    public DayBars()
    {
        Height = 196; Cursor = Cursors.Hand;
        _tween = new Tween(1.1, p => { _intro = p; InvalidateVisual(); });
        _spring = new Tween(0.7, p => { _morph = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = -1; TipLayer.Current?.Hide(); InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) =>
        {
            var i = At(e.GetPosition(this));
            if (i < 0 || _b[i].Total <= 0) return;
            e.Handled = true;
            BucketClicked?.Invoke(_b[i].From, _b[i].To);
        };
    }

    public static List<Bucket> Buckets(DateTime from, int days, IEnumerable<SessionRow> sessions, out bool weeks)
    {
        weeks = days > 31;
        var list = new List<Bucket>();
        var end = History.Today.AddDays(1);
        if (!weeks) for (var d = from; d < end; d = d.AddDays(1)) list.Add(new Bucket(d, d.AddDays(1), []));
        else
        {
            var monday = from.AddDays(-(((int)from.DayOfWeek + 6) % 7));
            for (var d = monday; d < end; d = d.AddDays(7)) list.Add(new Bucket(d < from ? from : d, d.AddDays(7) > end ? end : d.AddDays(7), []));
        }
        foreach (var s in sessions)
        {
            var b = list.FirstOrDefault(b => s.Start >= b.From && s.Start < b.To);
            if (b is not null) b.Minutes[s.Game] = b.Minutes.GetValueOrDefault(s.Game) + s.Minutes;
        }
        return list;
    }

    public void Set(DateTime from, int days, IEnumerable<SessionRow> sessions, DateTime? selected, bool animate)
    {
        var shownWas = Values();
        var countWas = _b.Count;
        _b = Buckets(from, days, sessions, out _weeks);
        _selected = selected;
        _order = History.Games.Keys.ToList();
        var maxWas = _maxWas + (_max - _maxWas) * Motion.SpringAt(_morph);
        var top = Math.Max(1, _b.Select(b => b.Total).DefaultIfEmpty(0).Max());
        _step = Draw.Nice(top / 60 / 3) * 60;
        if (_step < 30) _step = 30;
        _max = Math.Ceiling(top / _step) * _step;
        if (animate && _shown && countWas == _b.Count) { _was = shownWas; _maxWas = maxWas; _morph = 0; _spring.Start(); return; }
        _was = []; _maxWas = _max; _morph = 1;
        if (animate) { _shown = true; _tween.Start(); } else InvalidateVisual();
    }

    public void Select(DateTime? from) { _selected = from; InvalidateVisual(); }

    /// <summary>The minutes as drawn right now (mid-spring), per bar and game.</summary>
    private Dictionary<(int, string), double> Values()
    {
        var k = Motion.SpringAt(_morph);
        var d = new Dictionary<(int, string), double>();
        for (var i = 0; i < _b.Count; i++)
            foreach (var g in _b[i].Minutes.Keys.Concat(_was.Keys.Where(x => x.Item1 == i).Select(x => x.Item2)).Distinct())
                d[(i, g)] = Seg(i, g, k);
        return d;
    }

    private double Seg(int i, string g, double k)
    {
        var to = _b[i].Minutes.GetValueOrDefault(g);
        if (k >= 1) return to;
        var from = _was.GetValueOrDefault((i, g));
        return from + (to - from) * k;
    }

    private double Slot => (ActualWidth - L - R) / Math.Max(1, _b.Count);

    private int At(Point p)
    {
        if (_b.Count == 0 || p.X < L || p.X > ActualWidth - R) return -1;
        return Math.Clamp((int)((p.X - L) / Slot), 0, _b.Count - 1);
    }

    public string Label(Bucket b) => _weeks ? $"Semana del {Fmt.ShortDate(b.From)}" : Fmt.LongDate(b.From);

    private void Hover(Point p)
    {
        var i = At(p);
        if (i != _hover) { _hover = i; InvalidateVisual(); }
        if (i < 0) { TipLayer.Current?.Hide(); return; }
        var b = _b[i];
        var lines = new List<string> { Label(b) };
        if (b.Total <= 0) lines.Add("Sin jugar");
        else
        {
            if (b.Minutes.Count > 1) lines.Add($"Total `{Ui.Duration(b.Total)}`");
            foreach (var (g, m) in b.Minutes.OrderByDescending(x => x.Value)) lines.Add($"{History.Game(g).Name} `{Ui.Duration(m)}`");
            lines.Add("Pulsa para ver sus sesiones");
        }
        TipLayer.Current?.Show(this, p, lines.ToArray());
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (W < 80 || _b.Count == 0) return;
        var k = Motion.SpringAt(_morph);
        var max = _maxWas + (_max - _maxWas) * k;
        double Y(double m) => T + (H - T - B) * (1 - m / Math.Max(1, max));
        for (var v = 0.0; v <= _max + 0.1; v += _step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            if (y < T - 1) continue;
            dc.DrawLine(Draw.Pen(Draw.Grid, 1, 1, v == 0 ? null : [2, 4]), new Point(L, y), new Point(W - R, y));
            var t = Draw.Text(this, v == 0 ? "0" : $"{Palette.Num(v / 60, v % 60 == 0 ? 0 : 1)} h", 11, Palette.Muted, Palette.Mono);
            dc.DrawText(t, new Point(L - 8 - t.Width, y - t.Height / 2));
        }
        var slot = Slot;
        var bw = Math.Min(28, Math.Max(3, slot * 0.62));
        // dates: about six, never overlapping
        double lastRight = -1;
        var every = Math.Max(1, (int)Math.Ceiling(_b.Count / 6.0));
        for (var i = _b.Count - 1; i >= 0; i -= every)
        {
            var t = Draw.Text(this, i == _b.Count - 1 && !_weeks ? "hoy" : Fmt.ShortDate(_b[i].From), 11, Palette.Muted, Palette.Mono);
            var x = L + i * slot + slot / 2 - t.Width / 2;
            x = Math.Min(x, W - R - t.Width);
            if (lastRight >= 0 && x + t.Width > lastRight - 8) continue;
            dc.DrawText(t, new Point(Math.Max(L - 6, x), H - B + 6));
            lastRight = x;
        }
        for (var i = 0; i < _b.Count; i++)
        {
            var delay = i * (0.45 / _b.Count);
            var p = Motion.SpringAt(Math.Clamp((_intro * 1.1 - delay) / 0.6, 0, 1));
            if (p <= 0) continue;
            var x = L + i * slot + (slot - bw) / 2;
            var sel = _selected is { } s && s == _b[i].From;
            var dim = (_hover >= 0 && _hover != i) || (_selected is not null && !sel) ? 0.45 : 1;
            dc.PushOpacity(dim);
            var top = H - B;
            var segs = _order.Select(g => (g, m: Seg(i, g, k) * p)).Where(x => x.m > 0.01).ToList();
            for (var j = 0; j < segs.Count; j++)
            {
                var h = segs[j].m / Math.Max(1, max) * (H - T - B);
                // a 2px gap of the card between stacked games
                var gap = j < segs.Count - 1 ? 2 : 0;
                var hh = Math.Max(1.5, h - gap);
                var c = History.Game(segs[j].g).Color;
                dc.DrawRoundedRectangle(Palette.Brush(c), null, new Rect(x, top - hh, bw, hh), Math.Min(3, bw / 2), Math.Min(3, bw / 2));
                top -= h;
            }
            if (segs.Count == 0) dc.DrawRoundedRectangle(Palette.Brush(Palette.TickOff), null, new Rect(x, H - B - 2, bw, 2), 1, 1);
            dc.Pop();
            if (sel || _hover == i)
            {
                var rc = new Rect(L + i * slot + 1, T - 4, Math.Max(0, slot - 2), Math.Max(0, H - B - T + 6));
                dc.DrawRoundedRectangle(Palette.Brush(Palette.Text, sel ? 0.07 : 0.04), null, rc, 4, 4);
            }
        }
    }
}

/// <summary>
/// A figure per session over the period (the «Rendimiento» chart): a smooth glowing line per game, or per sensor, with a
/// fading area when there is only one; the day of the last driver change marked. Hover for the session under the
/// pointer, click to open it.
/// </summary>
public sealed class TrendChart : FrameworkElement
{
    public sealed record Pt(DateTime At, double V, long Id);
    public sealed record Line(string Name, Color C, List<Pt> Pts);
    private const double L = 46, R = 10, T = 22, B = 24;
    private List<Line> _lines = [];
    private DateTime _from, _to;
    private List<(DateTime Day, string Label)> _changes = [];
    private string _unit = "FPS";
    private double _lo, _hi, _step, _intro = 1;
    private (int L, int I)? _hover;
    private readonly Tween _tween;
    public event Action<long>? PointClicked;

    public TrendChart()
    {
        Height = 196;
        _tween = new Tween(0.9, p => { _intro = p; InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = null; TipLayer.Current?.Hide(); InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) => { if (_hover is { } h) { e.Handled = true; PointClicked?.Invoke(_lines[h.L].Pts[h.I].Id); } };
    }

    public void Set(List<Line> lines, DateTime from, string unit, bool fromZero, List<(DateTime Day, string Label)> changes, bool animate)
    {
        _lines = lines.Where(l => l.Pts.Count > 0).ToList(); _from = from; _to = History.Today.AddDays(1); _unit = unit;
        _changes = changes.Where(c => c.Day >= from).OrderBy(c => c.Day).ToList();
        var vals = _lines.SelectMany(l => l.Pts).Select(p => p.V).DefaultIfEmpty(0).ToList();
        double lo = vals.Min(), hi = vals.Max();
        var st = Draw.Nice(Math.Max(1, hi - lo) / 3);
        _lo = fromZero ? 0 : Math.Max(0, Math.Floor((lo - st * 0.5) / st) * st);
        _hi = Math.Ceiling((hi + st * 0.5) / st) * st;
        if (_hi <= _lo) _hi = _lo + st;
        _step = Draw.Nice((_hi - _lo) / 4);
        _hover = null;
        Cursor = _lines.Count > 0 ? Cursors.Hand : null;
        if (animate) _tween.Start(); else InvalidateVisual();
    }

    private double X(DateTime t) => L + (ActualWidth - L - R) * (t - _from).TotalMilliseconds / Math.Max(1, (_to - _from).TotalMilliseconds);
    private double Y(double v) => T + (ActualHeight - T - B) * (1 - (v - _lo) / (_hi - _lo));

    private void Hover(Point p)
    {
        (int, int)? best = null; var bd = double.MaxValue;
        for (var l = 0; l < _lines.Count; l++)
            for (var i = 0; i < _lines[l].Pts.Count; i++)
            {
                var q = _lines[l].Pts[i];
                // nearest in time first, then the line nearest the pointer
                var d = Math.Abs(X(q.At) - p.X) * 4 + Math.Abs(Y(q.V) - p.Y);
                if (d < bd) { bd = d; best = (l, i); }
            }
        if (best != _hover) { _hover = best; InvalidateVisual(); }
        if (best is not { } b) { TipLayer.Current?.Hide(); return; }
        var pt = _lines[b.Item1].Pts[b.Item2];
        var s = History.ById(pt.Id);
        var head = s is null ? _lines[b.Item1].Name : History.Game(s.Game).Name;
        var lines = new List<string> { head, $"{Fmt.LongDate(pt.At)} · {Fmt.Clock(pt.At)}" };
        // every line's value for this session (GPU and CPU are two lines of the same sessions)
        foreach (var line in _lines)
            if (line.Pts.FirstOrDefault(x => x.Id == pt.Id) is { } v) lines.Add($"{(_lines.Count > 1 && line.Name != head ? line.Name + " " : "")}`{Palette.Num(v.V, _unit == "tirones/h" ? 1 : 0)} {_unit}`");
        lines.Add("Pulsa para abrir la sesión");
        TipLayer.Current?.Show(this, p, lines.ToArray());
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W < 60 || _from == default) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        for (var v = _lo; v <= _hi + 0.001; v += _step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(Draw.Pen(Draw.Grid, 1, 1, v == _lo ? null : [2, 4]), new Point(L, y), new Point(W - R, y));
            var t = Draw.Text(this, Palette.Num(v, _step < 1 ? 1 : 0), 11, Palette.Muted, Palette.Mono);
            dc.DrawText(t, new Point(L - 8 - t.Width, y - t.Height / 2));
        }
        var u = Draw.Text(this, _unit, 11, Palette.Muted);
        dc.DrawText(u, new Point(L - 8 - u.Width + 4, 0));
        var days = Math.Max(1, (_to - _from).TotalDays);
        var every = Math.Max(1, Math.Ceiling(days / 5));
        double lastLeft = double.MaxValue;
        for (var d = History.Today; d >= _from; d = d.AddDays(-every))
        {
            var t = Draw.Text(this, d == History.Today ? "hoy" : Fmt.ShortDate(d), 11, Palette.Muted, Palette.Mono);
            var x = Math.Min(X(d.AddHours(12)) - t.Width / 2, W - R - t.Width);
            if (x + t.Width > lastLeft - 8 || x < L - 8) continue;
            dc.DrawText(t, new Point(x, H - B + 6)); lastLeft = x;
        }
        // before/after markers: a dashed line each; the ones that fall close together share one label
        var groups = new List<(double X, List<string> Labels)>();
        foreach (var (day, label) in _changes)
        {
            var x = Math.Round(X(day)) + 0.5;
            if (groups.Count > 0 && x - groups[^1].X < 70) { if (!groups[^1].Labels.Contains(label)) groups[^1].Labels.Add(label); }
            else groups.Add((x, [label]));
            dc.DrawLine(Draw.Pen(Palette.Muted, 1, 1, [3, 3]), new Point(x, T), new Point(x, H - B));
        }
        var labelEnd = double.NegativeInfinity;
        foreach (var (x, labels) in groups)
        {
            var t = Draw.Text(this, string.Join(" · ", labels), 11, Palette.Soft);
            var lx = Math.Max(Math.Min(x + 4, W - R - t.Width), labelEnd + 8);
            if (lx + t.Width > W - R + 0.5) continue; // no room left: the line alone says it
            dc.DrawText(t, new Point(lx, T - t.Height - 2));
            labelEnd = lx + t.Width;
        }
        if (_lines.Count == 0)
        {
            var t = Draw.Text(this, "Sin sesiones con este dato en el periodo", 12.5, Palette.Muted);
            dc.DrawText(t, new Point(L + (W - L - R - t.Width) / 2, T + (H - T - B - t.Height) / 2));
            return;
        }
        // revealed from the left as the chart opens
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, Math.Max(0, L + (W - L) * Motion.SpringAt(_intro)), Math.Max(0, H))));
        for (var l = 0; l < _lines.Count; l++)
        {
            var line = _lines[l];
            var pts = line.Pts.Select(p => new Point(X(p.At), Y(p.V))).ToList();
            var faded = _hover is { } hv && hv.L != l && _lines.Count > 1;
            dc.PushOpacity(faded ? 0.35 : 1);
            if (pts.Count > 1)
            {
                if (_lines.Count == 1) dc.DrawGeometry(Draw.Fade(line.C, 0.3), null, Draw.Monotone(pts, true, H - B));
                var geo = Draw.Monotone(pts);
                dc.DrawGeometry(null, Draw.Pen(line.C, 10, 0.08), geo);
                dc.DrawGeometry(null, Draw.Pen(line.C, 6, 0.15), geo);
                dc.DrawGeometry(null, Draw.Pen(line.C, 2), geo);
            }
            var symbols = pts.Count < 24;
            for (var i = 0; i < pts.Count; i++)
            {
                var on = _hover is { } h && h.L == l && h.I == i;
                if (!symbols && !on) continue;
                var r = on ? 6 : 4;
                dc.DrawEllipse(Palette.Brush(line.C), Draw.Pen(Palette.Surface, 2), pts[i], r, r);
            }
            dc.Pop();
        }
        dc.Pop();
        if (_hover is { } hh)
        {
            var x = X(_lines[hh.L].Pts[hh.I].At);
            dc.DrawLine(Draw.Pen(Palette.Muted, 1, 0.8), new Point(x, T), new Point(x, H - B));
        }
    }
}
