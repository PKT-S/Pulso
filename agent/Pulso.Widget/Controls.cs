using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>Pointer helpers for the pages: a click that does not start a window drag, and a hover tint.</summary>
public static class Press
{
    /// <summary>Calls <paramref name="click"/> on a click (press and release over the element). The press is kept from
    /// the window, so clicking never moves it.</summary>
    public static T Click<T>(T e, Action click) where T : UIElement
    {
        if (e is FrameworkElement fe) fe.Cursor = Cursors.Hand;
        if (e is Panel { Background: null } p) p.Background = Brushes.Transparent;
        if (e is Border { Background: null } b) b.Background = Brushes.Transparent;
        e.MouseLeftButtonDown += (_, a) => { e.CaptureMouse(); a.Handled = true; };
        e.MouseLeftButtonUp += (_, a) =>
        {
            if (!e.IsMouseCaptured) return;
            e.ReleaseMouseCapture();
            a.Handled = true;
            if (e.IsMouseOver) click();
        };
        return e;
    }

    /// <summary>Fades <paramref name="layer"/> in while the pointer is over <paramref name="e"/>.</summary>
    public static void Hover(UIElement e, UIElement layer, double on = 1)
    {
        layer.Opacity = 0;
        var s = new Spring(300, 30, 0.002, v => layer.Opacity = v);
        e.MouseEnter += (_, _) => s.To(on);
        e.MouseLeave += (_, _) => s.To(0);
    }
}

/// <summary>A number that counts up to its value when it appears (CountUp in ui.tsx), in any format.</summary>
public sealed class Counter : IMover
{
    private readonly Func<double, string> _fmt;
    private readonly Action<string> _show;
    private double _from, _to, _cur, _t = 1;
    private const double Duration = 0.9;

    public Counter(Func<double, string> fmt, Action<string> show) { _fmt = fmt; _show = show; }

    public void Set(double? v, bool fromZero = true)
    {
        if (v is not { } x || !double.IsFinite(x)) { _t = 1; _show("—"); return; }
        _from = fromZero ? 0 : _cur; _to = x; _t = 0;
        _show(_fmt(_from));
        Motion.Start(this);
    }

    public bool Step(double dt)
    {
        _t = Math.Min(1, _t + dt / Duration);
        _cur = _from + (_to - _from) * Motion.SpringAt(_t);
        _show(_t >= 1 ? _fmt(_to) : _fmt(_cur));
        return _t < 1;
    }
}

