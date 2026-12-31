using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>
/// A fan or a pump that turns with the real one. The fan: five blades in the card's colour inside its ring. The pump: a
/// liquid drop with an impeller turning inside it (the drop stays still). It spins in proportion to the reading (capped
/// so it never strobes on a 60 Hz screen), spins up and down gently like the real thing, and is grey and still at 0 rpm
/// (a GPU stops its fans at idle). Only the rotation changes from frame to frame; while still, it costs nothing.
/// </summary>
public sealed class FanSpin : FrameworkElement, IMover
{
    public enum Kind { Fan, Pump }

    private static readonly Geometry Blade = Geometry.Parse(
        "M 0,-2.2 C 1.6,-4.2 1.8,-7.4 0.6,-9.6 C -1.4,-9.4 -3.6,-7.6 -3.4,-5.2 C -3.2,-3.8 -1.8,-2.6 0,-2.2 Z");
    // the pump's drop (point up) in the same 22-unit box, and its impeller's three curved vanes around (0, 0)
    private static readonly Geometry DropShape = Geometry.Parse("M 0,-10.4 C 2.6,-6.6 7.6,-2.6 7.6,2.6 A 7.6,7.6 0 0 1 -7.6,2.6 C -7.6,-2.6 -2.6,-6.6 0,-10.4 Z");
    private static readonly Geometry Vane = Geometry.Parse("M 0,-1.2 C 1.8,-2 3.2,-3.4 3.6,-5 C 2.2,-4.8 0.6,-3.6 -0.6,-1.4 Z");
    private const double PumpCy = 2.6; // the impeller's centre inside the drop

    private readonly Kind _kind;
    private readonly DrawingVisual _still = new(), _rotor = new();
    private readonly RotateTransform _turn = new();
    private readonly Color _tone;
    private double _target, _speed; // degrees per second
    private bool _on;

    public FanSpin(Color tone, double size = 16, Kind kind = Kind.Fan)
    {
        _tone = tone; _kind = kind; Width = Height = size;
        _rotor.Transform = _turn;
        AddVisualChild(_still); AddVisualChild(_rotor);
        VerticalAlignment = VerticalAlignment.Center;
        Motion.WhileSeen(this, Wake);
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int i) => i == 0 ? _still : _rotor;

    public double Size { set { Width = Height = value; Draw(); } }

    /// <summary>The fan's speed now (null: unknown, drawn still and grey).</summary>
    public void Set(double? rpm)
    {
        var spinning = rpm is > 0;
        // 1000 rpm turns at 300°/s on screen; a pump at 3000+ rpm is capped at 1000°/s (14° a frame at 60 Hz, well under
        // the 72° between blades, so it never seems to stand still or turn backwards)
        var target = spinning ? Math.Clamp(rpm!.Value * 0.3, 90, 1000) : 0;
        var redraw = (_target > 0) != spinning; // colour: lit while it turns
        _target = target;
        if (redraw) Draw();
        Wake();
    }

    private void Wake()
    {
        if (_on || !IsVisible || Motion.Still || (_target == 0 && _speed < 0.5)) return;
        _on = true;
        Motion.Start(this);
    }

    public bool Step(double dt)
    {
        if (!IsVisible || Motion.Still) { _on = false; return false; }
        // spin up and down over about half a second, as a fan does
        // at the 30 frames a second of a game, at most 20° a frame: more would seem to flicker or turn backwards
        _speed += (Math.Min(_target, 20 * Motion.Hz) - _speed) * (1 - Math.Exp(-dt / 0.45));
        if (_target == 0 && _speed < 0.5) { _speed = 0; _on = false; return false; }
        _turn.Angle = (_turn.Angle + _speed * dt) % 360;
        return true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Draw(); }

    private void Draw()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width, h = ActualHeight > 0 ? ActualHeight : Height;
        var d = Math.Min(w, h);
        if (double.IsNaN(d) || d <= 0) return;
        var c = _target > 0 ? _tone : Palette.Muted;
        var k = d / 22.0;
        double cx = w / 2, cy = h / 2;
        var hub = Palette.Brush(Palette.Hex("#15151b"));
        using (var dc = _still.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(k, 0, 0, k, cx, cy));
            if (_kind == Kind.Fan) dc.DrawEllipse(null, new Pen(Palette.Brush(c, 0.45), 1.3), new Point(0, 0), 10.2, 10.2);
            else dc.DrawGeometry(Palette.Brush(c, 0.14), new Pen(Palette.Brush(c, 0.7), 1.3), DropShape);
            dc.Pop();
        }
        // the rotor turns about its own centre: the fan's middle, or the impeller's inside the drop
        var ry = _kind == Kind.Fan ? 0 : PumpCy;
        _turn.CenterX = cx; _turn.CenterY = cy + ry * k;
        using (var dc = _rotor.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(k, 0, 0, k, cx, cy + ry * k));
            var fill = Palette.Brush(c, 0.95);
            var (shape, n, hubR) = _kind == Kind.Fan ? (Blade, 5, 2.4) : (Vane, 3, 1.4);
            for (var i = 0; i < n; i++)
            {
                dc.PushTransform(new RotateTransform(i * 360.0 / n));
                dc.DrawGeometry(fill, null, shape);
                dc.Pop();
            }
            dc.DrawEllipse(hub, new Pen(Palette.Brush(c), 1.1), new Point(0, 0), hubR, hubR);
            dc.Pop();
        }
    }
}

