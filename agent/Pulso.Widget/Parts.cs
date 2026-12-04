using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>Reading the live feed's JSON without ceremony: a missing or mistyped field is null.</summary>
public static class J
{
    public static JsonElement O(this JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) ? v : default;
    public static double? N(this JsonElement e, string n) { var v = e.O(n); return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null; }
    public static string? S(this JsonElement e, string n) { var v = e.O(n); return v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
    public static bool B(this JsonElement e, string n) => e.O(n).ValueKind == JsonValueKind.True;
    public static bool Is(this JsonElement e) => e.ValueKind == JsonValueKind.Object;
    public static IEnumerable<JsonElement> A(this JsonElement e, string n)
    {
        var v = e.O(n);
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    }
    public static double?[] Nums(this JsonElement e, string n) =>
        e.A(n).Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : (double?)null).ToArray();
}

/// <summary>Small builders shared by the full view.</summary>
public static class Ui
{
    /// <summary>A pill (border-radius: 999px): the radius follows half the real height. WPF does not clamp an
    /// over-large radius the way a browser does; it squashes the corners into an ellipse.</summary>
    public static T Pill<T>(T b) where T : Border
    {
        b.SizeChanged += (_, e) => b.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        return b;
    }

    public static TextBlock Text(double size, Color c, FontFamily? f = null, string text = "") => new()
    {
        Text = text, FontSize = size, Foreground = Palette.Brush(c), FontFamily = f ?? Palette.Sans,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A 1px rule across the top of a row (border-top: 1px solid var(--rule)).</summary>
    public static Rectangle Rule() => new() { Height = 1, Fill = Palette.Brush(Palette.Rule), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };

    public static string Duration(double minutes)
    {
        var m = (int)Math.Round(minutes);
        int h = m / 60, r = m % 60;
        return h == 0 ? $"{r} min" : r == 0 ? $"{h} h" : $"{h} h {r} min";
    }

    public static string Signed(double v, int d)
    {
        if (Math.Abs(v) < Math.Pow(10, -d) / 2) return Palette.Num(0, d);
        return (v > 0 ? "+" : "−") + Palette.Num(Math.Abs(v), d);
    }

    public static string Ago(double ms)
    {
        var s = Math.Max(0, (int)Math.Round(ms / 1000));
        return s < 60 ? $"hace {s} s" : $"hace {s / 60} min";
    }

    /// <summary>The card intro (Card in ui.tsx): from 28px lower, slightly smaller and transparent, into place.</summary>
    public static void Enter(FrameworkElement e, double delay)
    {
        var tt = new TranslateTransform(0, 28);
        var sc = new ScaleTransform(0.97, 0.97);
        var g = new TransformGroup(); g.Children.Add(sc); g.Children.Add(tt);
        e.RenderTransform = g; e.RenderTransformOrigin = new Point(0.5, 0.5);
        e.Opacity = 0;
        var begin = TimeSpan.FromSeconds(delay);
        var d = new Duration(TimeSpan.FromSeconds(0.75));
        DoubleAnimation A(double from, double to) => Motion.Rate(new DoubleAnimation(from, to, d) { BeginTime = begin, EasingFunction = Motion.Spring, FillBehavior = FillBehavior.Stop });
        var o = A(0, 1);
        o.Completed += (_, _) => { e.Opacity = 1; e.RenderTransform = null; };
        e.BeginAnimation(UIElement.OpacityProperty, o);
        tt.BeginAnimation(TranslateTransform.YProperty, A(28, 0));
        sc.BeginAnimation(ScaleTransform.ScaleXProperty, A(0.97, 1));
        sc.BeginAnimation(ScaleTransform.ScaleYProperty, A(0.97, 1));
    }
}

/// <summary>A number that rolls (Ticker) inside a line of text: [prefix] number [suffix], each run styled on its own.</summary>
public sealed class Val : TextBlock
{
    private readonly Run _pre = new(), _num = new(), _suf = new();
    private readonly Roller _roll;

    public Val(int decimals, double size, string suffix = "", double? suffixSize = null, bool suffixMuted = true, FontFamily? numFont = null, FontFamily? suffixFont = null)
    {
        _roll = new Roller(decimals, t => _num.Text = t);
        FontSize = size; FontFamily = numFont ?? Palette.Mono; Foreground = Palette.Brush(Palette.Text);
        VerticalAlignment = VerticalAlignment.Center;
        _num.Text = "—";
        _suf.Text = suffix; _suf.FontFamily = suffixFont ?? Palette.SansMedium;
        if (suffixSize is { } ss) _suf.FontSize = ss;
        if (suffixMuted) _suf.Foreground = Palette.Brush(Palette.Muted);
        _pre.FontFamily = Palette.Sans;
        Inlines.Add(_pre); Inlines.Add(_num); Inlines.Add(_suf);
    }

    public string Suffix { set { if (_suf.Text != value) _suf.Text = value; } }
    public string Prefix { set { if (_pre.Text != value) _pre.Text = value; } }
    public Run PrefixRun => _pre;
    public Run NumberRun => _num;
    public void Set(double? v) => _roll.Set(v);
}

/// <summary>Text that swaps like AnimatePresence mode="wait": the old words fade out, the new ones slide in.</summary>
public sealed class SwapText : TextBlock
{
    private readonly TranslateTransform _tt = new();
    private readonly double _dx, _dy, _inS;
    private string? _key;
    private int _ver;

    public SwapText(double dx, double dy, double seconds = 0.3)
    {
        _dx = dx; _dy = dy; _inS = seconds;
        RenderTransform = _tt;
        TextTrimming = TextTrimming.CharacterEllipsis;
    }

