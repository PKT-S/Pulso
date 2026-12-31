using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// In-game warnings: something out of the ordinary that lasts (a hot GPU or CPU, RAM or VRAM nearly full, ping shooting
/// up or packets lost, a run of stutters, Windows composing the game). Each must hold for a few seconds, and each kind is said at most once every
/// two minutes, so a single spike never nags.
/// </summary>
public sealed class Alerts
{
    public sealed record Alert(string Key, string Text, Color Tone);
    private readonly Dictionary<string, double> _since = [];
    private readonly Dictionary<string, double> _said = [];
    private readonly Queue<(double T, double Ping)> _pings = new();
    private readonly Queue<double> _stutters = new();
    private long _lastEvent = -1;
    private double _lastPingT;
    private const double Cooldown = 120;

    /// <summary>Your limits (menu › Avisos en partida): temperatures in °C (0 = never) and the kinds you switched off.</summary>
    public int GpuTemp { get; set; } = 85;
    public int CpuTemp { get; set; } = 90;
    public HashSet<string> Off { get; set; } = [];

    public Alert? Check(Snapshot s)
    {
        var now = s.Now / 1000.0;
        if (s.Game is null || s.Background) { _since.Clear(); _pings.Clear(); _stutters.Clear(); _lastEvent = s.LastEventId; return null; }

        // a run of stutters: six or more within 30 seconds
        if (_lastEvent >= 0 && s.LastEventId != _lastEvent && s.LastEventId > 0)
            for (var n = NewStutters(s); n > 0; n--) _stutters.Enqueue(now);
        _lastEvent = s.LastEventId;
        while (_stutters.Count > 0 && now - _stutters.Peek() > 30) _stutters.Dequeue();

        // your connection's usual ping (the internet's, 1.1.1.1): the median of the last minute, one reading a second
        var raw = s.Raw;
        var net = raw.Is() ? raw.O("net") : default;
        double? inet = net.ValueKind == System.Text.Json.JsonValueKind.Object ? net.N("internetPing") ?? s.Ping : s.Ping;
        if (inet is { } p && now - _lastPingT >= 0.9) { _pings.Enqueue((now, p)); _lastPingT = now; }
        while (_pings.Count > 0 && now - _pings.Peek().T > 60) _pings.Dequeue();
        double? usual = _pings.Count >= 20 ? _pings.Select(x => x.Ping).OrderBy(x => x).ElementAt(_pings.Count / 2) : null;

        double? vram = raw.Is() ? raw.O("gpu").N("vram") : null, vramTotal = raw.Is() ? raw.O("gpu").N("vramTotal") : null;
        double? loss = raw.Is() ? raw.O("net").N("loss") : null;
        // the game server lagging while your internet is fine (the agent says so after two seconds of it)
        bool lagging = net.ValueKind == System.Text.Json.JsonValueKind.Object && net.B("serverLagging");
        double? srv = lagging ? net.N("serverPing") : null, srvUsual = lagging ? net.N("serverUsual") : null;

        return Hold("gpu", GpuTemp > 0 && s.GpuTemp >= GpuTemp, 10, now, () => new("gpu", $"GPU a {Palette.Num(s.GpuTemp, 0)} °C: cerca de su límite", Palette.Neg))
            ?? Hold("cpu", CpuTemp > 0 && s.CpuTemp >= CpuTemp, 10, now, () => new("cpu", $"CPU a {Palette.Num(s.CpuTemp, 0)} °C: cerca de su límite", Palette.Neg))
            ?? Hold("ram", s is { RamUsed: { } u, RamTotal: > 0 } && u / s.RamTotal.Value >= 0.92, 10, now,
                () => new("ram", $"RAM al {Palette.Num(s.RamUsed / s.RamTotal * 100, 0)} %: el juego puede empezar a leer de disco", Palette.Warn))
            ?? Hold("vram", vram is { } v && vramTotal is > 0 && v / vramTotal.Value >= 0.95, 10, now,
                () => new("vram", $"VRAM al {Palette.Num(vram / vramTotal * 100, 0)} %: puede bajar el rendimiento", Palette.Warn))
            ?? Hold("server", lagging, 0, now, () => new("server",
                $"El servidor va a tirones: {Palette.Num(srv, 0)} ms (lo normal, {Palette.Num(srvUsual, 0)}). Tu internet va bien ({Palette.Num(inet, 0)} ms)", Palette.Warn))
            ?? Hold("ping", usual is { } us && inet is { } pg && pg >= Math.Max(us * 2, us + 40), 3, now,
                () => new("ping", $"Tu conexión va lenta: {Palette.Num(inet, 0)} ms a internet (lo normal, {Palette.Num(usual, 0)})", Palette.Warn))
            ?? Hold("loss", loss >= 2, 5, now, () => new("loss", $"Se pierden paquetes: {Palette.Num(loss, 0)} %", Palette.Warn))
            ?? Hold("streak", _stutters.Count >= 6, 0, now, () => new("streak", $"Racha de tirones: {_stutters.Count} en 30 s", Palette.Neg))
            // Windows composing the game (something over it): more stutters until it has the screen to itself again.
            // Said once a stretch, again only if it lasts another ten minutes.
            ?? Hold("composed", s.Composed >= 30, 0, now, () => new("composed",
                "Windows está componiendo el juego" + (s.Over is { } o ? $" ({Diagnosis.OverlayName(o)} se puso encima)" : " (algo encima)") +
                ": da más tirones. Alt+Tab dos veces suele arreglarlo", Palette.Warn), cooldown: 600);
    }

