using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// A stutter's black box: every frame of the seconds around it as a bar as wide as it lasted and as tall as its time,
/// split into the CPU working and the CPU waiting; the GPU's time as a line; where Windows composed the game (something
/// over it) tinted; and under it a lane with how long drivers held the busiest CPU in each 10 ms. The bars grow out
/// from the stutter when it opens; switching the window (1 s / 4 s) zooms smoothly. Hover tells each frame.
/// </summary>
public sealed class BlackBoxChart : FrameworkElement
{
    private BoxData? _d;
    private double _half = 500, _halfFrom = 500, _halfTo = 500, _zoom = 1, _intro = 1;
    private int _hover = -1;
    private readonly Tween _introT, _zoomT;
    private const double LaneH = 24, AxisH = 18, Gap = 10;

    public BlackBoxChart()
    {
        Height = 236;
        _introT = new Tween(1.1, p => { _intro = p; InvalidateVisual(); });
        _zoomT = new Tween(0.55, p => { _zoom = p; _half = _halfFrom + (_halfTo - _halfFrom) * Motion.SpringAt(p); InvalidateVisual(); });
        MouseMove += (_, e) => Hover(e.GetPosition(this));
        MouseLeave += (_, _) => { _hover = -1; TipLayer.Current?.Hide(); InvalidateVisual(); };
    }

    public void Set(BoxData d, double halfMs)
    {
        _d = d;
        _half = _halfFrom = _halfTo = halfMs;
        _hover = -1;
        _introT.Start();
    }

    public void Window(double halfMs)
    {
        if (Math.Abs(halfMs - _halfTo) < 1) return;
        _halfFrom = _half; _halfTo = halfMs;
        _zoomT.Start();
    }

    private double BarsH => Math.Max(40, ActualHeight - LaneH - AxisH - Gap * 2);
    private double X(double t) => (t + _half) / (2 * _half) * ActualWidth;

    private double Top()
    {
        if (_d is null) return 50;
        var m = _d.Frames.Where(f => f.T + f.Ms >= -_halfTo && f.T <= _halfTo && !double.IsNaN(f.Ms)).Select(f => f.Ms).DefaultIfEmpty(10).Max();
        var step = m > 200 ? 100 : m > 60 ? 20 : 10;
        return Math.Ceiling(m * 1.08 / step) * step;
    }

    private void Hover(Point p)
    {
        if (_d is null || ActualWidth <= 0) return;
        var t = p.X / ActualWidth * 2 * _half - _half;
        var i = _d.Frames.FindIndex(f => t >= f.T && t < f.T + f.Ms);
        if (i < 0) return;
        if (i != _hover) { _hover = i; InvalidateVisual(); }
        var f = _d.Frames[i];
        var lines = new List<string> { $"`{Rel(f.T)}`", $"Frame de `{Num(f.Ms, 1)} ms`" };
        if (!double.IsNaN(f.CpuBusy)) lines.Add($"CPU trabajando `{Num(f.CpuBusy, 1)} ms`" + (double.IsNaN(f.CpuWait) ? "" : $" · esperando `{Num(f.CpuWait, 1)} ms`"));
        if (!double.IsNaN(f.GpuBusy)) lines.Add($"GPU ocupada `{Num(f.GpuBusy, 1)} ms`");
        var lane = LaneAt(f.T, f.T + f.Ms);
        if (_d.Lane.Length > 0) lines.Add($"Drivers en la CPU más ocupada `{Num(lane, 2)} ms`");
        if (f.Mode == 2) lines.Add("Compuesto por Windows");
        TipLayer.Current?.Show(this, p, [.. lines]);
    }

    private double LaneAt(double from, double to)
    {
        if (_d is null || _d.Lane.Length == 0) return 0;
        double sum = 0;
        for (var i = 0; i < _d.Lane.Length; i++)
        {
            var s0 = _d.LaneFrom + i * _d.LaneSlot;
            if (s0 + _d.LaneSlot <= from || s0 >= to) continue;
            sum = Math.Max(sum, _d.Lane[i]);
        }
        return sum;
    }

    private static string Num(double v, int d) => Palette.Num(v, d);
    private static string Rel(double ms) => Math.Abs(ms) < 0.5 ? "el tirón" : (ms > 0 ? "+" : "−") + (Math.Abs(ms) >= 1000 ? $"{Palette.Num(Math.Abs(ms) / 1000, 2)} s" : $"{Palette.Num(Math.Abs(ms), 0)} ms");

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (_d is null || W <= 0) return;
        var bh = BarsH;
        var top = Top();
        double Y(double ms) => bh - Math.Min(ms, top) / top * bh;