    /// <summary>Shows <paramref name="text"/>; it animates only when <paramref name="key"/> (the text by default) changes.</summary>
    public void Set(string text, Brush? fg = null, string? key = null)
    {
        ToolTip = text.Length > 60 ? text : null; // the whole line when it does not fit
        key ??= text;
        if (key == _key)
        {
            if (Text != text) Text = text;
            if (fg is not null && !ReferenceEquals(Foreground, fg)) Foreground = fg;
            return;
        }
        var first = _key is null;
        _key = key;
        if (first) { Text = text; if (fg is not null) Foreground = fg; return; }
        var v = ++_ver;
        var outA = Motion.Rate(new DoubleAnimation(0, TimeSpan.FromSeconds(0.14)));
        outA.Completed += (_, _) =>
        {
            if (v != _ver) return;
            Text = text;
            if (fg is not null) Foreground = fg;
            var d = new Duration(TimeSpan.FromSeconds(_inS));
            BeginAnimation(OpacityProperty, Motion.Rate(new DoubleAnimation(0, 1, d) { EasingFunction = Motion.Spring }));
            if (_dx != 0) _tt.BeginAnimation(TranslateTransform.XProperty, Motion.Rate(new DoubleAnimation(_dx, 0, d) { EasingFunction = Motion.Spring }));
            if (_dy != 0) _tt.BeginAnimation(TranslateTransform.YProperty, Motion.Rate(new DoubleAnimation(_dy, 0, d) { EasingFunction = Motion.Spring }));
        };
        BeginAnimation(OpacityProperty, outA);
    }
}

/// <summary>.pill: a rounded tag in a status colour, with an optional dot.</summary>
public sealed class Pill : Border
{
    public enum Kind { Pos, Neg, Warn, Neutral }
    private readonly TextBlock _t = new() { FontSize = 12, FontFamily = Palette.SansSemi, VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse _dot = new() { Width = 6, Height = 6, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

    public static readonly Color PosBg = Color.FromArgb(33, 70, 201, 154), PosInk = Palette.Hex("#63d9ae");
    public static readonly Color NegBg = Color.FromArgb(36, 255, 93, 122), NegInk = Palette.Hex("#ff7b93");
    public static readonly Color WarnBg = Color.FromArgb(36, 240, 180, 76), WarnInk = Palette.Hex("#f3c069");
    public static readonly Color NeuBg = Palette.Hex("#1f1f26"), NeuInk = Palette.Hex("#c2c3ca");

    public Pill(bool dot, bool mono = false)
    {
        Height = 22; CornerRadius = new CornerRadius(11); Padding = new Thickness(9, 0, 9, 0);
        VerticalAlignment = VerticalAlignment.Center;
        if (mono) _t.FontFamily = Palette.MonoMedium;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (dot) sp.Children.Add(_dot);
        sp.Children.Add(_t);
        Child = sp;
    }

    public void Set(string? text, Kind k)
    {
        Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is null) return;
        _t.Text = text;
        var (bg, ink) = k switch { Kind.Pos => (PosBg, PosInk), Kind.Neg => (NegBg, NegInk), Kind.Warn => (WarnBg, WarnInk), _ => (NeuBg, NeuInk) };
        Background = Palette.Brush(bg); _t.Foreground = Palette.Brush(ink); _dot.Fill = Palette.Brush(ink);
    }
}

/// <summary>A number that pops (Pop in ui.tsx): it springs from 1.6× and flashes in a colour whenever it changes.</summary>
public sealed class PopNumber : TextBlock
{
    private readonly ScaleTransform _sc = new(1, 1);
    private readonly SolidColorBrush _fg = new(Colors.White);
    private readonly Spring _s;
    private string? _shown;

    public PopNumber()
    {
        RenderTransform = _sc; RenderTransformOrigin = new Point(0.5, 0.5);
        Foreground = _fg;
        _s = new Spring(400, 14, 0.001, v => { _sc.ScaleX = _sc.ScaleY = v; });
    }

    public void Set(string text, Color flash)
    {
        if (text == _shown) return;
        var first = _shown is null;
        _shown = text; Text = text;
        if (first) return;
        _s.Jump(1.6); _s.To(1);
        _fg.BeginAnimation(SolidColorBrush.ColorProperty, Motion.Rate(new ColorAnimation(flash, Colors.White, TimeSpan.FromSeconds(1.2))));
    }
}

/// <summary>.meter: a rounded track filled at the true ratio, the fill fading in from its start, with a bright head.</summary>
public sealed class Meter : FrameworkElement
{
    private readonly Spring _s;
    private double _f;
    private Color _c = Palette.Frames;
    private static readonly Dictionary<Color, Brush> Fills = [];
    private static readonly Brush Head = Palette.Frozen(new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Color.FromArgb(153, 255, 255, 255), 0));

    public Meter(double height = 8)
    {
        Height = height;
        _s = new Spring(120, 20, 0.001, f =>
        {
            if (Math.Abs(f - _f) * Math.Max(1, ActualWidth) < 0.25 && !(f == 0 && _f != 0)) return;
            _f = f; InvalidateVisual();
        });
    }

    public void Set(double value, double max, Color c)
    {
        if (c != _c) { _c = c; InvalidateVisual(); }
        _s.To(max <= 0 || !double.IsFinite(value) ? 0 : Math.Clamp(value / max, 0, 1));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w < 2) return;
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Raised), null, new Rect(0, 0, w, h), r, r);
        var f = Math.Clamp(_f, 0, 1);
        var fw = w * f;
        if (fw < 0.5) return;
        if (!Fills.TryGetValue(_c, out var fill)) Fills[_c] = fill = Palette.Frozen(new LinearGradientBrush(Palette.A(_c, 0.35), _c, 0));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), r, r));
        dc.PushTransform(new ScaleTransform(f, 1));
        dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, w, h), r, r);
        dc.DrawRoundedRectangle(Head, null, new Rect(w - 18, 0, 18, h), r, r);
        dc.Pop(); dc.Pop();
    }
}

