using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// Where the widget goes, picked from pictures (in «Ajustes», and from the right-click menu): screens, each with the part
/// the widget would take: halves, quarters, thirds and the whole screen, and its own size in each corner. With more than
/// one screen, the screen first. A half, or a third against an edge, is kept as the widget's own strip (WidgetWindow.Dock).
/// </summary>
public sealed partial class WidgetWindow
{
    /// <summary>A part of the screen, as fractions of its work area; a corner keeps the widget's own size.</summary>
    private sealed record Zone(string Name, double X, double Y, double W, double H, bool Corner = false);

    private sealed record Screen(Rc Bounds, Rc Work, bool Primary);

    private Popup? _placer;

    /// <summary>«Colocar en la pantalla…» from the right-click menu: the picker where the pointer is.</summary>
    private void OpenPlacer()
    {
        _placer ??= new Popup { AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade, Placement = PlacementMode.MousePoint, PlacementTarget = this };
        var title = Ui.Text(14, Palette.Text, Palette.Sans, "Colocar Pulso");
        title.FontWeight = FontWeights.Bold;
        var panel = new StackPanel();
        panel.Children.Add(title);
        panel.Children.Add(PlacePicker(() => _placer.IsOpen = false));
        _placer.Child = MenuStyle.Panel(panel);
        _placer.IsOpen = true;
    }

    /// <summary>The picker for the screen the widget is on (the «Ajustes» page and the menu's panel); <paramref name="placed"/>
    /// runs after a choice.</summary>
    internal FrameworkElement PlacePicker(Action placed, double k = 1)
    {
        var screens = Screens().Select(s => s with { Work = Unreserved(s.Work, s.Bounds) }).ToList();
        if (screens.Count == 0) return new TextBlock();
        GetWindowRect(Hwnd, out var now);
        int cx = (now.L + now.R) / 2, cy = (now.T + now.B) / 2;
        var at = Math.Max(0, screens.FindIndex(s => cx >= s.Bounds.L && cx < s.Bounds.R && cy >= s.Bounds.T && cy < s.Bounds.B));
        return PlacerPanel(screens, at, now, z => { placed(); Place(z.Screen, z.Zone); }, k);
    }

