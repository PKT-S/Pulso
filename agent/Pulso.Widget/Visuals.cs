using System.Globalization;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>The dashboard's tokens (web/src/styles.css): colours, one per area, and its two typefaces, embedded.</summary>
public static class Palette
{
    public static readonly Color Frames = Hex("#5b9cff"), Gpu = Hex("#a78bfa"), Cpu = Hex("#3fd5e0"), Ram = Hex("#f07bd8"), Net = Hex("#b8e35a"), Disk = Hex("#ff9b6a");
    public static readonly Color Pos = Hex("#46c99a"), Warn = Hex("#f0b44c"), Neg = Hex("#ff5d7a");
    public static readonly Color Ground = Hex("#0c0c10"), Surface = Hex("#141419"), Surface2 = Hex("#17171d"), Raised = Hex("#1d1d24");
    public static readonly Color Text = Hex("#ffffff"), Soft = Hex("#c2c3ca"), Muted = Hex("#8b8d96"), Grid = Hex("#22222a");
    public static readonly Color Track = Hex("#1f1f27"), TickOff = Hex("#2a2a33"), Rule = Hex("#1d1d24");

    // Declared before the fonts: static fields are set in order, and a font built before this would fall back to Segoe UI.
    private static readonly Uri FontDir = new(System.IO.Path.Combine(AppContext.BaseDirectory, "Fonts") + System.IO.Path.DirectorySeparatorChar);
    // Public Sans and JetBrains Mono, the dashboard's fonts (OFL, from @fontsource), one family per weight, read
    // from the Fonts folder beside the exe (Program Files once installed: only administrators can change them).
    public static readonly FontFamily Sans = Font("Public Sans"), SansMedium = Font("Public Sans Medium"),
        SansSemi = Font("Public Sans SemiBold"), SansXBold = Font("Public Sans ExtraBold");
    public static readonly FontFamily Mono = Font("JetBrains Mono"), MonoMedium = Font("JetBrains Mono Medium");

    private static FontFamily Font(string name) => new(FontDir, $"./#{name}, Segoe UI");

    public static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);
    public static Color A(Color c, double a) => Color.FromArgb((byte)Math.Round(a * 255), c.R, c.G, c.B);
    // One shared frozen brush per colour: handing a control the same brush again is not a change, so nothing redraws.
    private static readonly Dictionary<uint, SolidColorBrush> Brushes0 = [];
    public static SolidColorBrush Brush(Color c, double a = 1)
    {
        var k = A(c, a * c.A / 255.0);
        var key = (uint)(k.A << 24 | k.R << 16 | k.G << 8 | k.B);
        if (!Brushes0.TryGetValue(key, out var b)) { b = new SolidColorBrush(k); b.Freeze(); Brushes0[key] = b; }
        return b;
    }
    public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    // One typeface per family and weight: finding its glyphs again is most of what a new one costs.
    private static readonly Dictionary<(FontFamily, FontWeight), Typeface> Faces = [];
    public static Typeface Face(FontFamily f, FontWeight? w = null)
    {
        var key = (f, w ?? FontWeights.Normal);
        if (!Faces.TryGetValue(key, out var t)) Faces[key] = t = new(f, FontStyles.Normal, key.Item2, FontStretches.Normal);
        return t;
    }
    public static Pen Dashed(Brush b, double width, params double[] dash) => Frozen(new Pen(b, width) { DashStyle = Frozen(new DashStyle(dash, 0)) });
    public static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    public static string Num(double? v, int d) => v is null || !double.IsFinite(v.Value) ? "—" : v.Value.ToString("N" + d, Es);
}

/// <summary>A gradient between two heights of a chart, made again only when they move (the charts redraw ten times a
/// second during a game, mostly at the same scale).</summary>
public sealed class HeightGradient(params (Color Color, double At)[] stops)
{
    /// <summary>What a charted line fades to under it: its colour, then nothing.</summary>
    public static HeightGradient Under(Color c) => new((Palette.A(c, 0.32), 0), (Palette.A(c, 0.08), 0.6), (Palette.A(c, 0), 1));

    private LinearGradientBrush? _brush;
    private double _from, _to;

    public Brush Between(double from, double to)
    {
        if (_brush is not null && Math.Abs(from - _from) < 0.1 && Math.Abs(to - _to) < 0.1) return _brush;
        _from = from; _to = to;
        return _brush = Palette.Frozen(new LinearGradientBrush(new GradientStopCollection(stops.Select(s => new GradientStop(s.Color, s.At))), new Point(0, from), new Point(0, to))
            { MappingMode = BrushMappingMode.Absolute });
    }
}

