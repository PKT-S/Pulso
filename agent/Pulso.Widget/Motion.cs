using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pulso.Widget;

/// <summary>Something that glides frame by frame. <see cref="Step"/> returns false once it is at rest.</summary>
public interface IMover { bool Step(double dt); }

/// <summary>
/// The widget's motion, timed like the dashboard's: every animation runs at the refresh rate of the screen the
/// widget is on (as the browser does), and everything that glides (springs, rolling numbers) shares one per-frame
/// clock that only runs while something is moving.
/// </summary>
public static class Motion
{
    /// <summary>Refresh rate of the widget's screen.</summary>
    public static int Hz { get; private set; } = 60;
    /// <summary>Raised when the widget lands on a screen with another refresh rate: endless animations restart at it.</summary>
    public static event Action? HzChanged;

    /// <summary>The dashboard's --spring easing, cubic-bezier(.22, 1, .36, 1) (ease-out quint).</summary>
    public static readonly IEasingFunction Spring = Frozen(new QuinticEase { EasingMode = EasingMode.EaseOut });
    public static double SpringAt(double p) => 1 - Math.Pow(1 - Math.Clamp(p, 0, 1), 5);

    public static T Rate<T>(T t) where T : Timeline { Timeline.SetDesiredFrameRate(t, Hz); return t; }

    public static void SetHz(int hz)
    {
        hz = Math.Clamp(hz, 30, 500);
        if (hz == Hz) return;
        Hz = hz;
        HzChanged?.Invoke();
    }

    private static readonly List<IMover> Movers = [];
    private static TimeSpan _last, _next;
    private static bool _on;

    public static void Start(IMover m)
    {
        if (!Movers.Contains(m)) Movers.Add(m);
        if (_on) return;
        _on = true; _last = TimeSpan.Zero;
        CompositionTarget.Rendering += Tick;
    }

    private static void Tick(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _last) return; // raised twice for one frame
        // WPF ticks with the main screen (240 Hz here); on a slower screen the frames in between would never be seen.
        var frame = TimeSpan.FromSeconds(1.0 / Hz);
        if (_last != TimeSpan.Zero && t < _next - TimeSpan.FromMilliseconds(2)) return;
        _next = t - _next > frame ? t + frame : _next + frame;
        var dt = _last == TimeSpan.Zero ? 1.0 / Hz : Math.Min((t - _last).TotalSeconds, 0.1);
        _last = t;
        if (Trace is not null) Count(t);
        for (var i = Movers.Count - 1; i >= 0; i--)
            if (!Movers[i].Step(dt)) Movers.RemoveAt(i);
        if (Movers.Count > 0) return;
        CompositionTarget.Rendering -= Tick;
        _on = false;
    }

    // Test aid (PULSO_WIDGET_TRACE): frames per second of the motion clock, written once a second.
    private static readonly string? Trace = Environment.GetEnvironmentVariable("PULSO_WIDGET_TRACE");
    private static TimeSpan _countFrom;
    private static int _frames;
    private static void Count(TimeSpan t)
    {
        _frames++;
        if (t - _countFrom < TimeSpan.FromSeconds(1)) return;
        System.IO.File.AppendAllText(Trace!, $"{DateTime.Now:HH:mm:ss.fff} motion {_frames / (t - _countFrom).TotalSeconds:0} fps, {Movers.Count} moving, Hz {Hz}" + Environment.NewLine);
        _countFrom = t; _frames = 0;
    }

    private static T Frozen<T>(T f) where T : System.Windows.Freezable { f.Freeze(); return f; }
}

/// <summary>A spring like Motion's (stiffness, damping, mass 1) driving one value; <paramref name="apply"/> gets every frame of it.</summary>
public sealed class Spring(double stiffness, double damping, double rest, Action<double> apply) : IMover
{
    private double _x, _v, _to;
    public double Value => _x;

    public void To(double target)
    {
        _to = target;
        if (Math.Abs(_to - _x) < rest && Math.Abs(_v) < rest * 10) { Jump(target); return; }
        Motion.Start(this);
    }

    public void Jump(double v) { _x = _to = v; _v = 0; apply(v); }

    public bool Step(double dt)
    {
        var n = (int)Math.Ceiling(dt / 0.002);
        var h = dt / n;
        for (var i = 0; i < n; i++)
        {
            _v += (-stiffness * (_x - _to) - damping * _v) * h;
            _x += _v * h;
        }
        var still = Math.Abs(_to - _x) < rest && Math.Abs(_v) < rest * 10;
        if (still) { _x = _to; _v = 0; }
        apply(_x);
        return !still;
    }
}

/// <summary>A number that rolls to each new reading in 0.6 s with the --spring easing (ui.tsx Ticker). <paramref name="show"/>
/// is called only when the written number changes.</summary>
public sealed class Roller(int decimals, Action<string> show) : IMover
{
    private const double Duration = 0.6;
    private double _from, _to, _cur, _t = Duration;
    private bool _has;
    private string? _shown;

    public void Set(double? v)
    {
        if (v is not { } x || !double.IsFinite(x)) { _has = false; _t = Duration; Show("—"); return; }
        if (!_has) { _has = true; _cur = _to = x; _t = Duration; Show(Palette.Num(x, decimals)); return; }
        if (x == _to) return;
        _from = _cur; _to = x; _t = 0;
        Motion.Start(this);
    }

    public bool Step(double dt)
    {
        if (!_has) return false;
        _t = Math.Min(Duration, _t + dt);
        _cur = _from + (_to - _from) * Motion.SpringAt(_t / Duration);
        Show(Palette.Num(_cur, decimals));
        return _t < Duration;
    }

    private void Show(string s) { if (s == _shown) return; _shown = s; show(s); }
}