/// <summary>Text options on a pill that glides to the chosen one (Segmented in ui.tsx).</summary>
public sealed class Seg<T> : Border where T : notnull
{
    private readonly List<(T Value, Border Box, TextBlock Text)> _opts = [];
    private readonly Border _pill = new() { HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
    private readonly TranslateTransform _move = new();
    private readonly Spring _x, _w;
    private bool _placed;
    public T Value { get; private set; }
    public event Action<T>? Changed;

    public Seg(IEnumerable<(T Value, string Label)> options, T value)
    {
        Value = value;
        Ui.Pill(this); Padding = new Thickness(3);
        Background = Palette.Brush(Palette.Surface); BorderBrush = Palette.Brush(Palette.Hex("#23232b")); BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Center;
        var pillBg = new LinearGradientBrush(Palette.Hex("#325689"), Palette.Hex("#4b3e70"), 45);
        _pill.Background = Palette.Frozen(pillBg);
        _pill.BorderBrush = Palette.Brush(Palette.Frames, 0.45); _pill.BorderThickness = new Thickness(1);
        Ui.Pill(_pill);
        _pill.RenderTransform = _move;
        _x = new Spring(480, 36, 0.05, v => _move.X = v);
        _w = new Spring(480, 36, 0.05, v => _pill.Width = Math.Max(0, v));

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (v, label) in options)
        {
            var tb = new TextBlock { Text = label, FontSize = 13, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Muted) };
            var box = new Border { Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 2, 0), Child = tb };
            Ui.Pill(box);
            var val = v;
            Press.Click(box, () => Pick(val, true));
            box.MouseEnter += (_, _) => { if (!Equals(Value, val)) tb.Foreground = Palette.Brush(Palette.Soft); };
            box.MouseLeave += (_, _) => { if (!Equals(Value, val)) tb.Foreground = Palette.Brush(Palette.Muted); };
            _opts.Add((v, box, tb));
            row.Children.Add(box);
        }
        var g = new Grid();
        g.Children.Add(_pill); g.Children.Add(row);
        Child = g;
        LayoutUpdated += (_, _) => { if (!_placed && ActualWidth > 0) { _placed = true; Place(false); } };
        Paint();
    }

    public void Pick(T v, bool raise)
    {
        if (Equals(v, Value)) return;
        Value = v; Paint(); Place(true);
        if (raise) Changed?.Invoke(v);
    }

    private void Paint()
    {
        foreach (var o in _opts) o.Text.Foreground = Palette.Brush(Equals(o.Value, Value) ? Palette.Text : Palette.Muted);
    }

    private void Place(bool animate)
    {
        var o = _opts.FirstOrDefault(o => Equals(o.Value, Value));
        if (o.Box is null || o.Box.ActualWidth <= 0) return;
        var x = o.Box.TranslatePoint(new Point(0, 0), (UIElement)o.Box.Parent).X;
        if (animate) { _x.To(x); _w.To(o.Box.ActualWidth); } else { _x.Jump(x); _w.Jump(o.Box.ActualWidth); }
        _pill.Height = o.Box.ActualHeight;
    }
}

/// <summary>An on/off switch: a lit blue-to-violet track with the knob on the right when on, a dark one when off; the
/// knob glides on a spring.</summary>
public sealed class Toggle : Border
{
    private readonly Border _knob = new() { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
    private readonly TranslateTransform _x = new();
    private readonly Spring _s;
    private static readonly Brush OnTrack = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#4f8ff7"), Palette.Hex("#8b7bf5"), 45));
    public bool On { get; private set; }
    public event Action<bool>? Changed;

    public Toggle(bool on)
    {
        Width = 40; Height = 22; CornerRadius = new CornerRadius(11); BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center; HorizontalAlignment = HorizontalAlignment.Right;
        _knob.RenderTransform = _x;
        Child = _knob;
        _s = new Spring(520, 34, 0.05, v => _x.X = v);
        Set(on, false, false);
        Press.Click(this, () => Set(!On, true));
    }

    public void Set(bool on, bool raise, bool animate = true)
    {
        On = on;
        Background = on ? OnTrack : Palette.Brush(Palette.Hex("#26262f"));
        BorderBrush = on ? Brushes.Transparent : Palette.Brush(Palette.Hex("#34343d"));
        _knob.Background = Palette.Brush(on ? Palette.Text : Palette.Muted);
        if (animate) _s.To(on ? 18 : 0); else _s.Jump(on ? 18 : 0);
        if (raise) Changed?.Invoke(on);
    }
}

/// <summary>The dashboard's pill button (.btn / .btn-primary).</summary>
public sealed class Btn : Border
{
    private static readonly Color Control = Palette.Hex("#34343d"), HoverEdge = Palette.Hex("#4b72b1");
    private readonly ScaleTransform _press = new(1, 1);
    public readonly TextBlock Text = new() { FontSize = 13, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center };

