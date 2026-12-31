using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Pulso.Widget;

/// <summary>Something that glides frame by frame. <see cref="Step"/> returns false once it is at rest.</summary>
public interface IMover { bool Step(double dt); }

/// <summary>
/// The widget's motion, timed like the dashboard's: every animation runs at the refresh rate of the screen the
/// widget is on (as the browser does), and everything that glides (springs, rolling numbers) shares one per-frame
/// clock that only runs while something is moving. While a game is being played it all drops to <see cref="GameHz"/>;
/// put away (taskbar, hidden icons) or with Windows' animations switched off, nothing moves: what would glide lands
/// at once and the endless animations stop. Used from the UI thread only.
/// </summary>
public static class Motion
{
    /// <summary>Enough for the widget to look alive in a corner of the eye without taking frames from the game.</summary>
    public const int GameHz = 30;
    private static int _screenHz = 60;

    /// <summary>Frames per second to animate at now: the screen's, or <see cref="GameHz"/> during a game.</summary>
    public static int Hz => Playing ? Math.Min(GameHz, _screenHz) : _screenHz;
    /// <summary>A game has the player's attention.</summary>
    public static bool Playing { get; private set; }
    /// <summary>The widget is on the taskbar or among the hidden icons: nobody sees it.</summary>
    public static bool Away { get; private set; }
    /// <summary>Windows › Accessibility › Visual effects › Animation effects is off.</summary>
    public static bool Reduced { get; private set; }
    /// <summary>Nothing moves: changes land at once, endless animations are stopped.</summary>
    public static bool Still => Away || Reduced;
    /// <summary>The rate, or whether things move at all, has changed: endless animations start again at it, or stop.
    /// Controls listen through <see cref="WhileSeen"/>, never directly: a static event would keep them alive.</summary>
    public static event Action? Changed;

    /// <summary>The dashboard's --spring easing, cubic-bezier(.22, 1, .36, 1) (ease-out quint).</summary>
    public static readonly IEasingFunction Spring = Frozen(new QuinticEase { EasingMode = EasingMode.EaseOut });
    public static double SpringAt(double p) => 1 - Math.Pow(1 - Math.Clamp(p, 0, 1), 5);

    static Motion()
    {
        Reduced = !SystemParameters.ClientAreaAnimation;
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) SetReduced(!SystemParameters.ClientAreaAnimation);
        };
    }

    // Not zero: WPF never raises Completed for an animation of no length that does not hold its end, and a card that
    // comes in from transparent would stay so.
    private static readonly Duration AtOnce = TimeSpan.FromMilliseconds(1);

    /// <summary>Times an animation to <see cref="Hz"/>. With Windows' animations off, one that ends is over at once
    /// (its Completed still comes).</summary>
    public static T Rate<T>(T t) where T : Timeline
    {
        Timeline.SetDesiredFrameRate(t, Hz);
        if (Reduced && t.RepeatBehavior != RepeatBehavior.Forever) { t.BeginTime = TimeSpan.Zero; t.Duration = AtOnce; }
        return t;
    }

    public static void SetHz(int hz) => Apply(() => _screenHz = Math.Clamp(hz, 30, 500));
    public static void SetPlaying(bool on) => Apply(() => Playing = on);
    public static void SetAway(bool on) => Apply(() => Away = on);
    internal static void SetReduced(bool on) => Apply(() => Reduced = on);

    private static void Apply(Action change)
    {
        var was = (Hz, Playing, Still);
        change();
        if (was == (Hz, Playing, Still)) return;
        if (Still) SettleAll();
        else if (_on) { Listen(false); Listen(true); } // the clock's source may be another now
        Changed?.Invoke();
    }

    /// <summary>Calls <paramref name="refresh"/> when <paramref name="e"/> comes into view or leaves it and, only while
    /// it is in view, when <see cref="Changed"/>: endless animations run for nobody otherwise, and a control taken out
    /// of the window is not kept alive.</summary>
    public static void WhileSeen(UIElement e, Action refresh)
    {
        e.IsVisibleChanged += (_, _) =>
        {
            Changed -= refresh;
            if (e.IsVisible) Changed += refresh;
            refresh();
        };
        if (e.IsVisible) Changed += refresh;
    }

    private static readonly List<IMover> Movers = [];
    private static TimeSpan _last, _next;
    private static bool _on;
    private static DispatcherTimer? _slow;

    public static void Start(IMover m)
    {
        if (Still) { Movers.Remove(m); Settle(m); return; }
        if (!Movers.Contains(m)) Movers.Add(m);
        if (!_on) Listen(true);
    }

    /// <summary>
    /// Starts or stops the clock. Listening to CompositionTarget.Rendering makes WPF compose at the main screen's full
    /// rate for as long as it lasts, whatever is done with each call, so during a game a timer beats instead.
    /// </summary>
    private static void Listen(bool on)
    {
        CompositionTarget.Rendering -= OnFrame;
        _slow?.Stop();
        _on = on; _last = TimeSpan.Zero;
        if (!on) return;
        if (!Playing) { CompositionTarget.Rendering += OnFrame; return; }
        // 30 ms, not 33: Windows' timers beat every 15.6 ms, so 33 would come at 47 (21 a second) and 30 comes at 31.
        _slow ??= new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Render, (_, _) => Advance(Clock.Elapsed), Dispatcher.CurrentDispatcher);
        _slow.Start();
    }

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    private static void OnFrame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _last) return; // raised twice for one frame
        // WPF ticks with the main screen (240 Hz here); on a slower screen the frames in between would never be seen.
        var frame = TimeSpan.FromSeconds(1.0 / Hz);
        if (_last != TimeSpan.Zero && t < _next - TimeSpan.FromMilliseconds(2)) return;
        _next = t - _next > frame ? t + frame : _next + frame;
        Advance(t);
    }

    private static void Advance(TimeSpan t)
    {
        var dt = _last == TimeSpan.Zero ? 1.0 / Hz : Math.Min((t - _last).TotalSeconds, 0.1);
        _last = t;
        if (Trace is not null) Count();
        foreach (var m in Movers.ToArray())
            if (!m.Step(dt)) Movers.Remove(m);
        if (Movers.Count == 0) Listen(false);
    }

    /// <summary>Everything in flight lands now, and the clock stops.</summary>
    private static void SettleAll()
    {
        var all = Movers.ToArray();
        Movers.Clear();
        Listen(false);
        foreach (var m in all) Settle(m);
    }

    /// <summary>Takes something to its rest in one go (a spring needs a few seconds of its own time).</summary>
    private static void Settle(IMover m)
    {
        for (var s = 0; s < 60 && m.Step(1); s++) { }
    }

    // Test aid (PULSO_WIDGET_TRACE): frames per second of the motion clock, written once a second.
    private static readonly string? Trace = Environment.GetEnvironmentVariable("PULSO_WIDGET_TRACE");
    private static TimeSpan _countFrom;
    private static int _frames;
    private static void Count()
    {
        var t = Clock.Elapsed;
        _frames++;
        if (t - _countFrom < TimeSpan.FromSeconds(1)) return;
        System.IO.File.AppendAllText(Trace!, $"{DateTime.Now:HH:mm:ss.fff} motion {_frames / (t - _countFrom).TotalSeconds:0} fps, {Movers.Count} moving, Hz {Hz}" + Environment.NewLine);
        _countFrom = t; _frames = 0;
    }

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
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