/// <summary>
/// A card as on the dashboard: dark gradient, a hairline edge lit from the top by the area's colour, a band of light
/// along the top edge, and an optional title with the area's glowing square.
/// </summary>
public sealed class Card : Grid
{
    private readonly Border _back = new(), _blob = new();
    private readonly Rectangle _line = new() { Height = 1, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly Rectangle _dot = new(), _dotGlow = new();
    private readonly TextBlock _title = new(), _meta = new(), _note = new();
    private readonly DockPanel _head = new() { LastChildFill = false };
    private DockPanel _left = null!;
    private readonly Grid _inner = new();
    public readonly Grid Body = new();

    public Card(Color tone, string? title)
    {
        _back.Background = Palette.Frozen(new LinearGradientBrush(Palette.Surface2, Palette.Surface, 90));
        // .card::before: a hairline that is brightest at the top centre, in the area's colour
        var edge = new RadialGradientBrush { Center = new Point(0.5, -0.4), GradientOrigin = new Point(0.5, -0.4), RadiusX = 0.85, RadiusY = 1.25 };
        edge.GradientStops.Add(new GradientStop(Palette.A(tone, 0.8), 0));
        edge.GradientStops.Add(new GradientStop(Palette.A(Colors.White, 0.08), 0.6));
        edge.GradientStops.Add(new GradientStop(Palette.A(Colors.White, 0.025), 1));
        _back.BorderBrush = Palette.Frozen(edge);
        _back.BorderThickness = new Thickness(1);

        // .card-glow: a line of light and a soft pool under it
        var line = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        line.GradientStops.Add(new GradientStop(Palette.A(tone, 0), 0));
        line.GradientStops.Add(new GradientStop(tone, 0.5));
        line.GradientStops.Add(new GradientStop(Palette.A(tone, 0), 1));
        _line.Fill = Palette.Frozen(line); _line.Opacity = 0.8;
        var pool = new RadialGradientBrush { Center = new Point(0.5, 0), GradientOrigin = new Point(0.5, 0), RadiusX = 0.5, RadiusY = 1 };
        pool.GradientStops.Add(new GradientStop(Palette.A(tone, 0.22), 0));
        pool.GradientStops.Add(new GradientStop(Palette.A(tone, 0), 1));
        _blob.Background = Palette.Frozen(pool); _blob.VerticalAlignment = VerticalAlignment.Top; _blob.IsHitTestVisible = false;

        _dot.Fill = Palette.Brush(tone); _dotGlow.Fill = Palette.Brush(tone, 0.28);
        var dot = new Grid { VerticalAlignment = VerticalAlignment.Center };
        dot.Children.Add(_dotGlow); dot.Children.Add(_dot);
        _title.Text = title ?? ""; _title.FontFamily = Palette.Sans; _title.FontWeight = FontWeights.Bold; _title.Foreground = Palette.Brush(Palette.Text);
        _title.VerticalAlignment = VerticalAlignment.Center;
        _meta.FontFamily = Palette.Sans; _meta.Foreground = Palette.Brush(Palette.Muted); _meta.VerticalAlignment = VerticalAlignment.Center;
        _meta.TextTrimming = TextTrimming.CharacterEllipsis;
        // dot, title, and the note filling what is left of the row (trimmed with an ellipsis when it does not fit)
        var left = new DockPanel { LastChildFill = true };
        _note.FontFamily = Palette.Sans; _note.Foreground = Palette.Brush(Palette.Muted); _note.VerticalAlignment = VerticalAlignment.Center;
        _note.TextTrimming = TextTrimming.CharacterEllipsis;
        // cut down to a stub ("· R…") it says nothing: hidden then, and the title's tooltip names the model
        _note.SizeChanged += (_, e) => _note.Opacity = e.NewSize.Width < 70 ? 0 : 1;
        DockPanel.SetDock(dot, Dock.Left); DockPanel.SetDock(_title, Dock.Left);
        left.Children.Add(dot); left.Children.Add(_title); left.Children.Add(_note);
        DockPanel.SetDock(left, Dock.Left); DockPanel.SetDock(_meta, Dock.Right);
        _head.Children.Add(left); _head.Children.Add(_meta);
        _left = left;
        _head.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;

        _inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        SetRow(Body, 1);
        _inner.Children.Add(_head); _inner.Children.Add(Body);

        // The card's own light (gradient, lit edge, glow) never changes: kept as a bitmap, so whatever moves above it
        // (a ripple, a rolling number) does not make it be drawn again on every frame.
        var bg = new Grid { CacheMode = _cache, IsHitTestVisible = false };
        bg.Children.Add(_back); bg.Children.Add(_blob); bg.Children.Add(_line);
        Children.Add(bg); Children.Add(_inner);
    }

    private readonly BitmapCache _cache = new() { SnapsToDevicePixels = false };
    public double CacheScale { set { if (Math.Abs(_cache.RenderAtScale - value) > 0.01) _cache.RenderAtScale = value; } }

    public string Meta { set { if (_meta.Text != value) _meta.Text = value; } }
    /// <summary>Small text beside the title (the model: "· RTX 4080 SUPER").</summary>
    public string Note { set { var t = value ?? ""; if (_note.Text == t) return; _note.Text = t; _title.ToolTip = string.IsNullOrEmpty(value) ? null : value; } }
    public string Title { set => _title.Text = value; }
    /// <summary>Puts a control (a legend, an option switch) on the right of the title, in place of the meta text.</summary>
    public void MetaElement(UIElement e)
    {
        _meta.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(e, Dock.Right);
        if (e is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(12, -4, 0, -4); }
        _head.Children.Add(e);
    }
    public bool MetaMono { set => _meta.FontFamily = value ? Palette.Mono : Palette.Sans; }

    /// <summary>The title opens more (the card's detail page): a chevron after it, both lit under the pointer. Only the
    /// title is a link, so the rest of the card still moves the window and a double click still fills the screen.</summary>
    public void Link(Action open, string tip = "Ver detalle")
    {
        var chev = Icons.Stroke(Geometry.Parse("M6 3 L11 8 L6 13"), Palette.Muted, 10);
        chev.Margin = new Thickness(6, 1, 0, 0);
        DockPanel.SetDock(chev, Dock.Left);
        _left.Children.Insert(_left.Children.IndexOf(_title) + 1, chev);
        var title = _title.Foreground;
        foreach (var e in new FrameworkElement[] { _title, chev })
        {
            e.ToolTip = tip;
            e.MouseEnter += (_, _) => { _title.Foreground = Palette.Brush(Palette.Frames); chev.Stroke = Palette.Brush(Palette.Frames); };
            e.MouseLeave += (_, _) => { _title.Foreground = title; chev.Stroke = Palette.Brush(Palette.Muted); };
            Press.Click(e, open);
        }
    }
    /// <summary>Puts something (the fans) in the header just left of the meta text, which stays.</summary>
    public void HeadExtra(FrameworkElement e, double gap = 12)
    {
        DockPanel.SetDock(e, Dock.Right);
        e.VerticalAlignment = VerticalAlignment.Center; e.Margin = new Thickness(gap, 0, 0, 0);
        // laid out before the title, so it keeps its room and the note beside the title is what gets trimmed
        _head.Children.Insert(0, e);
        // the title block goes last and fills what is left
        _head.Children.Remove(_left);
        _head.Children.Add(_left);
        _head.LastChildFill = true;
    }

    /// <summary>The dashboard's own sizes (.card at the one-screen breakpoints): 16/20 padding, 16px title, 12px meta.</summary>
    public void Web(bool compact)
    {
        _back.CornerRadius = new CornerRadius(12);
        _line.Margin = new Thickness(24, 0, 24, 0);
        _blob.Height = 40;
        _inner.Margin = compact ? new Thickness(16, 14, 16, 14) : new Thickness(20, 16, 20, 16);
        _dot.Width = _dot.Height = 8; _dot.RadiusX = _dot.RadiusY = 2;
        _dotGlow.Width = _dotGlow.Height = 16; _dotGlow.RadiusX = _dotGlow.RadiusY = 6; _dotGlow.Margin = new Thickness(-4);
        _title.FontSize = 16; _title.Margin = new Thickness(10, 0, 0, 0);
        _meta.FontSize = 12; _meta.Margin = new Thickness(12, 0, 0, 0);
        _note.FontSize = 12.5; _note.Margin = new Thickness(10, 1, 0, 0);
        _head.Margin = new Thickness(0, 0, 0, 10);
    }

    public void Scale(double s, double pad)
    {
        _back.CornerRadius = new CornerRadius(12 * s);
        _line.Margin = new Thickness(24 * s, 0, 24 * s, 0);
        _blob.Height = 40 * s;
        _inner.Margin = new Thickness(pad * 1.15, pad, pad * 1.15, pad * 0.9);
        _dot.Width = _dot.Height = 7 * s; _dot.RadiusX = _dot.RadiusY = 2 * s;
        _dotGlow.Width = _dotGlow.Height = 13 * s; _dotGlow.RadiusX = _dotGlow.RadiusY = 5 * s; _dotGlow.Margin = new Thickness(-3 * s);
        _title.FontSize = 13 * s; _title.Margin = new Thickness(8 * s, 0, 0, 0);
        _meta.FontSize = 11 * s; _meta.Margin = new Thickness(8 * s, 0, 0, 0);
        _note.FontSize = 11 * s; _note.Margin = new Thickness(6 * s, 0, 0, 0);
        _head.Margin = new Thickness(0, 0, 0, 6 * s);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        _blob.Margin = new Thickness(0.15 * info.NewSize.Width, 0, 0.15 * info.NewSize.Width, 0);
    }
}

/// <summary>
/// The dashboard's gauge (ui.tsx Gauge): a 270° arc with 28 ticks around it, the value arc in the area's colour
/// fading in from its start and glowing, amber/red past its thresholds, the reading in the middle. Drawn in the same
/// 120-unit box as the SVG and scaled to fit.
/// </summary>
public sealed class Gauge : FrameworkElement
{
    private readonly string _label, _unit;
    private readonly Color _tone;
    private readonly double? _warn, _crit;
    private readonly Spring _arc;
    private readonly Roller _roll;
    private double? _value;
    private double _f; // the arc as drawn, springing toward the reading
    private string _text = "—";