        // grid: three levels with their value
        var grid = Draw.Pen(Palette.Grid, 1);
        for (var k = 1; k <= 3; k++)
        {
            var v = top * k / 3;
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(W, y));
            dc.DrawText(Text($"{Palette.Num(v, 0)} ms", 10.5, Palette.Muted), new Point(2, y + 2));
        }
        dc.DrawLine(Draw.Pen(Palette.TickOff, 1), new Point(0, bh + 0.5), new Point(W, bh + 0.5));

        // composed stretches
        foreach (var f in _d.Frames)
        {
            if (f.Mode != 2 || double.IsNaN(f.Ms)) continue;
            double x0 = X(f.T), x1 = X(f.T + f.Ms);
            if (x1 < 0 || x0 > W) continue;
            dc.DrawRectangle(Palette.Brush(Palette.Warn, 0.07), null, new Rect(x0, 0, Math.Max(0.5, x1 - x0), bh));
        }

        // frames
        for (var i = 0; i < _d.Frames.Count; i++)
        {
            var f = _d.Frames[i];
            if (double.IsNaN(f.Ms)) continue;
            double x0 = X(f.T), x1 = X(f.T + f.Ms);
            if (x1 < 0 || x0 > W) continue;
            var stutter = Math.Abs(f.T) < 0.5;
            var delay = Math.Abs(f.T) / Math.Max(1, _half) * 0.55;
            var p = Motion.SpringAt(Math.Clamp((_intro * 1.4 - delay) / 0.6, 0, 1));
            if (p <= 0) continue;
            var w = x1 - x0;
            var bw = w > 2.5 ? w - 0.75 : Math.Max(0.6, w);
            var dim = _hover >= 0 && _hover != i ? 0.5 : 1;
            var busy = double.IsNaN(f.CpuBusy) ? f.Ms : Math.Min(f.Ms, f.CpuBusy);
            var hTot = (bh - Y(f.Ms)) * p;
            var hBusy = (bh - Y(busy)) * p;
            var cWork = stutter ? Palette.Neg : Palette.Cpu;
            var cWait = stutter ? Palette.Neg : Palette.Frames;
            var r = Math.Min(1.5, bw / 2);
            dc.DrawRoundedRectangle(Palette.Brush(cWait, (stutter ? 0.45 : 0.32) * dim), null, new Rect(x0, bh - hTot, bw, hTot), r, r);
            if (!double.IsNaN(f.CpuBusy)) dc.DrawRectangle(Palette.Brush(cWork, (stutter ? 0.95 : 0.7) * dim), null, new Rect(x0, bh - hBusy, bw, hBusy));
        }

        // GPU's time per frame: a step line
        var gpu = new StreamGeometry();
        using (var g = gpu.Open())
        {
            var open = false;
            foreach (var f in _d.Frames)
            {
                if (double.IsNaN(f.GpuBusy) || double.IsNaN(f.Ms)) { open = false; continue; }
                double x0 = X(f.T), x1 = X(f.T + f.Ms);
                if (x1 < 0 || x0 > W) { open = false; continue; }
                var y = bh - (bh - Y(f.GpuBusy)) * Motion.SpringAt(Math.Clamp(_intro * 1.4 - 0.4, 0, 1));
                if (!open) { g.BeginFigure(new Point(x0, y), false, false); open = true; }
                else g.LineTo(new Point(x0, y), true, false);
                g.LineTo(new Point(x1, y), true, false);
            }
        }
        gpu.Freeze();
        dc.DrawGeometry(null, Draw.Pen(Palette.Gpu, 1.4), gpu);

        // the stutter's start, and the hovered frame
        var x00 = Math.Round(X(0)) + 0.5;
        dc.DrawLine(Draw.Pen(Palette.Neg, 1, 0.55), new Point(x00, 0), new Point(x00, bh + Gap + LaneH));

        // drivers' lane
        var ly = bh + Gap;
        dc.DrawRectangle(Palette.Brush(Palette.Track), null, new Rect(0, ly, W, LaneH));
        if (_d.Lane.Length > 0)
        {
            var lmax = Math.Max(2, _d.Lane.Max());
            for (var i = 0; i < _d.Lane.Length; i++)
            {
                var v = _d.Lane[i];
                if (v <= 0.005) continue;
                double t0 = _d.LaneFrom + i * _d.LaneSlot, x0 = X(t0), x1 = X(t0 + _d.LaneSlot);
                if (x1 < 0 || x0 > W) continue;
                var k = Math.Round(Math.Min(1, v / lmax) * 10) / 10; // few alphas: brushes are cached per colour
                var h = Math.Max(1.5, k * (LaneH - 4)) * Motion.SpringAt(Math.Clamp(_intro * 1.4 - 0.5, 0, 1));
                dc.DrawRectangle(Palette.Brush(Palette.Neg, 0.35 + 0.65 * k), null, new Rect(x0, ly + LaneH - 2 - h, Math.Max(0.8, x1 - x0 - 0.5), h));
            }
            dc.DrawText(Text($"drivers · máx. {Palette.Num(_d.Lane.Max(), 1)} ms", 10.5, Palette.Muted), new Point(6, ly + 5));
        }
        else dc.DrawText(Text("drivers: sin medir", 10.5, Palette.Muted), new Point(6, ly + 5));

        // time axis
        var ay = ly + LaneH + 4;
        var stepMs = _half <= 600 ? 250 : 1000;
        for (var t = -Math.Floor(_half / stepMs) * stepMs; t <= _half + 0.1; t += stepMs)
        {
            var lbl = t == 0 ? "0" : (t > 0 ? "+" : "−") + (stepMs >= 1000 ? $"{Math.Abs(t) / 1000:0} s" : $"{Math.Abs(t):0}");
            var ft = Text(lbl, 10.5, Palette.Muted);
            var x = Math.Clamp(X(t) - ft.Width / 2, 0, Math.Max(0, W - ft.Width));
            dc.DrawText(ft, new Point(x, ay));
        }
    }

    private FormattedText Text(string s, double size, Color c) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Palette.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, Palette.Brush(c), VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

