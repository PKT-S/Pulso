using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// The ring that ripples out of a live chart's newest point (.live-head::after: scale 1 → 3.2, fading, 1.4 s, forever).
/// It runs only while the chart is in view and things may move (<see cref="Motion.Still"/>), at the motion's rate.
/// </summary>
public sealed class HeadRipple
{
    private static readonly Duration Beat = TimeSpan.FromSeconds(1.4);
    private readonly UIElement _chart;
    private readonly TranslateTransform _at = new();
    private Storyboard? _running;
    private Color? _color; // null: the chart has no newest point

    /// <summary>The ring itself, for the chart to place at its top left corner.</summary>
    public Ellipse Ring { get; } = new() { IsHitTestVisible = false, Width = 11, Height = 11, Opacity = 0, StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

    public HeadRipple(UIElement chart)
    {
        _chart = chart;
        Ring.Stroke = new SolidColorBrush(Colors.Transparent);
        var g = new TransformGroup(); g.Children.Add(new ScaleTransform(1, 1)); g.Children.Add(_at);
        Ring.RenderTransform = g; Ring.RenderTransformOrigin = new Point(0.5, 0.5);
        Motion.WhileSeen(chart, Restart);
    }

    public double Scale { set { Ring.Width = Ring.Height = 11 * value; Ring.StrokeThickness = 1.5 * value; } }

    /// <summary>The newest point is at <paramref name="p"/> now, drawn in <paramref name="c"/>.</summary>
    public void At(Point p, Color c)
    {
        _at.X = p.X - Ring.Width / 2; _at.Y = p.Y - Ring.Height / 2;
        if (_color == c) return;
        _color = c;
        Restart();
    }

    public void Hide()
    {
        if (_color is null) return;
        _color = null;
        Restart();
    }

    private void Restart()
    {
        _running?.Remove(); // not Stop, which leaves its clocks on the ring
        _running = null;
        var on = _color is not null && _chart.IsVisible && !Motion.Still;
        Ring.Opacity = on ? 1 : 0;
        if (!on) return;
        var c = _color!.Value;
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        void Add(AnimationTimeline a, string path)
        {
            Storyboard.SetTarget(a, Ring); Storyboard.SetTargetProperty(a, new PropertyPath(path));
            sb.Children.Add(a);
        }
        Add(new DoubleAnimation(1, 3.2, Beat) { EasingFunction = Motion.Spring }, "RenderTransform.Children[0].ScaleX");
        Add(new DoubleAnimation(1, 3.2, Beat) { EasingFunction = Motion.Spring }, "RenderTransform.Children[0].ScaleY");
        Add(new ColorAnimation(Palette.A(c, 0.9), Palette.A(c, 0), Beat) { EasingFunction = Motion.Spring }, "Stroke.Color");
        Motion.Rate(sb).Begin();
        _running = sb;
    }
}