    public double Max { get; set; }
    private string? _labelOverride;
    public string? LabelOverride { get => _labelOverride; set { if (_labelOverride == value) return; _labelOverride = value; InvalidateVisual(); } }
    /// <summary>Thresholds as a share of Max (for RAM, whose Max is only known at run time).</summary>
    public bool RelativeThresholds { get; init; }
    /// <summary>At 80 % of its Max the ring turns red with a halo. Off for readings where high is what you want (a clock
    /// near its top, a GPU working flat out).</summary>
    public bool Alarm { get; init; } = true;
    private bool _calm;
    /// <summary>No amber, red or word however high it reads: what makes the reading bad is missing right now (hard
    /// faults with RAM to spare are only a program reading files).</summary>
    public bool Calm { get => _calm; set { if (_calm == value) return; _calm = value; InvalidateVisual(); } }
    /// <summary>The word in red at that point, when "Muy alta" does not fit the reading (a disk: "Casi lleno").</summary>
    public string? AlarmWord { get; init; }
    private double? _marker;
    /// <summary>A second reading shown as a notch on the ring (the GPU's hot spot on its temperature).</summary>
    public double? Marker { get => _marker; set { if (_marker == value) return; _marker = value; InvalidateVisual(); } }
    private string? _sub;
    /// <summary>A small line under the label ("pico 72").</summary>
    public string? Sub { get => _sub; set { if (_sub == value) return; _sub = value; InvalidateVisual(); } }

    public Gauge(string label, string unit, double max, Color tone, double? warn = null, double? crit = null, int decimals = 0)
    {
        _label = label; _unit = unit; Max = max; _tone = tone; _warn = warn; _crit = crit;
        // As on the dashboard: the arc springs to every reading (stiffness 90, damping 18) and the number rolls to it.
        // Redrawn only when the arc's end moves a visible amount (a quarter of a pixel along it), not on every frame of
        // a spring's long tail.
        _arc = new Spring(90, 18, 0.0005, f =>
        {
            var px = Math.Max(40, Math.Min(ActualWidth, ActualHeight)) * 0.38 * Sweep; // the arc's length on screen
            if (Math.Abs(f - _f) * px < 0.25 && !(f == 0 && _f != 0)) return;
            _f = f; InvalidateVisual();
        });
        _roll = new Roller(decimals, t => { _text = t; InvalidateVisual(); });
    }