/// <summary>Live.tsx Tug: the GPU-busy share as a marker gliding between "esperando a la CPU" and "GPU ocupada".</summary>
public sealed class Tug : FrameworkElement
{
    private readonly Spring _s;
    private double _p = 0.5;
    private bool _on;
    private static readonly Brush Track = Track0();
    private static readonly Pen TickPen = Palette.Frozen(new Pen(Palette.Brush(Colors.White, 0.25), 1));

    private static Brush Track0()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        g.GradientStops.Add(new GradientStop(Palette.A(Palette.Cpu, 0.55), 0));
        g.GradientStops.Add(new GradientStop(Palette.A(Palette.TickOff, 0.55), 0.5));
        g.GradientStops.Add(new GradientStop(Palette.A(Palette.Gpu, 0.55), 1));
        return Palette.Frozen(g);
    }

    public Tug()
    {
        Height = 12;
        _s = new Spring(140, 18, 0.0005, p =>
        {
            if (Math.Abs(p - _p) * Math.Max(1, ActualWidth) < 0.25) return;
            _p = p; InvalidateVisual();
        });
    }

    public void Set(double? share)
    {
        var on = share is not null;
        if (on != _on) { _on = on; InvalidateVisual(); }
        _s.To(Math.Clamp(share ?? 0.5, 0, 1));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        if (w < 10) return;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, 3, w, 6), 3, 3);
        dc.DrawLine(TickPen, new Point(Math.Round(w * 0.85) + 0.5, 0), new Point(Math.Round(w * 0.85) + 0.5, 12));
        if (!_on) return;
        var x = w * _p;
        var c = _p < 0.85 ? Palette.Cpu : Palette.Gpu;
        var glow = new RadialGradientBrush(Palette.A(c, 0.55), Palette.A(c, 0));
        dc.DrawEllipse(glow, null, new Point(x, 6), 22, 22);
        dc.DrawEllipse(Palette.Brush(c), null, new Point(x, 6), 10, 10);
        dc.DrawEllipse(Brushes.White, null, new Point(x, 6), 7, 7);
    }
}

/// <summary>Live.tsx PingHero's signal bars: four bars of 6–18 px, the first <c>q</c> lit in the quality colour.</summary>
public sealed class SignalBars : FrameworkElement
{
    private int _q;
    private Color _c;
    public SignalBars() { Width = 25; Height = 18; VerticalAlignment = VerticalAlignment.Bottom; }
    public void Set(int q, Color c) { if (q == _q && c == _c) return; _q = q; _c = c; InvalidateVisual(); }
    protected override void OnRender(DrawingContext dc)
    {
        double[] hs = [6, 10, 14, 18];
        for (var i = 0; i < 4; i++)
        {
            var r = new Rect(i * 7, 18 - hs[i], 4, hs[i]);
            if (i < _q) dc.DrawRoundedRectangle(Palette.Brush(_c, 0.25), null, new Rect(r.X - 2, r.Y - 2, 8, r.Height + 4), 3, 3);
            dc.DrawRoundedRectangle(Palette.Brush(i < _q ? _c : Palette.Raised), null, r, 2, 2);
        }
    }
}

/// <summary>Stacks its children and shows only those that fit whole (the stutter list fills what the card has left).</summary>
public sealed class FitStack : Panel
{
    public FitStack() { ClipToBounds = true; }

    protected override Size MeasureOverride(Size a)
    {
        double y = 0, w = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(a.Width, double.PositiveInfinity));
            y += c.DesiredSize.Height; w = Math.Max(w, c.DesiredSize.Width);
        }
        return new Size(double.IsInfinity(a.Width) ? w : a.Width, double.IsInfinity(a.Height) ? y : Math.Min(y, a.Height));
    }

    protected override Size ArrangeOverride(Size f)
    {
        double y = 0;
        foreach (UIElement c in InternalChildren)
        {
            var h = c.DesiredSize.Height;
            c.Arrange(y + h <= f.Height + 0.5 ? new Rect(0, y, f.Width, h) : new Rect(0, f.Height + 1000, f.Width, h));
            y += h;
        }
        return f;
    }
}

