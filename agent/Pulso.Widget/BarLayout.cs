using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// The bar's one line: mark · FPS and verdict · lows · frametime chart · gauges. Laid out with the pieces' real sizes, so
/// nothing is ever cut: when the line is short, the gauges shrink a little, then the chart goes, then the lows and, last,
/// the least telling gauges (the loads before the temperatures, RAM and ping).
/// </summary>
public sealed class BarLayout : Panel
{
    private readonly UIElement _mark, _fps, _figs, _chart;
    private readonly FrameworkElement[] _gauges, _priority;
    private readonly double _chartMin;
    private bool _showFigs, _showChart;
    private double _size, _fpsW;
    private HashSet<FrameworkElement> _keep = [];

    /// <param name="gauges">In the order they are shown.</param>
    /// <param name="priority">The same gauges, most telling first.</param>
    public BarLayout(UIElement mark, UIElement fps, UIElement figs, UIElement chart, FrameworkElement[] gauges, FrameworkElement[] priority, double chartMin)
    {
        _mark = mark; _fps = fps; _figs = figs; _chart = chart; _gauges = gauges; _priority = priority; _chartMin = chartMin;
        foreach (var e in new[] { mark, fps, figs, chart }) Children.Add(e);
        foreach (var g in gauges) Children.Add(g);
    }

    /// <summary>Whether the chart has frames to show: without a game it gets no room of its own.</summary>
    public bool ChartOn { get => _chartOn; set { if (_chartOn == value) return; _chartOn = value; InvalidateMeasure(); } }
    private bool _chartOn = true;

    /// <summary>The clip given to what is left out; taken off again when the pieces move to another layout.</summary>
    public static readonly Geometry Hidden = Geometry.Empty;

    protected override Size MeasureOverride(Size available)
    {
        var inf = new Size(double.PositiveInfinity, available.Height);
        _mark.Measure(inf); _fps.Measure(inf); _figs.Measure(inf);
        // The FPS keeps the room of its widest reading so far: the line does not change its mind at every number.
        _fpsW = Math.Max(_fpsW, _fps.DesiredSize.Width);
        var w = double.IsInfinity(available.Width) ? 4000 : available.Width;
        var g = double.IsInfinity(available.Height) ? 60 : available.Height;
        var room = w - _mark.DesiredSize.Width - _fpsW;
        var figs = _figs.DesiredSize.Width;

        // the gauges give up to 30 % of their size before the chart goes
        _showChart = _chartOn && room >= figs + _chartMin + 6 * g * 0.7;
        _showFigs = _showChart || room >= figs + 6 * g * 0.8;
        var left = room - (_showFigs ? figs : 0) - (_showChart ? _chartMin : 0);
        var n = 6;
        _size = Math.Min(g, left / 6);
        var least = g * (_showChart ? 0.7 : 0.8);
        if (_size < least - 0.01) { n = Math.Clamp((int)(left / least), 0, 6); _size = n == 0 ? 0 : Math.Min(g, left / n); }
        _keep = _priority.Take(n).ToHashSet();

        foreach (var e in _gauges) e.Measure(_keep.Contains(e) ? new Size(_size, _size) : default);
        _chart.Measure(new Size(Math.Max(0, w - _mark.DesiredSize.Width - _fpsW - (_showFigs ? figs : 0) - _keep.Count * _size), g));
        return new Size(w, g);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0, h = size.Height;
        void Put(UIElement e, double width) { e.Clip = null; e.Arrange(new Rect(x, 0, Math.Max(0, width), h)); x += width; }
        // left out: not drawn at all (a panel does not clip what it gives no room to)
        static void Hide(UIElement e) { e.Clip = Hidden; e.Arrange(default); }
        Put(_mark, _mark.DesiredSize.Width);
        Put(_fps, _fpsW);
        if (_showFigs) Put(_figs, _figs.DesiredSize.Width); else Hide(_figs);
        var strip = _keep.Count * _size;
        if (_showChart) Put(_chart, size.Width - x - strip); else Hide(_chart);
        x = size.Width - strip;
        foreach (var e in _gauges)
        {
            if (!_keep.Contains(e)) { Hide(e); continue; }
            e.Clip = null;
            e.Arrange(new Rect(x, (h - _size) / 2, _size, _size));
            x += _size;
        }
        return size;
    }
}