    public Btn(string text, Action click, bool primary = false, UIElement? icon = null, double height = 34)
    {
        Height = height; CornerRadius = new CornerRadius(height / 2); Padding = new Thickness(icon is not null && text == "" ? 0 : 14, 0, 14, 0);
        if (text == "" && icon is not null) { Width = height; Padding = new Thickness(0); }
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Center;
        BorderThickness = new Thickness(1);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (icon is FrameworkElement ic) { ic.Margin = new Thickness(0, 0, text == "" ? 0 : 8, 0); row.Children.Add(ic); }
        Text.Text = text;
        if (text != "") row.Children.Add(Text);
        Child = row;
        RenderTransformOrigin = new Point(0.5, 0.5); RenderTransform = _press;
        var press = new Spring(500, 30, 0.002, v => _press.ScaleX = _press.ScaleY = v);
        press.Jump(1);
        if (primary)
        {
            Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#4f8ff7"), Palette.Hex("#8b7bf5"), 45));
            BorderBrush = Brushes.Transparent;
            var hover = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#64a0ff"), Palette.Hex("#9d8cff"), 45));
            var normal = Background;
            MouseEnter += (_, _) => Background = hover;
            MouseLeave += (_, _) => Background = normal;
        }
        else
        {
            Background = Palette.Brush(Palette.Surface); BorderBrush = Palette.Brush(Control);
            MouseEnter += (_, _) => { BorderBrush = Palette.Brush(HoverEdge); Background = Palette.Brush(Palette.Hex("#1a1a22")); };
            MouseLeave += (_, _) => { BorderBrush = Palette.Brush(Control); Background = Palette.Brush(Palette.Surface); };
        }
        PreviewMouseLeftButtonDown += (_, _) => press.To(0.95);
        PreviewMouseLeftButtonUp += (_, _) => press.To(1);
        MouseLeave += (_, _) => press.To(1);
        Press.Click(this, click);
    }
}

/// <summary>Icons drawn as geometry (the dashboard's icons.tsx shapes).</summary>
public static class Icons
{
    public static readonly Geometry Back = Geometry.Parse("M10 3 L5 8 L10 13");
    public static readonly Geometry Play = Geometry.Parse("M4 2 L14 8 L4 14 Z");
    public static readonly Geometry Pause = Geometry.Parse("M3 2 H7 V14 H3 Z M9 2 H13 V14 H9 Z");
    public static readonly Geometry Compare = Geometry.Parse("M2 4 H11 L8 1 M14 12 H5 L8 15");
    public static readonly Geometry Close = Geometry.Parse("M3 3 L13 13 M13 3 L3 13");
    public static readonly Geometry Export = Geometry.Parse("M8 2 V10 M4.5 6.5 L8 10 L11.5 6.5 M2.5 12 V14 H13.5 V12");
    public static readonly Geometry Image = Geometry.Parse("M2 3 H14 V13 H2 Z M2 11 L6 7 L9 10 L11 8 L14 11");