/// <summary>
/// LiveLine.tsx on WPF: a streaming line with the dashboard's axes ("-8 s … ahora", "10 ms"), a y-range that eases to
/// its new top, the line turning red toward <see cref="Threshold"/>, a red point on every value past it and a live head
/// with a ripple. Fed either with frames (time, ms) or with a once-a-second history.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    public Color Tone { get; init; } = Palette.Frames;
    public double? Threshold { get; set; }
    public double WindowS { get; init; } = 10;
    public double YFloor { get; set; } = 5;
    public string Unit { get; init; } = "ms";
    /// <summary>The colour of a second line drawn beside the first (<see cref="SetSeries"/>): thinner, dashed, no fill.</summary>
    public Color SecondTone { get; init; } = Palette.Soft;

    private readonly List<(double X, double Y)> _pts = [];
    private readonly List<(double X, double Y)> _pts2 = [];
    private double _last, _top;
    private int _pid = -1, _hash;

    // .live-head::after: a ring that ripples out of the newest point. It is not part of the chart but laid over it
    // (see Host): the chart is kept as a cached bitmap redrawn only when the data changes, so the ripple's frames only
    // recompose that bitmap instead of redrawing the whole line every frame.
    private readonly Ellipse _ring = new() { IsHitTestVisible = false, Width = 11, Height = 11, Opacity = 0, StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly BitmapCache _cache = new() { SnapsToDevicePixels = false };
    private readonly TranslateTransform _ringAt = new();
    private Storyboard? _rippleSb;
    private Color _ringColor;

    public LineChart()
    {
        _ring.Stroke = new SolidColorBrush(Colors.Transparent);
        var tg = new TransformGroup(); tg.Children.Add(new ScaleTransform(1, 1)); tg.Children.Add(_ringAt);
        _ring.RenderTransform = tg; _ring.RenderTransformOrigin = new Point(0.5, 0.5);
        CacheMode = _cache;
        Motion.HzChanged += () => { if (_rippleSb is not null) Ripple(_ringColor, true); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopRipple(); else InvalidateVisual(); };
    }

    /// <summary>The chart with its ripple laid over it, ready to place.</summary>
    public Grid Host(Thickness margin)
    {
        var g = new Grid { Margin = margin, MinHeight = MinHeight };
        g.Children.Add(this); g.Children.Add(_ring);
        return g;
    }

    /// <summary>Scale the cached bitmap is drawn at (the full view is scaled as a whole), so it stays sharp.</summary>
    public double CacheScale { set { if (Math.Abs(_cache.RenderAtScale - value) > 0.01) _cache.RenderAtScale = value; } }

    public bool HasData => _pts.Count > 1;

    /// <summary>New frames from the feed (time in seconds, frametime in ms); the last <see cref="WindowS"/> seconds are kept.</summary>
    public void PushFrames(int pid, IReadOnlyList<(double T, double Ms)> frames)
    {
        if (pid != _pid) { _pts.Clear(); _pid = pid; }
        if (frames.Count > 0 && _pts.Count > 0 && frames[0].T < _pts[^1].X - 1) _pts.Clear(); // new session clock
        foreach (var f in frames) _pts.Add((f.T, f.Ms));
        if (_pts.Count > 0)
        {
            var cut = _pts[^1].X - WindowS;
            var drop = 0;
            while (drop < _pts.Count && _pts[drop].X < cut) drop++;
            if (drop > 0) _pts.RemoveRange(0, drop);
            _last = _pts[^1].X;
        }
        Update(frames.Count > 0);
    }

    /// <summary>A history with one value per second, newest last (x = −n … 0), and optionally a second one to compare
    /// it with, on the same scale.</summary>
    public void SetSeries(double?[] values, double?[]? second = null)
    {
        var h = values.Length;
        foreach (var v in values) h = HashCode.Combine(h, v);
        h = HashCode.Combine(h, second?.Length ?? -1);
        foreach (var v in second ?? []) h = HashCode.Combine(h, v);
        var changed = h != _hash;
        _hash = h;
        if (changed)
        {
            _pts.Clear(); _pts2.Clear();
            for (var i = 0; i < values.Length; i++) if (values[i] is { } v) _pts.Add((i - (values.Length - 1), v));
            if (second is not null)
                for (var i = 0; i < second.Length; i++) if (second[i] is { } v) _pts2.Add((i - (second.Length - 1), v));
            _last = 0;
        }
        Update(changed);
    }

    private void Update(bool changed)
    {
        double max = 0;
        foreach (var p in _pts) if (p.Y > max) max = p.Y;
        foreach (var p in _pts2) if (p.Y > max) max = p.Y;
        var target = NiceCeil(Math.Max(YFloor, max * 1.12));
        var cur = _top <= 0 ? target : _top;
        var top = Math.Abs(target - cur) < 0.5 ? target : cur + (target - cur) * (target > cur ? 0.6 : 0.12);
        if (!changed && Math.Abs(top - _top) < 1e-9) return;
        _top = top;
        InvalidateVisual();
    }

    private static double NiceCeil(double v)
    {
        double[] steps = [2, 5, 10, 20, 25, 40, 50, 80, 100, 150, 200, 250, 400, 500, 1000];
        foreach (var s in steps) if (s >= v) return s;
        return Math.Ceiling(v / 500) * 500;
    }

    private static readonly Pen GridPen = Palette.Frozen(new Pen(Palette.Brush(Palette.Track), 1) { DashStyle = Palette.Frozen(new DashStyle([2, 4], 0)) });
    private static readonly Typeface AxisFace = Palette.Face(Palette.Mono);
    private readonly Dictionary<string, FormattedText> _labels = [];

    private FormattedText Label(string s, double dpi)
    {
        if (_labels.TryGetValue(s, out var t)) return t;
        if (_labels.Count > 80) _labels.Clear();
        t = new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, AxisFace, 11, Palette.Brush(Palette.Muted), dpi);
        _labels[s] = t;
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (W < 80 || H < 40) { StopRipple(); return; }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // uPlot's layout: padding 12 top / 22 right, a 58px y axis on the left, a 24px x axis below
        double x0 = 58, x1 = W - 22, y0 = 12, y1 = H - 24, pw = x1 - x0, ph = y1 - y0;
        var top = Math.Max(_top, 1e-6);
        double X(double x) => x0 + (x - (_last - WindowS)) / WindowS * pw;
        double Y(double v) => y1 - Math.Min(v, top) / top * ph;

        // y: dashed lines at a round step, at least 34px apart, labelled "10 ms"
        double[] cand = [0.5, 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000];
        var step = cand.FirstOrDefault(c => c / top * ph >= 34, top);
        for (var v = 0.0; v <= top + 1e-9; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(GridPen, new Point(x0, y), new Point(x1, y));
            var lab = Label($"{Palette.Num(Math.Round(v * 10) / 10, v % 1 == 0 ? 0 : 1)} {Unit}", dpi);
            dc.DrawText(lab, new Point(x0 - 8 - lab.Width, Y(v) - lab.Height / 2));
        }
        // x: "-8 s … ahora"
        var xs = WindowS >= 90 ? 30 : WindowS >= 30 ? 15 : 2;
        for (var s = 0.0; s <= WindowS + 1e-9; s += xs)
        {
            var d = (int)Math.Round(s - WindowS);
            var lab = Label(d == 0 ? "ahora" : $"{d} s", dpi);
            dc.DrawText(lab, new Point(x0 + s / WindowS * pw - lab.Width / 2, y1 + 6));
        }

        // Keep the slowest value of each 1.5px column, so no stutter is lost.
        var n = Math.Max(30, (int)(pw / 1.5));
        var t0 = _last - WindowS;
        (double[] X, double[] Y, bool[] Has) Columns(List<(double X, double Y)> pts)
        {
            var cx = new double[n]; var cy = new double[n]; var ch = new bool[n];
            foreach (var (x, v) in pts)
            {
                var k = Math.Clamp((int)((x - t0) / WindowS * n), 0, n - 1);
                if (!ch[k] || v > cy[k]) { cy[k] = v; cx[k] = x; ch[k] = true; }
            }
            return (cx, cy, ch);
        }

        // the second line under the first: thinner and dashed, so the two never rest on colour alone
        if (_pts2.Count > 1)
        {
            var (sx, sy, sh) = Columns(_pts2);
            var second = new StreamGeometry();
            using (var g = second.Open())
            {
                var started = false;
                for (var k = 0; k < n; k++)
                {
                    if (!sh[k]) continue;
                    var p = new Point(X(sx[k]), Y(sy[k]));
                    if (!started) { g.BeginFigure(p, false, false); started = true; } else g.LineTo(p, true, true);
                }
            }
            second.Freeze();
            dc.PushClip(new RectangleGeometry(new Rect(x0 - 6, 0, Math.Max(0, pw + 12), Math.Max(0, y1))));
            dc.DrawGeometry(null, SecondPen(), second);
            dc.Pop();
        }

        if (_pts.Count < 2) { StopRipple(); return; }
        var (bx, by, has) = Columns(_pts);

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        Point last = default; double lastV = 0;
        using (var g = line.Open())
        using (var a = area.Open())
        {
            var started = false;
            for (var k = 0; k < n; k++)
            {
                if (!has[k]) continue;
                var p = new Point(X(bx[k]), Y(by[k]));
                if (!started) { g.BeginFigure(p, false, false); a.BeginFigure(new Point(p.X, y1), true, true); a.LineTo(p, false, false); started = true; }
                else { g.LineTo(p, true, true); a.LineTo(p, false, false); }
                last = p; lastV = by[k];
            }
            if (started) a.LineTo(new Point(last.X, y1), false, false);
        }
        line.Freeze(); area.Freeze();

        var c = Tone;
        var fill = new LinearGradientBrush { StartPoint = new Point(0, y0), EndPoint = new Point(0, y1), MappingMode = BrushMappingMode.Absolute };
        fill.GradientStops.Add(new GradientStop(Palette.A(c, 0.32), 0));
        fill.GradientStops.Add(new GradientStop(Palette.A(c, 0.08), 0.6));
        fill.GradientStops.Add(new GradientStop(Palette.A(c, 0), 1));
        dc.PushClip(new RectangleGeometry(new Rect(x0 - 6, 0, Math.Max(0, pw + 12), Math.Max(0, y1))));
        dc.DrawGeometry(Palette.Frozen(fill), null, area);

        Brush stroke = Palette.Brush(c);
        if (Threshold is { } thr)
        {
            double lo = Y(thr * 0.72), hi = Y(thr);
            if (Math.Abs(lo - hi) > 0.5)
            {
                var sb = new LinearGradientBrush { StartPoint = new Point(0, lo), EndPoint = new Point(0, hi), MappingMode = BrushMappingMode.Absolute };
                sb.GradientStops.Add(new GradientStop(c, 0)); sb.GradientStops.Add(new GradientStop(Palette.Neg, 1));
                stroke = Palette.Frozen(sb);
            }
        }
        dc.DrawGeometry(null, new Pen(stroke, 2) { LineJoin = PenLineJoin.Round }, line);

        if (Threshold is { } th)
        {
            var ring = new Pen(Palette.Brush(Palette.Neg, 0.35), 3);
            for (var k = 0; k < n; k++)
                if (has[k] && by[k] >= th) dc.DrawEllipse(Palette.Brush(Palette.Neg), ring, new Point(X(bx[k]), Y(by[k])), 4, 4);
        }
        dc.Pop();

        // live head: 9px dot with its glow, red when the newest value is past the threshold
        var hc = Threshold is { } t && lastV >= t ? Palette.Neg : c;
        dc.DrawEllipse(new RadialGradientBrush(Palette.A(hc, 0.6), Palette.A(hc, 0)), null, last, 12, 12);
        dc.DrawEllipse(Palette.Brush(hc), null, last, 4.5, 4.5);
        _ringAt.X = last.X - 5.5; _ringAt.Y = last.Y - 5.5;
        _ring.Opacity = 1;
        Ripple(hc);
    }

    private Pen? _secondPen;
    private Pen SecondPen() => _secondPen ??= Palette.Frozen(new Pen(Palette.Brush(SecondTone, 0.85), 1.5)
        { LineJoin = PenLineJoin.Round, DashStyle = Palette.Frozen(new DashStyle([3, 2.5], 0)), DashCap = PenLineCap.Round });

    private void Ripple(Color c, bool restart = false)
    {
        if (_rippleSb is not null && c == _ringColor && !restart) return;
        _ringColor = c;
        _rippleSb?.Stop();
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var sx = new DoubleAnimation(1, 3.2, TimeSpan.FromSeconds(1.4)) { EasingFunction = Motion.Spring };
        var sy = sx.Clone();
        var fade = new ColorAnimation(Palette.A(c, 0.9), Palette.A(c, 0), TimeSpan.FromSeconds(1.4)) { EasingFunction = Motion.Spring };
        Storyboard.SetTarget(sx, _ring); Storyboard.SetTargetProperty(sx, new PropertyPath("RenderTransform.Children[0].ScaleX"));
        Storyboard.SetTarget(sy, _ring); Storyboard.SetTargetProperty(sy, new PropertyPath("RenderTransform.Children[0].ScaleY"));
        Storyboard.SetTarget(fade, _ring); Storyboard.SetTargetProperty(fade, new PropertyPath("Stroke.Color"));
        sb.Children.Add(sx); sb.Children.Add(sy); sb.Children.Add(fade);
        Motion.Rate(sb);
        sb.Begin();
        _rippleSb = sb;
    }

    private void StopRipple() { _rippleSb?.Stop(); _rippleSb = null; _ring.Opacity = 0; }
}