    public void Set(double? v)
    {
        var lvl = Level();
        _value = v;
        if (Level() != lvl) InvalidateVisual();
        _roll.Set(v);
        _arc.To(v is null || Max <= 0 ? 0 : Math.Clamp(v.Value / Max, 0, 1));
    }

    private int Level()
    {
        if (_value is not { } v || Calm) return 0;
        if (Alarm && Max > 0 && v >= 0.8 * Max) return 2;
        double? w = _warn, c = _crit;
        if (RelativeThresholds) { w *= Max; c *= Max; }
        return c is { } cc && v >= cc ? 2 : w is { } ww && v >= ww ? 1 : 0;
    }

    // Redrawn on every frame while the arc moves: what does not change between frames is built once.
    private const double Cx = 60, Cy = 60, R = 46, A0 = 135 * Math.PI / 180, Sweep = 270 * Math.PI / 180;
    private static readonly Geometry Track = Arc(1);
    private static readonly Pen TrackPen = Stroke(Palette.Brush(Palette.Track), 8);
    private static readonly Pen TickOff = Stroke(Palette.Brush(Palette.TickOff), 1.5);
    private static readonly Pen MarkerPen = Stroke(Palette.Brush(Palette.Text), 2.2), MarkerGlow = Stroke(Palette.Brush(Palette.Ground, 0.9), 4.6);
    private static readonly Dictionary<Color, (Pen Tick, Pen Glow1, Pen Glow2, Pen Value)> Pens = [];
    private readonly Dictionary<(string, int, double, double), FormattedText> _texts = [];
    private static readonly (Point In, Point Out)[] Ticks = [.. Enumerable.Range(0, 28).Select(i =>
    {
        var a = A0 + Sweep * i / 27;
        return (new Point(Cx + 55 * Math.Cos(a), Cy + 55 * Math.Sin(a)), new Point(Cx + 58 * Math.Cos(a), Cy + 58 * Math.Sin(a)));
    })];
    // the last arc and the last scale: most redraws are for the number alone
    private (double F, Geometry G)? _arcDrawn;
    private MatrixTransform? _box;

    private MatrixTransform Box(double k, double x, double y)
    {
        if (_box is { Matrix: var m } b && m.M11 == k && m.OffsetX == x && m.OffsetY == y) return b;
        return _box = Palette.Frozen(new MatrixTransform(k, 0, 0, k, x, y));
    }

    private static Geometry Arc(double frac)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var a1 = A0 + Sweep * frac;
            ctx.BeginFigure(new Point(Cx + R * Math.Cos(A0), Cy + R * Math.Sin(A0)), false, false);
            ctx.ArcTo(new Point(Cx + R * Math.Cos(a1), Cy + R * Math.Sin(a1)), new Size(R, R), 0, Sweep * frac > Math.PI, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }

    private static readonly Pen AlarmGlow1 = Stroke(Palette.Brush(Palette.Neg, 0.09), 30), AlarmGlow2 = Stroke(Palette.Brush(Palette.Neg, 0.16), 20);
    private static readonly Pen HaloWide = Stroke(Palette.Brush(Palette.Neg, 0.06), 30), HaloNarrow = Stroke(Palette.Brush(Palette.Neg, 0.09), 18);

    private static Pen Stroke(Brush b, double w) => Palette.Frozen(new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    private static (Pen Tick, Pen Glow1, Pen Glow2, Pen Value) PensFor(Color c)
    {
        if (Pens.TryGetValue(c, out var p)) return p;
        var grad = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        grad.GradientStops.Add(new GradientStop(Palette.A(c, 0.35), 0));
        grad.GradientStops.Add(new GradientStop(c, 1));
        // drop-shadow(0 0 6px c88), as two soft wider strokes underneath
        p = (Stroke(Palette.Brush(c), 1.5), Stroke(Palette.Brush(c, 0.07), 18), Stroke(Palette.Brush(c, 0.13), 13), Stroke(Palette.Frozen(grad), 8));
        Pens[c] = p;
        return p;
    }

    private FormattedText Text(string s, int kind, double dpi, FontFamily f, double size, Brush b)
    {
        size = Math.Round(size, 2);
        if (_texts.TryGetValue((s, kind, dpi, size), out var t)) return t;
        if (_texts.Count > 64) _texts.Clear();
        t = new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(f), size, b, dpi);
        if (kind == 2) { t.MaxTextWidth = LabelRoom; t.Trimming = TextTrimming.CharacterEllipsis; t.MaxLineCount = 1; }
        _texts[(s, kind, dpi, size)] = t;
        return t;
    }

    // What fits inside the ring (inner edge at radius 42) at the height of each line, with a little air.
    private const double ValueRoom = 70, LabelRoom = 74;

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        var d = Math.Min(W, H);
        if (d < 24) return;
        var k = d / 120;
        dc.PushTransform(Box(k, (W - d) / 2, (H - d) / 2));

        var level = Level();
        var c = level == 2 ? Palette.Neg : level == 1 ? Palette.Warn : _tone;
        var pens = PensFor(c);
        var f = Math.Clamp(_f, 0, 1);
        var on = _value is not null;

        for (var i = 0; i < Ticks.Length; i++)
            dc.DrawLine(on && (double)i / 27 <= f ? pens.Tick : TickOff, Ticks[i].In, Ticks[i].Out);
        // red: a halo along the horseshoe (not around the whole circle), and a wider glow under the arc
        if (level == 2) { dc.DrawGeometry(null, HaloWide, Track); dc.DrawGeometry(null, HaloNarrow, Track); }
        dc.DrawGeometry(null, TrackPen, Track);
        if (on && f > 0.002)
        {
            if (_arcDrawn is not { } was || was.F != f) _arcDrawn = was = (f, Arc(f));
            var arc = was.G;
            if (level == 2) { dc.DrawGeometry(null, AlarmGlow1, arc); dc.DrawGeometry(null, AlarmGlow2, arc); }
            dc.DrawGeometry(null, pens.Glow1, arc);
            dc.DrawGeometry(null, pens.Glow2, arc);
            dc.DrawGeometry(null, pens.Value, arc);
        }

