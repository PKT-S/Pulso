using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// «En vivo», «Análisis» and «Ajustes» as the dashboard's rail buttons (styles.css .rail-btn / .rail-pill / .rail-mark), side by
/// side where the switch has always been: 44 px icon buttons (the pulse trace, the bars, the gear); the current one on a lit
/// blue-to-violet tile with a glowing accent bar above it, both gliding to the other on a spring (stiffness 420,
/// damping 32), as the dashboard's layoutId. After them, past a hairline, «Minimizar»: an action, not a section, so it
/// never takes the tile.
/// </summary>
public sealed class NavTabs : Border
{
    private const double Btn = 44, Gap = 8, BarGap = 5, Sep = 2 * Gap + 1;

    private static readonly Geometry LiveIcon = Geometry.Parse("M3 12h4l2.5-6 4 12 2.5-6H21");
    private static readonly Geometry AnalysisIcon = Geometry.Parse("M4 20V10M10 20V4M16 20v-7M21 20H3");
    private static readonly Geometry MinimizeIcon = Geometry.Parse("M6 12h12");
    internal static readonly Geometry SettingsIcon = Geometry.Parse(
        "M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z" +
        "M12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z");

    private readonly List<Path> _icons = [];
    private readonly Border _pill = new(), _bar = new();
    private readonly TranslateTransform _pillX = new(), _barX = new();
    private readonly Spring _x;
    private int _active = -1;

    /// <summary>A button was chosen: 0 «En vivo», 1 «Análisis», 2 «Ajustes».</summary>
    public event Action<int>? Changed;

    /// <summary>«Minimizar» was pressed.</summary>
    public event Action? Minimize;

    public NavTabs()
    {
        HorizontalAlignment = HorizontalAlignment.Right; VerticalAlignment = VerticalAlignment.Center;
        // 44 px tall in a 32 px title row: it overhangs it instead of making it taller
        Margin = new Thickness(0, -6, 0, -6);
        var canvas = new Canvas { Width = 4 * Btn + 2 * Gap + Sep, Height = Btn };

        // .rail-pill: radius 10, a blue-to-violet tile with a 1 px inset edge and a soft glow under it
        _pill.Width = Btn; _pill.Height = Btn; _pill.CornerRadius = new CornerRadius(10);
        _pill.Background = Palette.Frozen(new LinearGradientBrush(Color.FromArgb(71, 91, 156, 255), Color.FromArgb(46, 167, 139, 250), 45));
        _pill.BorderBrush = Palette.Brush(Palette.Frames, 0.35); _pill.BorderThickness = new Thickness(1);
        _pill.Effect = new DropShadowEffect { Color = Palette.Frames, Opacity = 0.25, BlurRadius = 22, ShadowDepth = 6, Direction = 270, RenderingBias = RenderingBias.Performance };
        _pill.RenderTransform = _pillX; _pill.IsHitTestVisible = false;
        canvas.Children.Add(_pill);

        // .rail-mark turned on its side: 3 px high, 10 px in from the tile's sides, just above it, glowing
        _bar.Width = Btn - 20; _bar.Height = 3; _bar.CornerRadius = new CornerRadius(1.5);
        _bar.Background = Palette.Brush(Palette.Frames);
        _bar.Effect = new DropShadowEffect { Color = Palette.Frames, Opacity = 1, BlurRadius = 12, ShadowDepth = 0, RenderingBias = RenderingBias.Performance };
        _bar.RenderTransform = _barX; _bar.IsHitTestVisible = false;
        Canvas.SetTop(_bar, -BarGap - 3);
        canvas.Children.Add(_bar);

        foreach (var (geo, label, i) in new[] { (LiveIcon, "En vivo", 0), (AnalysisIcon, "Análisis", 1), (SettingsIcon, "Ajustes", 2) })
        {
            var idx = i;
            // the lit one too: from a screen opened inside a section, its tab goes back to the section's page
            var (hit, icon) = Button(geo, label, () => idx == _active, () => { Pick(idx, false); Changed?.Invoke(idx); });
            Canvas.SetLeft(hit, X(i));
            canvas.Children.Add(hit);
            _icons.Add(icon);
        }

        // a hairline between the sections and the action, as tall as an icon
        var line = new Rectangle { Width = 1, Height = 20, Fill = Palette.Brush(Palette.Muted, 0.35), IsHitTestVisible = false };
        Canvas.SetLeft(line, X(3)); Canvas.SetTop(line, (Btn - 20) / 2); // a gap after the last tab, the line, a gap, the button
        canvas.Children.Add(line);
        var (min, _) = Button(MinimizeIcon, "Minimizar", () => false, () => Minimize?.Invoke());
        Canvas.SetLeft(min, X(3) - Gap + Sep);
        canvas.Children.Add(min);

        _x = new Spring(420, 32, 0.05, v => { _pillX.X = v; _barX.X = v + 10; });
        Child = canvas;
        Pick(0, false, animate: false);
    }

    /// <summary>A 44 px icon button: the SVG's 24-unit box drawn at 18 px, a little bigger under the pointer.</summary>
    private static (Border Hit, Path Icon) Button(Geometry geo, string label, Func<bool> active, Action click)
    {
        var icon = new Path
        {
            Data = geo, Stroke = Palette.Brush(Palette.Muted), StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        // the SVG's 24-unit box drawn at 18 px (the stroke scales with it, as in the browser)
        var art = new Canvas { Width = 24, Height = 24 };
        art.Children.Add(icon);
        var box = new Viewbox { Width = 18, Height = 18, Child = art, Stretch = Stretch.Uniform };
        var scale = new ScaleTransform(1, 1);
        box.RenderTransform = scale; box.RenderTransformOrigin = new Point(0.5, 0.5);
        var zoom = new Spring(400, 26, 0.002, v => scale.ScaleX = scale.ScaleY = v);
        zoom.Jump(1);
        var hit = new Border { Width = Btn, Height = Btn, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = box, ToolTip = label };
        // .rail-btn:hover → soft colour, icon ×1.12; pressed → ×0.92
        hit.MouseEnter += (_, _) => { zoom.To(1.12); if (!active()) icon.Stroke = Palette.Brush(Palette.Soft); };
        hit.MouseLeave += (_, _) => { zoom.To(1); if (!active()) icon.Stroke = Palette.Brush(Palette.Muted); };
        hit.PreviewMouseLeftButtonDown += (_, _) => zoom.To(0.92);
        hit.PreviewMouseLeftButtonUp += (_, _) => zoom.To(hit.IsMouseOver ? 1.12 : 1);
        Press.Click(hit, click);
        return (hit, icon);
    }

    private static double X(int i) => i * (Btn + Gap);

    /// <summary>Shows a section as the current one; <paramref name="raise"/> also tells <see cref="Changed"/>.</summary>
    public void Pick(int i, bool raise, bool animate = true)
    {
        if (i == _active) return;
        _active = i;
        for (var k = 0; k < _icons.Count; k++) _icons[k].Stroke = Palette.Brush(k == i ? Palette.Text : Palette.Muted);
        if (animate) _x.To(X(i)); else _x.Jump(X(i));
        if (raise) Changed?.Invoke(i);
    }
}