    /// <summary>An icon drawn as a stroke (lines), as the dashboard's are.</summary>
    public static Path Fill(Geometry g, Color c, double size = 14) => new()
    {
        Data = g, Fill = Palette.Brush(c), Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Path Stroke(Geometry g, Color c, double size = 14) => new()
    {
        Data = g, Stroke = Palette.Brush(c), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };
}

/// <summary>A game's initials on a tile of its colour (.mono-chip).</summary>
public sealed class GameChip : Border
{
    public GameChip(GameInfo g, double size = 24)
    {
        Width = Height = size; CornerRadius = new CornerRadius(size / 4);
        Background = Palette.Brush(g.Color, 0.16); BorderBrush = Palette.Brush(g.Color, 0.30); BorderThickness = new Thickness(1);
        VerticalAlignment = VerticalAlignment.Center;
        Child = new TextBlock
        {
            Text = g.Short, FontSize = size * 0.44, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(g.Color),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        // the game's own icon in place of its initials, once it has loaded
        if (g.HasIcon) _ = ShowIcon(g, size);
    }

    private async Task ShowIcon(GameInfo g, double size)
    {
        if (await History.Icon(g) is not { } icon) return;
        var brush = new ImageBrush(icon) { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        Background = Brushes.Transparent; BorderBrush = null; BorderThickness = new Thickness(0);
        Child = new Border { CornerRadius = new CornerRadius(size / 5), Background = brush };
    }
}

/// <summary>A KPI tile (.kpi): lit by its colour along the top edge, a small glowing square before the label.</summary>
public sealed class Kpi : Grid
{
    public readonly TextBlock Value = new() { FontSize = 26, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    public readonly TextBlock Delta = new() { FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    public readonly StackPanel Body = new() { Margin = new Thickness(20, 16, 20, 16) };
    private readonly Counter _count;

    public Kpi(string label, Color tone, Func<double, string> fmt)
    {
        _count = new Counter(fmt, t => Value.Text = t);
        Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = Palette.Frozen(new LinearGradientBrush(Palette.Surface2, Palette.Surface, 90)) });
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        edge.GradientStops.Add(new GradientStop(Palette.A(tone, 0.45), 0));
        edge.GradientStops.Add(new GradientStop(Palette.A(Colors.White, 0.03), 0.6));
        Children.Add(new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = Palette.Frozen(edge), IsHitTestVisible = false });
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new Grid { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.Children.Add(new Rectangle { Width = 14, Height = 14, Margin = new Thickness(-4), RadiusX = 5, RadiusY = 5, Fill = Palette.Brush(tone, 0.25) });
        dot.Children.Add(new Rectangle { RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(tone) });
        head.Children.Add(dot);
        head.Children.Add(Ui.Text(13, Palette.Muted, null, label));
        // the figure shrinks to fit a narrow tile instead of being cut ("2 h 46…")
        Body.Children.Add(head);
        Body.Children.Add(new Viewbox { Child = Value, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Height = 38, Margin = new Thickness(0, 4, 0, 0) });
        Body.Children.Add(Delta);
        Value.Margin = new Thickness(0);
        Children.Add(Body);
        Delta.Visibility = Visibility.Collapsed;
    }

    /// <summary>Shows the value: counting up from zero, or with <paramref name="roll"/> rolling on from what it shows.</summary>
    public void Set(double? v, bool roll = false) => _count.Set(v, !roll);
    public string DeltaText { set { Delta.Text = value; Delta.Visibility = value == "" ? Visibility.Collapsed : Visibility.Visible; } }
}

/// <summary>
/// Tooltips of the pages' charts: one floating box over the page (scaled with it), placed beside the pointer and kept
/// inside the window.
/// </summary>
public sealed class TipLayer : Canvas
{
    public static TipLayer? Current { get; set; }
    private readonly Border _box = new()
    {
        CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), BorderThickness = new Thickness(1),
        Background = Palette.Brush(Palette.Hex("#1d1d24"), 0.97), BorderBrush = Palette.Brush(Palette.Hex("#2e2e38")), Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _text = new() { FontSize = 12, LineHeight = 18, Foreground = Palette.Brush(Palette.Soft), FontFamily = Palette.Sans };

    public TipLayer()
    {
        IsHitTestVisible = false;
        _box.Child = _text;
        Children.Add(_box);
    }

    /// <summary>Shows lines of text next to <paramref name="at"/> (in <paramref name="src"/>'s coordinates). In each line,
    /// text between `backticks` is set in the figures' font.</summary>
    public void Show(UIElement src, Point at, params string[] lines)
    {
        _text.Inlines.Clear();
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) _text.Inlines.Add(new LineBreak());
            var parts = lines[i].Split('`');
            for (var k = 0; k < parts.Length; k++)
            {
                if (parts[k] == "") continue;
                var run = new Run(parts[k]);
                if (k % 2 == 1) { run.FontFamily = Palette.Mono; run.Foreground = Palette.Brush(Palette.Text); }
                _text.Inlines.Add(run);
            }
        }
        _box.Visibility = Visibility.Visible;
        _box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var p = src.TranslatePoint(at, this);
        double w = _box.DesiredSize.Width, h = _box.DesiredSize.Height;
        var x = p.X + 14; var y = p.Y + 14;
        if (x + w > ActualWidth - 4) x = p.X - w - 14;
        if (y + h > ActualHeight - 4) y = p.Y - h - 14;
        SetLeft(_box, Math.Max(4, x)); SetTop(_box, Math.Max(4, y));
    }