        // reading: value + unit, label, and "Alta"/"Muy alta"
        // As on the dashboard, the text does not grow with the ring: the reading is 22 px (at most 19 % of the gauge's
        // width), the label 11.5 px, the unit 12 px. In the ring's 120-unit box that is px / k, never more than the
        // share of a small gauge. Then each line is shrunk, if it must, to stay inside the ring.
        var dpi = Math.Round(VisualTreeHelper.GetDpi(this).PixelsPerDip * k, 2);
        double sv = Math.Min(22.5, 22 / k), su = Math.Min(12, 12 / k), sl = Math.Min(11.4, 11.5 / k), sx = Math.Min(11, 11 / k);
        var valueBrush = Palette.Brush(on ? Palette.Text : Palette.Muted);
        var value = Text(_text, 0, dpi, Palette.MonoMedium, sv, valueBrush);
        var unit = Text(_unit, 1, dpi, Palette.SansMedium, su, Palette.Brush(Palette.Muted));
        var gap = 3.6 * sv / 22.5;
        var w = value.Width + gap + unit.Width;
        if (w > ValueRoom)
        {
            var f2 = ValueRoom / w;
            sv *= f2; su *= f2; gap *= f2;
            value = Text(_text, 0, dpi, Palette.MonoMedium, sv, valueBrush);
            unit = Text(_unit, 1, dpi, Palette.SansMedium, su, Palette.Brush(Palette.Muted));
            w = value.Width + gap + unit.Width;
        }
        var labelText = LabelOverride ?? _label;
        // measured untrimmed (kind 6), then drawn (kind 2, an ellipsis only if even the smallest size is too wide)
        var full = Text(labelText, 6, dpi, Palette.Sans, sl, Palette.Brush(Palette.Muted)).WidthIncludingTrailingWhitespace;
        if (full > LabelRoom) sl = Math.Max(8.5, sl * LabelRoom / full);
        var label = Text(labelText, 2, dpi, Palette.Sans, sl, Palette.Brush(Palette.Muted));
        double lineV = 26 * sv / 22.5, lineL = 15 * sl / 11.4, lineX = 14 * sx / 11;
        var top = Cy + 3 - (lineV + 2 + lineL + lineX) / 2.0;
        dc.DrawText(value, new Point(Cx - w / 2, top));
        dc.DrawText(unit, new Point(Cx - w / 2 + value.Width + gap, top + value.Baseline - unit.Baseline));
        dc.DrawText(label, new Point(Cx - Math.Min(label.Width, LabelRoom) / 2, top + lineV + 2));
        if (_sub is not null)
        {
            // the small line under the label ("pico 72"), shrunk if it must to stay inside the ring
            var sw = Text(_sub, 7, dpi, Palette.Sans, sx, Palette.Brush(Palette.Muted)).WidthIncludingTrailingWhitespace;
            var ss = sw > LabelRoom ? Math.Max(8, sx * LabelRoom / sw) : sx;
            var sub = Text(_sub, 3, dpi, Palette.Sans, ss, Palette.Brush(Palette.Muted));
            dc.DrawText(sub, new Point(Cx - sub.Width / 2, top + lineV + 2 + lineL));
        }
        if (level > 0)
        {
            // "Alta" / "Muy alta" in the warning colour, below the open mouth of the horseshoe, well clear of the ring
            var word = level == 2 ? AlarmWord ?? "Muy alta" : "Alta";
            var lvl = Text(word, 3 + level, dpi, Palette.SansSemi, Math.Min(11.5, 11.5 / k), Palette.Brush(c));
            dc.DrawText(lvl, new Point(Cx - lvl.Width / 2, 114 - lvl.Height / 2));
        }
        // the second reading: a bright notch across the ring at its value
        if (_marker is { } m && Max > 0)
        {
            var a = A0 + Sweep * Math.Clamp(m / Max, 0, 1);
            var (cs, sn) = (Math.Cos(a), Math.Sin(a));
            dc.DrawLine(MarkerGlow, new Point(Cx + (R - 6.5) * cs, Cy + (R - 6.5) * sn), new Point(Cx + (R + 6.5) * cs, Cy + (R + 6.5) * sn));
            dc.DrawLine(MarkerPen, new Point(Cx + (R - 6) * cs, Cy + (R - 6) * sn), new Point(Cx + (R + 6) * cs, Cy + (R + 6) * sn));
        }
        dc.Pop();
    }
}

/// <summary>
/// The last 10 s of frametimes, drawn like the dashboard's live chart: the line turns red as it nears the stutter
/// line, a fading fill under it, a red point on every stutter and a live dot at the head. Bucketed by time keeping
/// each bucket's slowest frame, so no stutter is lost.
/// </summary>
public sealed class FrameChart : FrameworkElement
{
    private const double Window = 10, Stutter = 25;
    private readonly List<(double T, double Ms)> _frames = [];
    private int _pid;
    private double _top = 12;
    public string? EmptyText { get; set; }
    private double _scale = 1;
    public double Scale
    {
        get => _scale;
        set
        {
            _scale = value;
            var m = Math.Min(value, 1.4);
            _ripple.Scale = m;
            _stutterRing = Palette.Frozen(new Pen(Palette.Brush(Palette.Neg, 0.35), 3 * m));
            _line = null;
            _labels.Clear();
        }
    }