    /// <summary>The screen picker (with more than one), the 4 × 4 parts and the name of the one under the pointer.</summary>
    private FrameworkElement PlacerPanel(List<Screen> screens, int pick, Rc now, Action<(Screen Screen, Zone Zone)> place, double k = 1)
    {
        var root = new StackPanel { Width = 4 * 68 * k, HorizontalAlignment = HorizontalAlignment.Center };
        var caption = Ui.Text(12, Palette.Muted, Palette.Sans, "");
        caption.Margin = new Thickness(0, 3, 0, 12);
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        root.Children.Add(caption);

        var chips = new UniformGrid { Rows = 1, Columns = screens.Count, Margin = new Thickness(-3, 0, -3, 12) };
        if (screens.Count > 1) root.Children.Add(chips);
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, -8 * k) };
        root.Children.Add(grid);

        var idle = "";
        void Show(int s)
        {
            var screen = screens[s];
            var zones = Zones(screen);
            var current = zones.FirstOrDefault(z => Same(Rect(screen, z, now), now));
            idle = current is null ? "Pasa el ratón por encima para ver cada sitio" : $"Ahora: {current.Name.ToLower(Palette.Es)}";
            caption.Text = idle;
            grid.Children.Clear();
            foreach (var z in zones)
            {
                var r = Rect(screen, z, now);
                var tile = Tile(screen, z, ReferenceEquals(z, current), k);
                var room = _set.MakeRoom && EdgeOf(z) is not null ? " · aparta las ventanas maximizadas" : "";
                tile.MouseEnter += (_, _) => caption.Text = $"{z.Name} · {r.R - r.L} × {r.B - r.T}{room}";
                tile.MouseLeave += (_, _) => caption.Text = idle;
                Press.Click(tile, () => place((screen, z)));
                grid.Children.Add(tile);
            }
            for (var i = 0; i < chips.Children.Count; i++) ((ScreenChip)chips.Children[i]).On = i == s;
        }
        for (var i = 0; i < screens.Count; i++)
        {
            var n = i;
            var chip = new ScreenChip(screens[i], i + 1);
            var sc = screens[i];
            chip.MouseEnter += (_, _) => caption.Text = $"Pantalla {n + 1}{(sc.Primary ? ", la principal" : "")} · {sc.Bounds.R - sc.Bounds.L} × {sc.Bounds.B - sc.Bounds.T}";
            chip.MouseLeave += (_, _) => caption.Text = idle;
            Press.Click(chip, () => Show(n));
            chips.Children.Add(chip);
        }
        Show(pick);
        return root;
    }

    /// <summary>The 16 places: halves; quarters; thirds along the long side and the whole screen; each corner.</summary>
    private static List<Zone> Zones(Screen s)
    {
        var portrait = s.Work.B - s.Work.T > s.Work.R - s.Work.L;
        const double t = 1.0 / 3;
        var thirds = portrait
            ? new[] { new Zone("Tercio de arriba", 0, 0, 1, t), new Zone("Tercio del centro", 0, t, 1, t), new Zone("Tercio de abajo", 0, 2 * t, 1, t) }
            : [new Zone("Tercio izquierdo", 0, 0, t, 1), new Zone("Tercio central", t, 0, t, 1), new Zone("Tercio derecho", 2 * t, 0, t, 1)];
        return
        [
            new("Mitad izquierda", 0, 0, 0.5, 1), new("Mitad derecha", 0.5, 0, 0.5, 1), new("Mitad de arriba", 0, 0, 1, 0.5), new("Mitad de abajo", 0, 0.5, 1, 0.5),
            new("Cuarto de arriba a la izquierda", 0, 0, 0.5, 0.5), new("Cuarto de arriba a la derecha", 0.5, 0, 0.5, 0.5),
            new("Cuarto de abajo a la izquierda", 0, 0.5, 0.5, 0.5), new("Cuarto de abajo a la derecha", 0.5, 0.5, 0.5, 0.5),
            .. thirds, new("Toda la pantalla", 0, 0, 1, 1),
            new("Esquina de arriba a la izquierda", 0, 0, 0, 0, true), new("Esquina de arriba a la derecha", 1, 0, 0, 0, true),
            new("Esquina de abajo a la izquierda", 0, 1, 0, 0, true), new("Esquina de abajo a la derecha", 1, 1, 0, 0, true),
        ];
    }

    /// <summary>The zone in pixels. A corner keeps the widget's size while it is a widget (under half the screen each
    /// way), otherwise the starting size; flush with both edges of the corner.</summary>
    private Rc Rect(Screen s, Zone z, Rc now)
    {
        var wa = s.Work;
        int waW = wa.R - wa.L, waH = wa.B - wa.T;
        if (!z.Corner)
        {
            int l = wa.L + (int)Math.Round(z.X * waW), t = wa.T + (int)Math.Round(z.Y * waH);
            int r = wa.L + (int)Math.Round((z.X + z.W) * waW), b = wa.T + (int)Math.Round((z.Y + z.H) * waH);
            return new Rc { L = l, T = t, R = r, B = b };
        }
        var k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = now.R - now.L, h = now.B - now.T;
        if (w > waW / 2 || h > waH / 2) { w = (int)(Settings.DefaultWidth * k); h = (int)(Settings.DefaultHeight * k); }
        w = Math.Min(w, waW); h = Math.Min(h, waH);
        int x = z.X < 0.5 ? wa.L : wa.R - w, y = z.Y < 0.5 ? wa.T : wa.B - h;
        return new Rc { L = x, T = y, R = x + w, B = y + h };
    }

    private static bool Same(Rc a, Rc b) => Math.Abs(a.L - b.L) <= 2 && Math.Abs(a.T - b.T) <= 2 && Math.Abs(a.R - b.R) <= 2 && Math.Abs(a.B - b.B) <= 2;

    /// <summary>Moves there. On a screen with another scale Windows resizes the window as it arrives: placed again after.</summary>
    private void Place(Screen s, Zone z)
    {
        Tr($"place {z.Name}");
        Unseen(() => PlaceNow(s, z));
    }

    private void PlaceNow(Screen s, Zone z)
    {
        GetWindowRect(Hwnd, out var now);
        var r = Rect(s, z, now);
        Tr($"place {z.Name} on {s.Bounds.L},{s.Bounds.T} work {s.Work.L},{s.Work.T},{s.Work.R},{s.Work.B} -> {r.L},{r.T},{r.R},{r.B}");
        // One move, at its full size even onto a wider screen (the size limit is the screen it is leaving until it
        // arrives); then the strip goes straight from the old part to the new one, never given back in between, so
        // maximised windows move once.
        void Go()
        {
            _placing = true;
            try { SetWindowPos(Hwnd, 0, r.L, r.T, r.R - r.L, r.B - r.T, SWP_NOZORDER | SWP_NOACTIVATE); }
            finally { _placing = false; }
        }
        Go();
        if (EdgeOf(z) is { } edge) DockTo(edge, r); // on a half or an edge third: maximised windows keep to the rest
        else Undock(true);
        // after Windows has had its say (another scale resizes the window as it arrives), still hidden
        _afterUnseen = () =>
        {
            GetWindowRect(Hwnd, out var got);
            Tr($"placed at {got.L},{got.T},{got.R},{got.B}");
            if (!Same(got, _appBar ? _dockRc : r)) { Go(); if (_appBar) Hold(); }
            Save();
            UpdateHz();
            (_current as SettingsView)?.Placed();
        };
    }

    /// <summary>A picture of the screen (its own shape) with the zone lit in the frames' blue.</summary>
    private static Border Tile(Screen s, Zone z, bool current, double k)
    {
        double sw = s.Work.R - s.Work.L, sh = s.Work.B - s.Work.T, aspect = sw / sh;
        double w = (aspect >= 1 ? 54 : 46 * aspect) * k, h = (aspect >= 1 ? 54 / aspect : 46) * k;
        var c = new Canvas { Width = w, Height = h };
        c.Children.Add(new Rectangle { Width = w, Height = h, RadiusX = 3, RadiusY = 3, Fill = Palette.Brush(Palette.Hex("#111116")), Stroke = Palette.Brush(Palette.Hex("#3a3a46")), StrokeThickness = 1 });
        double zx, zy, zw, zh;
        if (z.Corner)
        {
            // the widget's starting shape at a fifth of the screen's width, in the corner
            zw = Math.Max(9, w * 0.26); zh = Math.Max(9, zw * Settings.DefaultHeight / Settings.DefaultWidth);
            zh = Math.Min(zh, h * 0.6);
            zx = z.X < 0.5 ? 2.5 : w - zw - 2.5; zy = z.Y < 0.5 ? 2.5 : h - zh - 2.5; // flush, as the halves
        }
        else { const double g = 2.5; zx = g + z.X * (w - 2 * g); zy = g + z.Y * (h - 2 * g); zw = z.W * (w - 2 * g); zh = z.H * (h - 2 * g); }
        var part = new Rectangle { Width = Math.Max(2, zw - 1), Height = Math.Max(2, zh - 1), RadiusX = 2, RadiusY = 2, Fill = Palette.Brush(Palette.Frames, current ? 0.95 : 0.5) };
        Canvas.SetLeft(part, zx + 0.5); Canvas.SetTop(part, zy + 0.5);
        c.Children.Add(part);

        var tile = new Border
        {
            Width = 62 * k, Height = h + 10 * k, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8 * k), Child = c,
            Background = Palette.Brush(current ? Palette.Hex("#1f2a3d") : Palette.Hex("#1a1a21")),
            BorderBrush = Palette.Brush(current ? Palette.Frames : Palette.Hex("#1a1a21"), current ? 0.7 : 1), BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        tile.MouseEnter += (_, _) => { tile.Background = Palette.Brush(Palette.Hex("#272733")); part.Fill = Palette.Brush(Palette.Frames, 0.95); };
        tile.MouseLeave += (_, _) => { tile.Background = Palette.Brush(current ? Palette.Hex("#1f2a3d") : Palette.Hex("#1a1a21")); part.Fill = Palette.Brush(Palette.Frames, current ? 0.95 : 0.5); };
        return tile;
    }

    /// <summary>One screen to pick: its shape, its number and whether it is the main one.</summary>
    private sealed class ScreenChip : Border
    {
        private readonly Rectangle _shape;
        public ScreenChip(Screen s, int n)
        {
            double sw = s.Bounds.R - s.Bounds.L, sh = s.Bounds.B - s.Bounds.T, a = sw / sh;
            _shape = new Rectangle { Width = a >= 1 ? 18 : 18 * a, Height = a >= 1 ? 18 / a : 18, RadiusX = 2, RadiusY = 2, StrokeThickness = 1.2, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(_shape);
            var label = Ui.Text(12, Palette.Text, Palette.Sans, $"Pantalla {n}");
            label.Margin = new Thickness(7, 0, 0, 0); label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            Child = row;
            Height = 30; CornerRadius = new CornerRadius(7); Margin = new Thickness(3, 0, 3, 0); BorderThickness = new Thickness(1); Cursor = Cursors.Hand;
            On = false;
        }
        public bool On
        {
            set
            {
                Background = Palette.Brush(value ? Palette.Hex("#1f2a3d") : Palette.Hex("#202029"));
                BorderBrush = Palette.Brush(value ? Palette.Frames : Palette.Hex("#2c2c36"), value ? 0.7 : 1);
                _shape.Stroke = Palette.Brush(value ? Palette.Frames : Palette.Muted);
            }
        }
    }

    // ------------------------------------------------------------------ screens
    private static readonly List<Screen> Found = [];

    /// <summary>Every screen, left to right.</summary>
    private static unsafe List<Screen> Screens()
    {
        lock (Found)
        {
            Found.Clear();
            EnumDisplayMonitors(0, 0, &OnScreen, 0);
            return [.. Found.OrderBy(s => s.Bounds.L).ThenBy(s => s.Bounds.T)];
        }
    }

    [UnmanagedCallersOnly]
    private static unsafe int OnScreen(nint monitor, nint dc, Rc* clip, nint data)
    {
        var info = stackalloc int[10];
        info[0] = 40;
        if (GetMonitorInfoW(monitor, info) != 0)
            Found.Add(new Screen(new Rc { L = info[1], T = info[2], R = info[3], B = info[4] }, new Rc { L = info[5], T = info[6], R = info[7], B = info[8] }, (info[9] & 1) != 0));
        return 1;
    }

    [LibraryImport("user32.dll")] private static unsafe partial int EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged<nint, nint, Rc*, nint, int> proc, nint data);
}