/// <summary>A row's bar: a track with a fill that springs from its old length to its new one, and an optional tick
/// (the usual level) drawn over it.</summary>
public sealed class ShareBar : FrameworkElement
{
    private double _from, _to, _shown, _mark = double.NaN;
    private readonly Color _c;
    private readonly Tween _t;

    public ShareBar(Color c)
    {
        _c = c;
        Height = 6;
        _t = new Tween(0.8, p => { _shown = _from + (_to - _from) * Motion.SpringAt(p); InvalidateVisual(); });
    }

    public void Set(double frac, double mark = double.NaN, double delay = 0)
    {
        _from = _shown; _to = Math.Clamp(frac, 0, 1); _mark = mark;
        if (delay <= 0) _t.Start();
        else { var tm = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(delay) }; tm.Tick += (_, _) => { tm.Stop(); _t.Start(); }; tm.Start(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Track), null, new Rect(0, 0, W, H), H / 2, H / 2);
        var w = Math.Max(0, _shown * W);
        if (w > 0.5) dc.DrawRoundedRectangle(Palette.Brush(_c, 0.9), null, new Rect(0, 0, Math.Max(H, w), H), H / 2, H / 2);
        if (!double.IsNaN(_mark))
        {
            var x = Math.Clamp(_mark, 0, 1) * W;
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Text, 0.9), null, new Rect(x - 1, -3, 2, H + 6), 1, 1);
        }
    }
}

/// <summary>Driver files in words: "nvlddmkm.sys" → "Driver de NVIDIA (nvlddmkm.sys)".</summary>
public static class DriverNames
{
    public static string Describe(string driver)
    {
        var what = driver.ToLowerInvariant() switch
        {
            "nvlddmkm.sys" => "Driver de NVIDIA",
            "amdkmdag.sys" or "atikmdag.sys" => "Driver de AMD",
            "dxgkrnl.sys" or "dxgmms2.sys" => "DirectX",
            "ndis.sys" or "tcpip.sys" or "netio.sys" => "Red",
            "usbxhci.sys" or "ucx01000.sys" or "usbport.sys" or "usbhub3.sys" or "hidclass.sys" or "hidusb.sys" => "USB",
            "hdaudbus.sys" or "portcls.sys" or "ks.sys" => "Audio",
            "acpi.sys" => "Placa (ACPI)",
            "storport.sys" or "stornvme.sys" or "storahci.sys" or "ataport.sys" => "Disco",
            "wdf01000.sys" => "Marco de drivers WDF",
            "ntoskrnl.exe" => "Núcleo de Windows",
            "pawnio.sys" => "PawnIO (sensores)",
            _ => null,
        };
        return what is null ? driver : $"{what} ({driver})";
    }
}