    private string? _drawnEmpty;
    private readonly HeadRipple _ripple;

    // Redrawn ten times a second during a game: what does not change between two drawings is kept.
    private static readonly Pen GridPen = Palette.Dashed(Palette.Brush(Palette.Grid), 1, 2, 4), StutterLine = Palette.Dashed(Palette.Brush(Palette.Neg, 0.45), 1, 3, 3);
    private static readonly Pen HeadEdge = Palette.Frozen(new Pen(Palette.Brush(Palette.Ground), 1.5));
    private static readonly double[] Steps = [2, 5, 10, 20, 25, 50, 100, 200, 500];
    private readonly HeightGradient _fill = HeightGradient.Under(Palette.Frames), _hot = new((Palette.Frames, 0), (Palette.Neg, 1));
    private readonly Dictionary<(string, FontFamily, double, double), FormattedText> _labels = [];
    private Pen _stutterRing = Palette.Frozen(new Pen(Palette.Brush(Palette.Neg, 0.35), 3));
    private Pen? _line;
    private double[] _buckets = [];

    public FrameChart()
    {
        _ripple = new HeadRipple(this);
        AddVisualChild(_ripple.Ring);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _ripple.Ring;
    protected override Size ArrangeOverride(Size size) { _ripple.Ring.Arrange(new Rect(0, 0, _ripple.Ring.Width, _ripple.Ring.Height)); return size; }
    protected override Size MeasureOverride(Size available) { _ripple.Ring.Measure(available); return base.MeasureOverride(available); }

    private FormattedText Label(string s, FontFamily f, double size, double dpi)
    {
        if (_labels.TryGetValue((s, f, size, dpi), out var t)) return t;
        if (_labels.Count > 40) _labels.Clear();
        return _labels[(s, f, size, dpi)] = new FormattedText(s, Palette.Es, FlowDirection.LeftToRight, Palette.Face(f), size, Palette.Brush(Palette.Muted), dpi);
    }

    /// <summary>The line's pen, kept while its brush is the same one.</summary>
    private Pen LinePen(Brush b, double width) =>
        _line is not null && ReferenceEquals(_line.Brush, b) ? _line : _line = Palette.Frozen(new Pen(b, width) { LineJoin = PenLineJoin.Round });

    public void Push(int pid, List<(double T, double Ms)> frames)
    {
        if (frames.Count == 0 && _frames.Count == 0 && pid == _pid && _drawnEmpty == EmptyText) return;
        _drawnEmpty = frames.Count == 0 && _frames.Count == 0 ? EmptyText : null;
        if (pid != _pid) { _frames.Clear(); _pid = pid; }
        if (frames.Count > 0 && _frames.Count > 0 && frames[0].T < _frames[^1].T - 1) _frames.Clear(); // new session clock
        _frames.AddRange(frames);
        if (_frames.Count > 0)
        {
            var cut = _frames[^1].T - Window;
            var drop = 0;
            while (drop < _frames.Count && _frames[drop].T < cut) drop++;
            if (drop > 0) _frames.RemoveRange(0, drop);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, s = Scale;
        if (w < 20 || h < 16) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // hit-testable, so the window can be dragged by it

        if (_frames.Count < 2)
        {
            for (var i = 1; i <= 2; i++) dc.DrawLine(GridPen, new Point(0, h * i / 3), new Point(w, h * i / 3));
            _ripple.Hide();
            if (EmptyText is { } t)
            {
                var ft = Label(t, Palette.Sans, Math.Max(10, Math.Min(12.5 * s, h / 4)), dpi);
                if (ft.Width < w - 12) dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            }
            return;
        }

        var n = Math.Max(30, (int)(w / (3 * s)));
        if (_buckets.Length != n) _buckets = new double[n]; else Array.Clear(_buckets);
        var buckets = _buckets;
        var t1 = _frames[^1].T; var t0 = t1 - Window;
        foreach (var (t, ms) in _frames)
        {
            var k = Math.Clamp((int)((t - t0) / Window * n), 0, n - 1);
            if (ms > buckets[k]) buckets[k] = ms;
        }
        // The scale eases toward its new top, so one stutter zooms out smoothly instead of jumping.
        var target = Math.Max(10, buckets.Max() * 1.12);
        _top = target > _top ? _top + (target - _top) * 0.6 : _top + (target - _top) * 0.1;

        // y axis: dashed lines with their value in mono, like the dashboard's chart
        var axisFont = Math.Max(9, 10.5 * s);
        double padTop = 8 * s, padBottom = 2;
        var gutter = Label("00", Palette.Mono, axisFont, dpi).Width + 8 * s;
        double x0 = gutter, pw = w - gutter - 6 * s, ph = h - padTop - padBottom;
        double Y(double v) => padTop + ph - Math.Min(v, _top) / _top * ph;
        double X(int k) => x0 + (double)k / (n - 1) * pw;

        var step = Steps.First(st => _top / st <= 3.5);
        for (var v = step; v < _top; v += step)
        {
            dc.DrawLine(GridPen, new Point(x0, Y(v)), new Point(w, Y(v)));
            var lab = Label(v.ToString("0", Palette.Es), Palette.Mono, axisFont, dpi);
            dc.DrawText(lab, new Point(gutter - 7 * s - lab.Width, Y(v) - lab.Height / 2));
        }
        if (_top > Stutter) dc.DrawLine(StutterLine, new Point(x0, Y(Stutter)), new Point(w, Y(Stutter)));

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        Point last = default;
        double lastMs = 0;
        using (var g = line.Open())
        using (var a = area.Open())
        {
            var started = false;
            for (var k = 0; k < n; k++)
            {
                if (buckets[k] <= 0) continue;
                var p = new Point(X(k), Y(buckets[k]));
                if (!started) { g.BeginFigure(p, false, false); a.BeginFigure(new Point(p.X, padTop + ph), true, true); a.LineTo(p, false, false); started = true; }
                else { g.LineTo(p, true, true); a.LineTo(p, false, false); }
                last = p; lastMs = buckets[k];
            }
            if (started) a.LineTo(new Point(last.X, padTop + ph), false, false);
        }
        line.Freeze(); area.Freeze();

        var c = Palette.Frames;
        dc.DrawGeometry(_fill.Between(padTop, padTop + ph), null, area);

        // stroke: the area's colour, turning red between 72 % of the stutter line and the line itself
        var strokeBrush = _top > Stutter * 0.72 ? _hot.Between(Y(Stutter * 0.72), Y(Stutter)) : Palette.Brush(c);
        var m = Math.Min(s, 1.4);
        dc.DrawGeometry(null, LinePen(strokeBrush, 2 * m), line);

        for (var k = 0; k < n; k++)
            if (buckets[k] >= Stutter)
                dc.DrawEllipse(Palette.Brush(Palette.Neg), _stutterRing, new Point(X(k), Y(buckets[k])), 3.5 * m, 3.5 * m);
        // live head, red when the newest frame is a stutter, with its ripple
        var hc = lastMs >= Stutter ? Palette.Neg : c;
        dc.DrawEllipse(Palette.Brush(hc, 0.22), null, last, 8 * m, 8 * m);
        dc.DrawEllipse(Palette.Brush(hc), HeadEdge, last, 3.5 * m, 3.5 * m);
        _ripple.At(last, hc);
    }
}

/// <summary>The brand mark: a rounded tile with an ECG trace that keeps drawing itself (icons.tsx Mark, .mark-trace).</summary>
public sealed class MarkView : Viewbox
{
    private static readonly Geometry Trace = Palette.Frozen(Geometry.Parse("M5 19h6l3-9 4 14 3-8h6"));
    private static readonly Brush TraceBrush = Palette.Frozen(new LinearGradientBrush(Palette.Frames, Palette.Gpu, new Point(0, 0), new Point(1, 1)));

    public MarkView()
    {
        var canvas = new Canvas { Width = 32, Height = 32 };
        canvas.Children.Add(new Rectangle { Width = 32, Height = 32, RadiusX = 9, RadiusY = 9, Fill = Palette.Brush(Palette.Hex("#15151b")), Stroke = Palette.Brush(Palette.Hex("#2a2a34")), StrokeThickness = 1 });
        canvas.Children.Add(Line(Palette.Brush(Palette.Hex("#2a3550")), 2.6));
        // drop-shadow(0 0 3px #5b9cff) as a soft wider copy of the moving trace
        var glow = Line(Palette.Brush(Palette.Frames, 0.35), 5.5);
        var trace = Line(TraceBrush, 2.6);
        canvas.Children.Add(glow); canvas.Children.Add(trace);
        Motion.WhileSeen(this, () => { Animate(glow); Animate(trace); });
        Child = canvas;
        Stretch = Stretch.Uniform;
    }

    private static Path Line(Brush b, double w) => new()
    {
        Data = Trace, Stroke = b, StrokeThickness = w, Fill = null,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
    };

    /// <summary>stroke-dasharray 18 86, offset 104 → 0 every 2.4 s (WPF dashes are in units of the stroke width). Unseen
    /// it stops, and without animations the whole trace is drawn, still.</summary>
    private void Animate(Path p)
    {
        if (!IsVisible || Motion.Still)
        {
            p.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            p.StrokeDashArray = null;
            return;
        }
        var w = p.StrokeThickness;
        p.StrokeDashArray = [18 / w, 86 / w];
        p.StrokeDashCap = PenLineCap.Round;
        var a = Motion.Rate(new DoubleAnimation(104 / w, 0, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever });
        p.BeginAnimation(Shape.StrokeDashOffsetProperty, a);
    }
}

/// <summary>The dashboard's status pill (.status + .beacon): a dot with a ring that ripples outward, the word in caps.</summary>
public sealed class StatusPill : Border
{
    private readonly Ellipse _dot = new(), _ring = new();
    private readonly TextBlock _text = new();
    private readonly Storyboard _ripple = new() { RepeatBehavior = RepeatBehavior.Forever };
    private string? _shown;

    public StatusPill()
    {
        _ring.RenderTransform = new ScaleTransform(1, 1); _ring.RenderTransformOrigin = new Point(0.5, 0.5); _ring.Fill = null;
        var beacon = new Grid { VerticalAlignment = VerticalAlignment.Center };
        beacon.Children.Add(_dot); beacon.Children.Add(_ring);
        _text.FontFamily = Palette.SansSemi; _text.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(beacon); row.Children.Add(_text);
        Child = row;
        BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;

        var ease = Motion.Spring;
        var sx = new DoubleAnimation(1, 3.2, TimeSpan.FromSeconds(1.6)) { EasingFunction = ease };
        var sy = new DoubleAnimation(1, 3.2, TimeSpan.FromSeconds(1.6)) { EasingFunction = ease };
        // The ring fades by its stroke colour, not by Opacity: an opacity animation makes the software renderer draw
        // through a temporary layer on every frame.
        _ring.Stroke = _ringBrush;
        var fade = new ColorAnimation { Duration = TimeSpan.FromSeconds(1.6), EasingFunction = ease };
        _fade = fade;
        Storyboard.SetTarget(sx, _ring); Storyboard.SetTargetProperty(sx, new PropertyPath("RenderTransform.ScaleX"));
        Storyboard.SetTarget(sy, _ring); Storyboard.SetTargetProperty(sy, new PropertyPath("RenderTransform.ScaleY"));
        Storyboard.SetTarget(fade, _ring); Storyboard.SetTargetProperty(fade, new PropertyPath("Stroke.Color"));
        _ripple.Children.Add(sx); _ripple.Children.Add(sy); _ripple.Children.Add(fade);
        Motion.WhileSeen(this, Restart);
    }

    private bool _rippling, _running; // asked for, and running (only while seen and things may move)

    private void Restart()
    {
        if (_running) _ripple.Remove(); // not Stop, which leaves its clocks on the ring
        _running = _rippling && IsVisible && !Motion.Still;
        if (_running) Motion.Rate(_ripple).Begin();
    }

    private readonly SolidColorBrush _ringBrush = new(Colors.Transparent);
    private readonly ColorAnimation _fade;

    /// <summary>Shows the verdict with its beacon rippling; <paramref name="ripple"/> false leaves a still dot (paused).</summary>
    public FontFamily TextFont { set => _text.FontFamily = value; }

    public void Show(string? text, Color c, bool ripple = true)
    {
        Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        ripple &= text is not null;
        if (ripple != _rippling)
        {
            _rippling = ripple;
            Restart();
        }
        if (text is null || text == _shown) { _shown = text; return; }
        _text.Text = text.ToUpper(Palette.Es); _text.Foreground = Palette.Brush(c);
        _dot.Fill = Palette.Brush(c);
        _fade.From = Palette.A(c, 0.9); _fade.To = Palette.A(c, 0);
        if (_running) Restart(); // pick up the new colour
        Background = Palette.Brush(c, 0.12); BorderBrush = Palette.Brush(c, 0.30);
        _shown = text;
    }

    public void Scale(double s)
    {
        CornerRadius = new CornerRadius(13 * s);
        Height = 26 * s; Padding = new Thickness(10 * s, 0, 11 * s, 0);
        _dot.Width = _dot.Height = _ring.Width = _ring.Height = 7 * s; _ring.StrokeThickness = 1.4 * s;
        _text.FontSize = 11 * s; _text.Margin = new Thickness(9 * s, 0, 0, 0);
    }
}

/// <summary>One figure beside the FPS (Live.tsx Fig): label, value in mono with its unit, and an optional bar for its
/// share of the average FPS.</summary>
public sealed class Fig : StackPanel
{
    private readonly TextBlock _label = new(), _value = new();
    private readonly System.Windows.Documents.Run _num = new(), _unit = new();
    private readonly Grid _bar = new();
    private readonly Rectangle _track = new(), _fill = new();
    private readonly ScaleTransform _fillScale = new(0, 1);
    private readonly Roller _roll;
    private readonly Spring _bar1;

    public Fig(string label, string unit, bool ratio, int decimals = 0)
    {
        _roll = new Roller(decimals, t => _num.Text = t);
        _bar1 = new Spring(120, 20, 0.001, r => { if (Math.Abs(r - _fillScale.ScaleX) * _bar.ActualWidth >= 0.25 || r == 0) _fillScale.ScaleX = r; });
        _label.Text = label; _label.FontFamily = Palette.Sans; _label.Foreground = Palette.Brush(Palette.Muted);
        _label.TextTrimming = TextTrimming.CharacterEllipsis;
        _num.FontFamily = Palette.MonoMedium; _num.Foreground = Palette.Brush(Palette.Text); _num.Text = "—";
        _unit.Text = " " + unit; _unit.FontFamily = Palette.SansMedium; _unit.Foreground = Palette.Brush(Palette.Muted);
        _value.Inlines.Add(_num); _value.Inlines.Add(_unit);
        _fill.RenderTransform = _fillScale; _fill.Fill = Palette.Brush(Palette.Frames);
        _track.Fill = Palette.Brush(Palette.Raised);
        _bar.Children.Add(_track); _bar.Children.Add(_fill);
        _bar.HorizontalAlignment = HorizontalAlignment.Left;
        _bar.Visibility = ratio ? Visibility.Visible : Visibility.Hidden;
        Children.Add(_label); Children.Add(_value); Children.Add(_bar);
    }

    public string Label { get => _label.Text; set { if (_label.Text != value) _label.Text = value; } }

    public void Set(double? v, double? ratio = null)
    {
        _roll.Set(v);
        _num.Foreground = Palette.Brush(v is null ? Palette.Muted : Palette.Text);
        var r = Math.Clamp(ratio ?? 0, 0, 1);
        _fill.Fill = Palette.Brush(r < 0.5 ? Palette.Warn : Palette.Frames);
        _bar1.To(r);
    }

    /// <summary>Live.tsx Fig's own sizes: a 13px label, the value at 22px (16px when small), the bar 72 × 3.</summary>
    public void Web(bool small)
    {
        _label.FontSize = 13;
        _num.FontSize = small ? 16 : 22; _unit.FontSize = small ? 8 : 11;
        _value.LineHeight = 30; _value.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _bar.Width = 72; _bar.Height = 3; _bar.Margin = new Thickness(0, 4, 0, 0);
        _track.RadiusX = _track.RadiusY = _fill.RadiusX = _fill.RadiusY = 1.5;
        if (_bar.Visibility != Visibility.Visible) _bar.Visibility = Visibility.Collapsed;
    }

    public void Scale(double s)
    {
        _label.FontSize = 12 * s;
        _num.FontSize = 20 * s; _unit.FontSize = 10.5 * s;
        _value.LineHeight = 27 * s; _value.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _bar.Width = 64 * s; _bar.Height = Math.Max(2, 3 * s); _bar.Margin = new Thickness(0, 3 * s, 0, 0);
        _track.RadiusX = _track.RadiusY = _fill.RadiusX = _fill.RadiusY = 1.5 * s;
    }
}