/// <summary>Live.tsx EmptyTrace: a framed glow with an ECG line that keeps drawing itself, and a hint in the middle.</summary>
public sealed class EmptyTrace : Grid
{
    private readonly Path _path = new()
    {
        Data = Geometry.Parse("M0 70 H210 L232 70 L248 22 L268 108 L284 52 L296 70 H600"), Stretch = Stretch.Fill,
        Stroke = Palette.Brush(Palette.Frames), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, Opacity = 0.55,
        Margin = new Thickness(0, 30, 0, 30), IsHitTestVisible = false,
    };
    private readonly Path _glow;
    public readonly TextBlock Hint = Ui.Text(14, Palette.Soft);

    public EmptyTrace()
    {
        var back = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Hex("#23232b")),
            Background = Palette.Frozen(new RadialGradientBrush(Palette.A(Palette.Frames, 0.07), Palette.A(Palette.Frames, 0)) { RadiusX = 0.6, RadiusY = 0.8 }),
        };
        _glow = new Path { Data = _path.Data, Stretch = Stretch.Fill, Stroke = Palette.Brush(Palette.Frames, 0.18), StrokeThickness = 6, StrokeLineJoin = PenLineJoin.Round, Margin = _path.Margin, IsHitTestVisible = false };
        Hint.TextWrapping = TextWrapping.Wrap; Hint.TextAlignment = TextAlignment.Center; Hint.MaxWidth = 360;
        Hint.HorizontalAlignment = HorizontalAlignment.Center; Hint.Padding = new Thickness(16);
        Children.Add(back); Children.Add(_glow); Children.Add(_path); Children.Add(Hint);
        MinHeight = 120;
        SizeChanged += (_, _) => Animate();
        IsVisibleChanged += (_, _) => Animate();
        Motion.HzChanged += Animate;
    }

    /// <summary>stroke-dasharray 600 (a dash as long as the line, then as much gap), offset 1200 → 0 every 3.2 s.</summary>
    private void Animate()
    {
        foreach (var p in new[] { _glow, _path })
        {
            if (!IsVisible || ActualWidth < 10) { p.BeginAnimation(Shape.StrokeDashOffsetProperty, null); continue; }
            var len = ActualWidth / p.StrokeThickness;
            p.StrokeDashArray = [len, len];
            p.BeginAnimation(Shape.StrokeDashOffsetProperty, Motion.Rate(new DoubleAnimation(2 * len, 0, TimeSpan.FromSeconds(3.2)) { RepeatBehavior = RepeatBehavior.Forever }));
        }
    }
}