    public void Hide() => _box.Visibility = Visibility.Collapsed;
}

/// <summary>
/// A page that scrolls smoothly (a spring toward where the wheel sends it, as a browser does) with a thin bar of the
/// dashboard's colours instead of Windows' grey one.
/// </summary>
public sealed class Scroller : Grid
{
    public readonly ScrollViewer View = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        CanContentScroll = false, Focusable = false,
    };
    private readonly Border _thumb = new() { Width = 5, CornerRadius = new CornerRadius(3), Background = Palette.Brush(Palette.Hex("#34343d")), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 3, 0) };
    private readonly Spring _spring;
    private double _target;
    private bool _drag; private double _dragY, _dragOff;

    public Scroller()
    {
        _spring = new Spring(220, 30, 0.3, v => View.ScrollToVerticalOffset(v));
        Children.Add(View); Children.Add(_thumb);
        PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            _target = Math.Clamp((_spring.Value == View.VerticalOffset ? _target : View.VerticalOffset) - e.Delta * 1.1, 0, View.ScrollableHeight);
            _spring.To(_target);
        };
        View.ScrollChanged += (_, _) => Bar();
        SizeChanged += (_, _) => Bar();
        _thumb.MouseEnter += (_, _) => _thumb.Background = Palette.Brush(Palette.Hex("#4a4a55"));
        _thumb.MouseLeave += (_, _) => { if (!_drag) _thumb.Background = Palette.Brush(Palette.Hex("#34343d")); };
        _thumb.MouseLeftButtonDown += (_, e) => { _drag = true; _dragY = e.GetPosition(this).Y; _dragOff = View.VerticalOffset; _thumb.CaptureMouse(); e.Handled = true; };
        _thumb.MouseMove += (_, e) =>
        {
            if (!_drag) return;
            var k = View.ExtentHeight / Math.Max(1, ActualHeight);
            _target = Math.Clamp(_dragOff + (e.GetPosition(this).Y - _dragY) * k, 0, View.ScrollableHeight);
            _spring.Jump(_target);
        };
        _thumb.MouseLeftButtonUp += (_, _) => { _drag = false; _thumb.ReleaseMouseCapture(); };
    }

    public UIElement? Content { get => View.Content as UIElement; set { View.Content = value; _spring.Jump(0); _target = 0; } }

    /// <summary>Scrolls so that <paramref name="e"/> is in view (top), smoothly.</summary>
    public void ScrollTo(double y) { _target = Math.Clamp(y, 0, View.ScrollableHeight); _spring.To(_target); }

    private void Bar()
    {
        double vh = View.ViewportHeight, eh = View.ExtentHeight;
        if (eh <= vh + 1 || vh <= 0) { _thumb.Visibility = Visibility.Collapsed; return; }
        _thumb.Visibility = Visibility.Visible;
        var h = Math.Max(30, ActualHeight * vh / eh);
        _thumb.Height = h;
        _thumb.Margin = new Thickness(0, (ActualHeight - h) * View.VerticalOffset / Math.Max(1, View.ScrollableHeight), 3, 0);
    }
}

/// <summary>A value set by hand: − and + either side of it (or the wheel over it), between a floor and a ceiling.</summary>
public sealed class Stepper : Border
{
    private readonly TextBlock _value = new() { FontSize = 13, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, MinWidth = 54 };
    private readonly int _min, _max, _step;
    private readonly Func<int, string> _fmt;
    public int Value { get; private set; }
    public event Action<int>? Changed;