    /// <summary>Stutters since the last message: put away, the widget hears from the agent once a second, and several may
    /// come in one message (their ids only grow; they start over with the agent, and then it is one).</summary>
    private int NewStutters(Snapshot s) => Math.Max(1, s.Raw.A("events").Count(e => e.N("id") > _lastEvent));

    /// <summary>The alert when its condition has held for <paramref name="seconds"/> and it was not said in the last two minutes.</summary>
    private Alert? Hold(string key, bool on, double seconds, double now, Func<Alert> make, double cooldown = Cooldown)
    {
        if (!on || Off.Contains(key)) { _since.Remove(key); if (cooldown > Cooldown) _said.Remove(key); return null; }
        if (!_since.TryGetValue(key, out var from)) _since[key] = from = now;
        if (now - from < seconds) return null;
        if (_said.TryGetValue(key, out var last) && now - last < cooldown) return null;
        _said[key] = now;
        return make();
    }
}

/// <summary>A short message that drops in at the top of the widget (an alert, a mark, a session saved) and leaves by itself.</summary>
public sealed class Toast : Border
{
    private readonly TextBlock _text = new() { FontSize = 13.5, Foreground = Palette.Brush(Palette.Text), FontFamily = Palette.SansMedium, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
    private readonly TextBlock _action = new() { FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Frames), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly Ellipse _dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Ellipse _halo = new() { Width = 19, Height = 19, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-5, 0, 5, 0) };
    private readonly TranslateTransform _y = new(0, -30);
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly Spring _in;
    private readonly System.Windows.Threading.DispatcherTimer _timer = new();
    private Action? _act;

    public Toast()
    {
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Top;
        CornerRadius = new CornerRadius(12); Padding = new Thickness(14, 10, 16, 10); BorderThickness = new Thickness(1);
        Background = Palette.Brush(Palette.Hex("#1d1d24"), 0.97);
        Margin = new Thickness(16, 12, 16, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 0) };
        dot.Children.Add(_halo); dot.Children.Add(_dot);
        row.Children.Add(dot); row.Children.Add(_text); row.Children.Add(_action);
        Child = row;
        var g = new TransformGroup(); g.Children.Add(_scale); g.Children.Add(_y);
        RenderTransform = g; RenderTransformOrigin = new Point(0.5, 0);
        Visibility = Visibility.Collapsed; Opacity = 0;
        _in = new Spring(260, 22, 0.002, v => { Opacity = Math.Clamp(v, 0, 1); _y.Y = (1 - v) * -30; if (v <= 0.001) Visibility = Visibility.Collapsed; });
        _timer.Tick += (_, _) => { _timer.Stop(); _in.To(0); };
        Press.Click(this, () => { _timer.Stop(); _in.To(0); _act?.Invoke(); });
    }

    /// <summary>Scales the message with the widget (it is drawn over every layout, small or full).</summary>
    public double Scale { set => _scale.ScaleX = _scale.ScaleY = Math.Clamp(value, 0.75, 1.6); }

    public void Show(string text, Color tone, double seconds = 6, string? action = null, Action? act = null)
    {
        _text.Text = text;
        _dot.Fill = Palette.Brush(tone); _halo.Fill = Palette.Brush(tone, 0.25);
        BorderBrush = Palette.Brush(tone, 0.55);
        _action.Text = action is null ? "" : action + " →";
        _action.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        _act = act;
        Visibility = Visibility.Visible;
        _in.To(1);
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        _timer.Start();
    }
}