/// <summary>Live.tsx CcdMap: per-core load as bars, split by CCD, the V-Cache CCD named and the game's CCD lit.</summary>
public sealed class CcdMap : FrameworkElement
{
    private double[] _v = [];
    private Spring[] _s = [];
    private double[] _avg = [];
    private int _ccds = 1;
    private int? _vcache, _game;
    private static readonly Brush BarBack = Palette.Brush(Palette.Hex("#191920"));
    private readonly Dictionary<(string, int), FormattedText> _texts = [];

    public CcdMap() { Height = 56 + 16; }

    public void Set(double?[] cores, int ccds, int? vcache, int? game)
    {
        if (cores.Length != _v.Length)
        {
            _v = new double[cores.Length];
            _s = new Spring[cores.Length];
            for (var i = 0; i < cores.Length; i++)
            {
                var k = i;
                _s[i] = new Spring(140, 20, 0.0005, x => { if (Math.Abs(x - _v[k]) * 32 >= 0.25 || x == 0) { _v[k] = x; InvalidateVisual(); } });
            }
        }
        var size = ccds == 2 ? (cores.Length + 1) / 2 : cores.Length;
        var groups = ccds == 2 ? 2 : 1;
        var avg = new double[groups];
        for (var gi = 0; gi < groups; gi++)
        {
            double t = 0; var n = 0;
            for (var i = gi * size; i < Math.Min(cores.Length, gi * size + size); i++) { t += cores[i] ?? 0; n++; }
            avg[gi] = n == 0 ? 0 : Math.Round(t / n);
        }
        if (ccds != _ccds || vcache != _vcache || game != _game || !avg.SequenceEqual(_avg)) InvalidateVisual();
        _ccds = ccds; _vcache = vcache; _game = game; _avg = avg;
        for (var i = 0; i < cores.Length; i++) _s[i].To(Math.Max(0.02, (cores[i] ?? 0) / 100));
    }