    public Stepper(int value, int min, int max, int step, Func<int, string> fmt)
    {
        _min = min; _max = max; _step = step; _fmt = fmt;
        Ui.Pill(this); Padding = new Thickness(3);
        Background = Palette.Brush(Palette.Surface); BorderBrush = Palette.Brush(Palette.Hex("#23232b")); BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Key("M3 8 H13", -1));
        row.Children.Add(_value);
        row.Children.Add(Key("M3 8 H13 M8 3 V13", 1));
        Child = row;
        MouseWheel += (_, e) => { Set(Value + Math.Sign(e.Delta) * _step, true); e.Handled = true; };
        Value = Math.Clamp(value, min, max);
        _value.Text = fmt(Value);
    }

    private Border Key(string glyph, int dir)
    {
        var icon = Icons.Stroke(Geometry.Parse(glyph), Palette.Soft, 12);
        var b = new Border { Width = 26, Height = 26, Child = icon, CornerRadius = new CornerRadius(13) };
        b.MouseEnter += (_, _) => b.Background = Palette.Brush(Palette.Hex("#2a2a34"));
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        Press.Click(b, () => Set(Value + dir * _step, true));
        return b;
    }

    public void Set(int v, bool raise)
    {
        v = Math.Clamp(v, _min, _max);
        if (v == Value) return;
        Value = v; _value.Text = _fmt(v);
        if (raise) Changed?.Invoke(v);
    }
}

/// <summary>A level dragged along a track (or nudged with the wheel): the lit part up to the knob, the value beside it.
/// <see cref="Changed"/> follows the drag; <see cref="Done"/> comes once, on release.</summary>
public sealed class Level : StackPanel
{
    private readonly Grid _track = new() { Width = 168, Height = 22, VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand };
    private readonly Border _lit = new() { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#4f8ff7"), Palette.Hex("#8b7bf5"), 0)) };
    private readonly Border _knob = new() { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Background = Palette.Brush(Palette.Text), BorderBrush = Palette.Brush(Palette.Hex("#0e0e12")), BorderThickness = new Thickness(2) };
    private readonly TextBlock _label = new() { FontSize = 13, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Width = 46 };
    private readonly double _min, _max, _step;
    private readonly Func<double, string> _fmt;
    public double Value { get; private set; }
    public event Action<double>? Changed, Done;

    public Level(double value, double min, double max, double step, Func<double, string> fmt)
    {
        _min = min; _max = max; _step = step; _fmt = fmt;
        Orientation = Orientation.Horizontal; HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Center;
        _track.Children.Add(new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Palette.Brush(Palette.Hex("#26262f")), BorderBrush = Palette.Brush(Palette.Hex("#34343d")), BorderThickness = new Thickness(1) });
        _track.Children.Add(_lit);
        _track.Children.Add(_knob);
        Children.Add(_track);
        _label.Margin = new Thickness(10, 0, 0, 0);
        Children.Add(_label);
        _track.MouseLeftButtonDown += (_, e) => { _track.CaptureMouse(); e.Handled = true; At(e.GetPosition(_track).X); };
        _track.MouseMove += (_, e) => { if (_track.IsMouseCaptured) At(e.GetPosition(_track).X); };
        _track.MouseLeftButtonUp += (_, e) => { if (!_track.IsMouseCaptured) return; _track.ReleaseMouseCapture(); e.Handled = true; Done?.Invoke(Value); };
        MouseWheel += (_, e) => { Set(Value + Math.Sign(e.Delta) * _step, true); Done?.Invoke(Value); e.Handled = true; };
        Value = Math.Clamp(value, min, max);
        Paint();
    }

    private void At(double x) => Set(_min + Math.Clamp((x - 8) / (_track.Width - 16), 0, 1) * (_max - _min), true);

    public void Set(double v, bool raise)
    {
        v = Math.Clamp(Math.Round(v / _step) * _step, _min, _max);
        if (Math.Abs(v - Value) < 1e-9) return;
        Value = v; Paint();
        if (raise) Changed?.Invoke(v);
    }

    private void Paint()
    {
        var x = (Value - _min) / (_max - _min) * (_track.Width - 16);
        _knob.Margin = new Thickness(x, 0, 0, 0);
        _lit.Width = x + 8;
        _label.Text = _fmt(Value);
    }
}