/// <summary>A fan icon with its reading beside it ("1.086 rpm", or "Bomba 3.260"), for a card's header.</summary>
public sealed class FanBadge : StackPanel
{
    public readonly FanSpin Fan;
    private readonly TextBlock _text = new() { FontFamily = Palette.Mono, Foreground = Palette.Brush(Palette.Soft), VerticalAlignment = VerticalAlignment.Center };
    private readonly string? _label;

    private readonly bool _unit;

    public FanBadge(Color tone, string? label = null, FanSpin.Kind kind = FanSpin.Kind.Fan, bool unit = true)
    {
        _label = label; _unit = unit;
        Orientation = Orientation.Horizontal; VerticalAlignment = VerticalAlignment.Center;
        Fan = new FanSpin(tone, kind: kind);
        Children.Add(Fan); Children.Add(_text);
        Scale(1);
    }

    public void Scale(double s)
    {
        Fan.Size = 15 * s;
        _text.FontSize = 12 * s; _text.Margin = new Thickness(6 * s, 0, 0, 0);
    }

    public void Set(double? rpm, string? tip = null)
    {
        Fan.Set(rpm);
        var num = rpm is { } r ? Palette.Num(r, 0) : "—";
        _text.Text = _label is null ? (_unit ? $"{num} rpm" : num) : $"{_label} {num}";
        ToolTip = tip;
        Visibility = Visibility.Visible;
    }
}

/// <summary>Which of the motherboard's headers are the CPU cooler's: the pump, and the fans (the radiator's).</summary>
public static class CoolerFans
{
    public sealed record Header(string Name, double Rpm, double? Pct);

    /// <summary>The choice in the menu: null picks by itself, "pump" shows the pump alone, otherwise a header's name.</summary>
    public static string? Choice { get; set; }

    public static Header[] Read(JsonElement cpu) =>
        cpu.Is() && cpu.O("fans").ValueKind == JsonValueKind.Array
            ? cpu.O("fans").EnumerateArray().Select(f => new Header(f.S("name") ?? "", f.N("rpm") ?? 0, f.N("pct"))).Where(h => h.Name != "").ToArray()
            : [];

    public static bool IsPump(Header h) => h.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase);

    /// <summary>The pump and the cooler's fans, as chosen; by itself: a header named for the CPU or the AIO, else the
    /// fastest other one.</summary>
    public static (Header? Pump, Header? Fan) Pick(Header[] all)
    {
        var pump = all.FirstOrDefault(IsPump);
        var others = all.Where(h => !IsPump(h)).ToArray();
        if (Choice == "pump") return (pump, null);
        if (Choice is { } name && others.FirstOrDefault(h => h.Name == name) is { } chosen) return (pump, chosen);
        var named = others.FirstOrDefault(h => h.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || h.Name.Contains("AIO", StringComparison.OrdinalIgnoreCase));
        return (pump, named is { Rpm: > 0 } ? named : others.OrderByDescending(h => h.Rpm).FirstOrDefault());
    }

    /// <summary>Every header and its reading, for the tooltip.</summary>
    public static string Tip(Header[] all) => string.Join("\n", all.Select(h =>
        $"{Spanish(h.Name)}: {Palette.Num(h.Rpm, 0)} rpm{(h.Pct is { } p ? $" ({Palette.Num(p, 0)} %)" : "")}"));

    /// <summary>LibreHardwareMonitor's header names in Spanish ("System Fan #1" → "Ventilador de sistema 1").</summary>
    public static string Spanish(string name) => name
        .Replace("Pump Fan", "Bomba").Replace("Pump", "Bomba")
        .Replace("System Fan #", "Ventilador de sistema ").Replace("CPU Fan", "Ventilador de CPU").Replace("CPU Opt", "CPU opcional");
}