    private FormattedText T(string s, int kind, double dpi)
    {
        if (_texts.TryGetValue((s, kind), out var t)) return t;
        if (_texts.Count > 40) _texts.Clear();
        t = kind switch
        {
            0 => new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(Palette.SansSemi), 12, Palette.Brush(Palette.Cpu), dpi),
            1 => new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(Palette.Sans), 12, Palette.Brush(Palette.Soft), dpi),
            _ => new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(Palette.Mono), 12, Palette.Brush(Palette.Muted), dpi),
        };
        _texts[(s, kind)] = t;
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_v.Length == 0)
        {
            dc.DrawText(T("Sin datos de carga por núcleo.", 1, dpi), new Point(0, 8));
            return;
        }
        var groups = _ccds == 2 ? 2 : 1;
        var size = _ccds == 2 ? (_v.Length + 1) / 2 : _v.Length;
        const double gap = 16, pad = 8;
        var gw = (W - 2 * pad - gap * (groups - 1)) / groups;
        for (var gi = 0; gi < groups; gi++)
        {
            var gx = pad + gi * (gw + gap);
            if (_game == gi)
            {
                dc.DrawRoundedRectangle(Palette.Brush(Palette.Cpu, 0.06), new Pen(Palette.Brush(Palette.Cpu, 0.25), 1),
                    new Rect(gx - pad + 0.5, 0.5, Math.Max(0, gw + 2 * pad - 1), 56 + 2 * pad - 1), 10, 10);
            }
            var title = _ccds == 2 ? $"CCD{gi} · {(_vcache == gi ? "V-Cache" : _vcache is not null ? "frecuencia" : $"{size} núcleos")}" : $"{_v.Length} núcleos";
            var tt = T(title, _vcache == gi ? 0 : 1, dpi);
            var avg = T($"{Palette.Num(_avg[gi], 0)} %", 2, dpi);
            tt.MaxTextWidth = Math.Max(10, gw - avg.Width - 8); tt.Trimming = TextTrimming.CharacterEllipsis; tt.MaxLineCount = 1;
            dc.DrawText(tt, new Point(gx, pad));
            dc.DrawText(avg, new Point(gx + gw - avg.Width, pad));
            var cols = Math.Min(size, 16);
            var bw = (gw - 3 * (cols - 1)) / cols;
            for (var i = 0; i < size && gi * size + i < _v.Length; i++)
            {
                var v = Math.Clamp(_v[gi * size + i], 0, 1);
                var r = new Rect(gx + (i % cols) * (bw + 3), pad + 24, bw, 32);
                dc.DrawRoundedRectangle(BarBack, null, r, 3, 3);
                var fh = 32 * v;
                var fr = new Rect(r.X, r.Bottom - fh, r.Width, fh);
                var g = new LinearGradientBrush(Palette.A(Palette.Cpu, 0.45 + v * 0.55), Palette.A(Palette.Cpu, 0.25), 90);
                if (v > 0.7) dc.DrawRoundedRectangle(new LinearGradientBrush(Palette.A(Palette.Cpu, 0), Palette.A(Palette.Cpu, 0.45), 90), null, new Rect(fr.X, fr.Y - 6, fr.Width, 8), 2, 2);
                dc.DrawRoundedRectangle(g, null, fr, 2, 2);
            }
        }
    }
}

/// <summary>RamCard's split bar: in use, modified, cached, free, each part gliding to its share.</summary>
public sealed class RamBar : FrameworkElement
{
    public static readonly Color[] Colors0 = [Palette.Ram, Palette.Hex("#b25aa0"), Palette.Hex("#6b3b62"), Palette.TickOff];
    private readonly double[] _f = new double[4];
    private readonly bool[] _has = new bool[4];
    private readonly Spring[] _s = new Spring[4];

    public RamBar()
    {
        Height = 12;
        for (var i = 0; i < 4; i++)
        {
            var k = i;
            _s[i] = new Spring(90, 20, 0.0005, x => { if (Math.Abs(x - _f[k]) * Math.Max(1, ActualWidth) >= 0.25 || x == 0) { _f[k] = x; InvalidateVisual(); } });
        }
    }

    public void Set(double?[] parts)
    {
        var sum = parts.Sum(p => p ?? 0);
        if (sum <= 0) sum = 1;
        for (var i = 0; i < 4; i++)
        {
            var has = (parts[i] ?? 0) > 0;
            if (has != _has[i]) { _has[i] = has; InvalidateVisual(); }
            _s[i].To((parts[i] ?? 0) / sum);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W < 10) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, W, H), H / 2, H / 2));
        dc.DrawRectangle(Palette.Brush(Palette.Surface), null, new Rect(0, 0, W, H));
        var shown = Enumerable.Range(0, 4).Count(i => _has[i]);
        var free = W - 2 * Math.Max(0, shown - 1);
        double x = 0, tot = _f.Sum();
        if (tot <= 0) tot = 1;
        for (var i = 0; i < 4; i++)
        {
            if (!_has[i]) continue;
            var w = Math.Max(3, _f[i] / tot * free);
            dc.DrawRectangle(Palette.Brush(Colors0[i]), null, new Rect(x, 0, Math.Min(w, W - x), H));
            x += w + 2;
            if (x >= W) break;
        }
        dc.Pop();
    }
}

/// <summary>RamCard's MiniSpark: the game's RAM since it started, as a small area line from zero.</summary>
public sealed class MiniSpark : FrameworkElement
{
    private double[] _v = [];
    public MiniSpark() { Height = 34; Margin = new Thickness(0, 4, 0, 2); }

    public void Set(double[] v)
    {
        if (v.AsSpan().SequenceEqual(_v)) return;
        _v = v; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth;
        if (_v.Length < 2 || W < 4) return;
        var max = _v.Max() * 1.1;
        if (max <= 0) max = 1;
        var n = _v.Length - 1;
        Point P(int k) => new(k / (double)n * W, 34 - _v[k] / max * 32);
        var line = new StreamGeometry(); var area = new StreamGeometry();
        using (var g = line.Open())
        using (var a = area.Open())
        {
            g.BeginFigure(P(0), false, false);
            a.BeginFigure(new Point(0, 34), true, true);
            a.LineTo(P(0), false, false);
            for (var k = 1; k <= n; k++) { g.LineTo(P(k), true, true); a.LineTo(P(k), false, false); }
            a.LineTo(new Point(W, 34), false, false);
        }
        dc.DrawGeometry(Palette.Brush(Palette.Frames, 0.14), null, area);
        dc.DrawGeometry(null, new Pen(Palette.Brush(Palette.Frames), 1.5) { LineJoin = PenLineJoin.Round }, line);
    }
}

/// <summary>
/// CcdMap's twin for any card: groups of bars side by side, each with its title and a figure on the right, in the card's
/// colour. The GPU card shows its last eight seconds of load and of power this way, beside the CPU's cores.
/// </summary>
public sealed class BarGroups : FrameworkElement
{
    public sealed record Group(string Title, string Figure, double[] Values);
    private readonly Color _tone;
    private readonly List<(string Title, string Figure, double[] V, Spring[] S)> _g = [];
    private static readonly Brush BarBack = Palette.Brush(Palette.Hex("#191920"));
    private readonly Dictionary<(string, int), FormattedText> _texts = [];

    public BarGroups(Color tone) { _tone = tone; Height = 56 + 16; }

    /// <summary>Each group's bars as shares 0–1, oldest first; a bar glides to its new height.</summary>
    public void Set(IReadOnlyList<Group> groups)
    {
        if (groups.Count != _g.Count || groups.Where((g, i) => g.Values.Length != _g[i].V.Length).Any())
        {
            _g.Clear();
            foreach (var g in groups)
            {
                var v = new double[g.Values.Length];
                var s = new Spring[v.Length];
                for (var i = 0; i < v.Length; i++)
                {
                    var k = i;
                    s[i] = new Spring(140, 20, 0.0005, x => { if (Math.Abs(x - v[k]) * 32 >= 0.25 || x == 0) { v[k] = x; InvalidateVisual(); } });
                }
                _g.Add((g.Title, g.Figure, v, s));
            }
        }
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            if (_g[gi].Title != g.Title || _g[gi].Figure != g.Figure) { _g[gi] = (g.Title, g.Figure, _g[gi].V, _g[gi].S); InvalidateVisual(); }
            for (var i = 0; i < g.Values.Length; i++) _g[gi].S[i].To(Math.Max(0.02, Math.Clamp(g.Values[i], 0, 1)));
        }
    }

    private FormattedText T(string s, int kind, double dpi)
    {
        if (_texts.TryGetValue((s, kind), out var t)) return t;
        if (_texts.Count > 40) _texts.Clear();
        t = kind == 1
            ? new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(Palette.Sans), 12, Palette.Brush(Palette.Soft), dpi)
            : new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(Palette.Mono), 12, Palette.Brush(Palette.Muted), dpi);
        _texts[(s, kind)] = t;
        return t;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_g.Count == 0) return;
        double W = ActualWidth;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        const double gap = 16, pad = 8;
        var gw = (W - 2 * pad - gap * (_g.Count - 1)) / _g.Count;
        for (var gi = 0; gi < _g.Count; gi++)
        {
            var (title, figure, v, _) = _g[gi];
            var gx = pad + gi * (gw + gap);
            var fig = T(figure, 2, dpi);
            var tt = T(title, 1, dpi);
            tt.MaxTextWidth = Math.Max(10, gw - fig.Width - 8); tt.Trimming = TextTrimming.CharacterEllipsis; tt.MaxLineCount = 1;
            dc.DrawText(tt, new Point(gx, pad));
            dc.DrawText(fig, new Point(gx + gw - fig.Width, pad));
            var cols = Math.Max(1, v.Length);
            var bw = (gw - 3 * (cols - 1)) / cols;
            for (var i = 0; i < v.Length; i++)
            {
                var x = Math.Clamp(v[i], 0, 1);
                var r = new Rect(gx + i * (bw + 3), pad + 24, bw, 32);
                dc.DrawRoundedRectangle(BarBack, null, r, 3, 3);
                var fh = 32 * x;
                var fr = new Rect(r.X, r.Bottom - fh, r.Width, fh);
                var g = new LinearGradientBrush(Palette.A(_tone, 0.45 + x * 0.55), Palette.A(_tone, 0.25), 90);
                if (x > 0.7) dc.DrawRoundedRectangle(new LinearGradientBrush(Palette.A(_tone, 0), Palette.A(_tone, 0.45), 90), null, new Rect(fr.X, fr.Y - 6, fr.Width, 8), 2, 2);
                dc.DrawRoundedRectangle(g, null, fr, 2, 2);
            }
        }
    }
}
