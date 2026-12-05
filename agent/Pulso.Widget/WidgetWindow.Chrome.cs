using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Pulso.Widget;

/// <summary>The window's behaviour: moved and resized by hand (no snap, never maximised, kept on screen), never
/// takes focus, out of Alt+Tab; options menu and saved position.</summary>
public sealed partial class WidgetWindow
{
    /// <summary>Wires moving (anywhere on the panel) and resizing (any edge or corner).</summary>
    private void HookMouse()
    {
        // Moved and resized by hand: Windows' own move would snap the window to full screen at the top edge.
        MouseLeftButtonDown += (_, e) =>
        {
            var edges = Edges(e.GetPosition(this));
            Tr($"down pos={e.GetPosition(this)} edges={edges} clicks={e.ClickCount}");
            if (e.ClickCount == 2 && edges == 0) { ToggleFill(); return; }
            if (_set.Locked) return;
            GetCursorPos(out _dragFrom); GetWindowRect(Hwnd, out _dragRect);
            _edges = edges; _dragging = true; _moved = false; CaptureMouse(); e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            if (!_dragging) { Cursor = _set.Locked ? null : EdgeCursor(Edges(e.GetPosition(this))); return; }
            GetCursorPos(out var p);
            int dx = p.X - _dragFrom.X, dy = p.Y - _dragFrom.Y;
            if (!_moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
            if (!_moved && _edges == 0) Undock(true); // moved by hand: it floats again, and the space goes back
            _moved = true;
            if (_edges == 0) MoveBy(p, dx, dy); else ResizeBy(dx, dy);
        };
        MouseLeave += (_, _) => { if (!_dragging) Cursor = null; };
        MouseLeftButtonUp += (_, _) => { Tr("up"); EndDrag(); };
        LostMouseCapture += (_, _) => { Tr("lost"); EndDrag(); };
        StateChanged += (_, _) => OnStateChanged();
        SourceInitialized += (_, _) =>
        {
            NoActivate();
            HwndSource.FromHwnd(Hwnd)?.AddHook(WndProc);
            // Windows 11: rounded corners and a hairline edge drawn by the compositor.
            int round = 2, edge = 0x00342a2a; // DWMWCP_ROUND; COLORREF 0x00BBGGRR = #2a2a34
            DwmSetWindowAttribute(Hwnd, 33, ref round, 4);
            DwmSetWindowAttribute(Hwnd, 34, ref edge, 4);
            ApplyOpacity(_set.Opacity);
            // Test aid (with a demo): PULSO_WIDGET_TEST_OPACITY=<0.4–1> applies that opacity 2 s after opening, as the menu does.
            if (Program.Demo && double.TryParse(Environment.GetEnvironmentVariable("PULSO_WIDGET_TEST_OPACITY"), System.Globalization.CultureInfo.InvariantCulture, out var to))
                _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(2000); ApplyOpacity(to); Tr($"opacity {to}"); });
            UpdateHz();
            RegisterMarkKey();
            Redock();
            TestPlace();
        };
    }

    // ------------------------------------------------------------------ menu, settings, window style
    /// <summary>The right-click menu, filled each time it opens so every switch and value is current. Three groups: the
    /// app's pages, the window, and what happens during a game; then closing.</summary>
    private ContextMenu BuildMenu()
    {
        var menu = MenuStyle.Menu();
        ContextMenuOpening += (_, _) => FillMenu(menu);
        FillMenu(menu);
        return menu;
    }

    private void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        MenuItem Item(string text, Action act, Geometry? icon = null, string? value = null)
        {
            var mi = new MenuItem { Header = text, InputGestureText = value ?? "" };
            if (icon is not null) mi.Icon = MenuStyle.Icon(icon);
            mi.Click += (_, _) => act();
            return mi;
        }
        // on or off: a switch on the right; the menu stays open to show it move
        MenuItem Switch(string text, bool on, Action toggle, Geometry? icon = null)
        {
            var mi = Item(text, toggle, icon);
            mi.Tag = "switch"; mi.IsCheckable = true; mi.IsChecked = on; mi.StaysOpenOnClick = true;
            return mi;
        }
        // one of several values: a check beside the one in use
        MenuItem Choice(string text, bool on, Action pick) { var mi = Item(text, pick); mi.IsChecked = on; return mi; }
        MenuItem Sub(string text, Geometry icon, string? value = null) =>
            new() { Header = text, Icon = MenuStyle.Icon(icon), InputGestureText = value ?? "" };

        menu.Items.Add(Item(Filled() ? "Volver a su sitio" : "Llenar la pantalla", ToggleFill, MenuStyle.Expand, "doble clic"));
        menu.Items.Add(Item("Análisis", Analysis, MenuStyle.Chart));
        menu.Items.Add(Item("Ajustes", OpenSettings, NavTabs.SettingsIcon));
        menu.Items.Add(Item("Cómo funciona Pulso", Welcome, MenuStyle.Help));
        menu.Items.Add(new Separator());

        // the window
        menu.Items.Add(Item("Minimizar", PutAway, MenuStyle.Minimize, _set.MinimizeToTray ? "a iconos ocultos" : "a la barra"));
        menu.Items.Add(Item("Colocar en la pantalla…", () => Dispatcher.InvokeAsync(OpenPlacer), MenuStyle.Place));
        var op = Sub("Opacidad", MenuStyle.Opacity, $"{_set.Opacity * 100:0} %");
        double[] levels = [1.0, 0.9, 0.8, 0.7, 0.6];
        foreach (var v in levels)
            op.Items.Add(Choice($"{v * 100:0} %", Math.Abs(_set.Opacity - v) < 0.01, () => { ApplyOpacity(v); _set.Opacity = v; Save(); }));
        if (!levels.Any(v => Math.Abs(_set.Opacity - v) < 0.01)) op.Items.Add(Choice($"{_set.Opacity * 100:0} % (en Ajustes)", true, OpenSettings));
        menu.Items.Add(op);
        menu.Items.Add(Switch("Siempre encima", _set.Topmost, () => { _set.Topmost = !_set.Topmost; Topmost = _set.Topmost; Save(); }, MenuStyle.Layers));
        menu.Items.Add(Switch("Fijar posición", _set.Locked, () => { _set.Locked = !_set.Locked; Save(); }, MenuStyle.Lock));
        menu.Items.Add(Switch("Apartar las ventanas maximizadas", _set.MakeRoom, () => SetMakeRoom(!_set.MakeRoom), MenuStyle.Place));
        menu.Items.Add(Item("Restablecer tamaño", ResetSize, MenuStyle.Reset));
        menu.Items.Add(new Separator());

        // during a game: alerts (all, the temperature limits, each kind), the cooler's fans, the mark key
        var alerts = Sub("Avisos en partida", MenuStyle.Bell, _set.Alerts ? (_set.AlertsOff.Count == 0 ? "todos" : "algunos") : "apagados");
        alerts.Items.Add(Switch("Avisos activados", _set.Alerts, () => { _set.Alerts = !_set.Alerts; Save(); }));
        alerts.Items.Add(new Separator());
        MenuItem Limit(string name, int[] options, Func<int> get, Action<int> set)
        {
            var m = new MenuItem { Header = name, InputGestureText = get() == 0 ? "nunca" : $"desde {get()} °C", IsEnabled = _set.Alerts };
            foreach (var o in options) { var v = o; m.Items.Add(Choice($"Desde {v} °C", get() == v, () => { set(v); Save(); })); }
            var manual = get() != 0 && !options.Contains(get());
            m.Items.Add(Choice(manual ? $"Manual: desde {get()} °C" : "Manual…", manual, OpenSettings));
            m.Items.Add(Choice("Nunca", get() == 0, () => { set(0); Save(); }));
            return m;
        }
        alerts.Items.Add(Limit("Temperatura de la GPU", Settings.GpuPresets, () => _set.AlertGpuTemp, v => _set.AlertGpuTemp = v));
        alerts.Items.Add(Limit("Temperatura de la CPU", Settings.CpuPresets, () => _set.AlertCpuTemp, v => _set.AlertCpuTemp = v));
        alerts.Items.Add(new Separator());
        foreach (var (k, label) in new[] { ("ram", "RAM casi llena"), ("vram", "VRAM casi llena"), ("server", "Tirones del servidor"), ("ping", "Tu conexión, lenta"), ("loss", "Pérdida de paquetes"),
                                           ("streak", "Racha de tirones"), ("composed", "Windows componiendo el juego") })
        {
            var kind = k;
            var mi = Switch(label, !_set.AlertsOff.Contains(kind), () => { if (!_set.AlertsOff.Remove(kind)) _set.AlertsOff.Add(kind); Save(); });
            mi.IsEnabled = _set.Alerts;
            alerts.Items.Add(mi);
        }
        menu.Items.Add(alerts);

        // which header is the CPU cooler's fans: the motherboard cannot tell a radiator from a case fan
        var heads = _last?.Raw is { } raw && raw.Is() ? CoolerFans.Read(raw.O("cpu")) : [];
        var fans = Sub("Ventiladores de la CPU", MenuStyle.Fan, _set.CpuFan switch { null => "automático", "pump" => "solo la bomba", var n => CoolerFans.Spanish(n) });
        void Pick(string label, string? choice) => fans.Items.Add(Choice(label, _set.CpuFan == choice, () => { _set.CpuFan = CoolerFans.Choice = choice; Save(); Render(_last); }));
        Pick("Automático: la bomba y el más rápido", null);
        foreach (var h in heads.Where(h => !CoolerFans.IsPump(h)))
            Pick($"{CoolerFans.Spanish(h.Name)} ({Palette.Num(h.Rpm, 0)} rpm)", h.Name);
        Pick("Solo la bomba", "pump");
        fans.IsEnabled = heads.Length > 0;
        menu.Items.Add(fans);

        menu.Items.Add(Switch("Dejar pasar los clics en partida", _set.ClickThrough, () => { _set.ClickThrough = !_set.ClickThrough; Save(); }, MenuStyle.Layers));
        var mark = Item("Marcar un momento", OnMarkKey, MenuStyle.Flag, _markKey ?? "sin tecla");
        mark.ToolTip = _markKey is null ? "Otro programa usa las teclas de marcar; desde aquí sí puedes marcar" : $"Durante la partida, {_markKey} marca el momento sin salir del juego";
        menu.Items.Add(mark);
        menu.Items.Add(new Separator());

        var close = Item("Cerrar widget", Close, Icons.Close);
        close.Tag = "danger";
        menu.Items.Add(close);
    }

    private void Save()
    {
        if (WindowState != WindowState.Normal) return;
        _set.Left = Left; _set.Top = Top; _set.Width = Width; _set.Height = Height;
        _set.Save();
    }

    private void NoActivate()
    {
        const int GWL_STYLE = -16, GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_MAXIMIZEBOX = 0x10000, WS_MINIMIZEBOX = 0x20000;
        SetWindowLongPtr(Hwnd, GWL_EXSTYLE, GetWindowLongPtr(Hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        // A widget is never maximised or minimised (no Win+Up, no snap to full screen).
        SetWindowLongPtr(Hwnd, GWL_STYLE, GetWindowLongPtr(Hwnd, GWL_STYLE) & ~(nint)(WS_MAXIMIZEBOX | WS_MINIMIZEBOX));
    }

    private nint Hwnd => new WindowInteropHelper(this).Handle;

    /// <summary>Whole-window alpha (a layered window with one alpha value, composed by DWM; cheap, unlike per-pixel
    /// transparency). Fully opaque windows are not layered at all.</summary>
    private void ApplyOpacity(double v) { _alpha = Math.Clamp(v, 0.4, 1); ApplyExStyle(); }

    /// <summary>«Dejar pasar los clics»: while a game has the screen, the pointer goes through the widget to the game
    /// (a transparent layered window). Back as soon as the game loses the screen or a page opens.</summary>
    private void PassClicks(bool on)
    {
        if (on == _passClicks || Hwnd == 0) return;
        _passClicks = on;
        Tr($"pass clicks {on}");
        ApplyExStyle();
    }

    private void ApplyExStyle()
    {
        const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
        var ex = GetWindowLongPtr(Hwnd, GWL_EXSTYLE);
        _seeThrough = _alpha < 0.999 || _passClicks;
        ex = _passClicks ? ex | WS_EX_TRANSPARENT : ex & ~(nint)WS_EX_TRANSPARENT;
        if (!_seeThrough) { SetWindowLongPtr(Hwnd, GWL_EXSTYLE, ex & ~(nint)WS_EX_LAYERED); return; }
        SetWindowLongPtr(Hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED);
        SetLayeredWindowAttributes(Hwnd, 0, (byte)Math.Round(_alpha * 255), 2 /* LWA_ALPHA */);
    }
    private double _alpha = 1;
    private bool _passClicks;
    private bool _placing; // a placement in progress: no size limit from the screen it is leaving
    private bool _dragging, _moved, _seeThrough;
    private Pt _dragFrom;
    private Rc _dragRect;

    private const double Margin0 = 0, Grip = 8; // no margin around the panel; how far inside it an edge can be grabbed
    private int _edges; // 1 left, 2 right, 4 top, 8 bottom

    private int Edges(Point p)
    {
        double z = Margin0 + Grip, zc = z + 8; // corners are a little easier to catch
        double w = ActualWidth, h = ActualHeight;
        bool nearX = p.X < zc || p.X > w - zc, nearY = p.Y < zc || p.Y > h - zc;
        var e = 0;
        if (p.X < z || (nearY && p.X < zc)) e |= 1; else if (p.X > w - z || (nearY && p.X > w - zc)) e |= 2;
        if (p.Y < z || (nearX && p.Y < zc)) e |= 4; else if (p.Y > h - z || (nearX && p.Y > h - zc)) e |= 8;
        return e;
    }

    private static Cursor? EdgeCursor(int e) => e switch
    {
        1 or 2 => Cursors.SizeWE,
        4 or 8 => Cursors.SizeNS,
        5 or 10 => Cursors.SizeNWSE,
        6 or 9 => Cursors.SizeNESW,
        _ => null,
    };

    /// <summary>Moves with the cursor, kept inside the screen under the cursor and pulled onto its edges.</summary>
    private void MoveBy(Pt cursor, int dx, int dy)
    {
        int w = _dragRect.R - _dragRect.L, h = _dragRect.B - _dragRect.T, x = _dragRect.L + dx, y = _dragRect.T + dy;
        var wa = WorkAreaPx(MonitorFromPoint(cursor, 2));
        var m = Px(Margin0);
        const int pull = 16;
        if (Math.Abs(x + m - wa.L) < pull) x = wa.L - m; else if (Math.Abs(x + w - m - wa.R) < pull) x = wa.R - w + m;
        if (Math.Abs(y + m - wa.T) < pull) y = wa.T - m; else if (Math.Abs(y + h - m - wa.B) < pull) y = wa.B - h + m;
        x = Math.Clamp(x, wa.L - m, Math.Max(wa.L - m, wa.R - w + m));
        y = Math.Clamp(y, wa.T - m, Math.Max(wa.T - m, wa.B - h + m));
        SetWindowPos(Hwnd, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>Resizes from the grabbed edges, between the minimum size and the whole screen, never past its edges.</summary>
    private void ResizeBy(int dx, int dy)
    {
        var wa = BaseWork(MonitorFromWindow(Hwnd, 2));
        int m = Px(Margin0);
        int minW = Px(MinWidth), minH = Px(MinHeight);
        int maxW = wa.R - wa.L + 2 * m, maxH = wa.B - wa.T + 2 * m;
        int l = _dragRect.L, t = _dragRect.T, r = _dragRect.R, b = _dragRect.B;
        // The lower bounds can pass the upper ones (the minimum size in pixels grows on a screen with more scaling, and
        // the drag started on another screen): Math.Clamp would throw and close the widget, so the minimum size wins.
        if ((_edges & 1) != 0) l = Math.Clamp(l + dx, Math.Min(Math.Max(wa.L - m, r - maxW), r - minW), r - minW);
        if ((_edges & 2) != 0) r = Math.Clamp(r + dx, l + minW, Math.Max(l + minW, Math.Min(wa.R + m, l + maxW)));
        if ((_edges & 4) != 0) t = Math.Clamp(t + dy, Math.Min(Math.Max(wa.T - m, b - maxH), b - minH), b - minH);
        if ((_edges & 8) != 0) b = Math.Clamp(b + dy, t + minH, Math.Max(t + minH, Math.Min(wa.B + m, t + maxH)));
        SetWindowPos(Hwnd, 0, l, t, r - l, b - t, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private int Px(double dip) => (int)Math.Round(dip * VisualTreeHelper.GetDpi(this).DpiScaleX);

    private static readonly string? TraceFile = Environment.GetEnvironmentVariable("PULSO_WIDGET_TRACE");
    private static void Tr(string m) { if (TraceFile is not null) System.IO.File.AppendAllText(TraceFile, $"{DateTime.Now:HH:mm:ss.fff} {m}\n"); }

    private void EndDrag()
    {
        if (!_dragging) return;
        var edges = _edges;
        _dragging = false; _edges = 0;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!_moved) return;
        // resized while on an edge: still against it keeps the strip (now of the new size), pulled off it floats
        if (edges != 0 && _set.Dock is { } dock)
        {
            var r = Now();
            var wa = BaseWork(MonitorFromWindow(Hwnd, 2));
            bool spans = dock is 1 or 3 ? Math.Abs(r.L - wa.L) <= 2 && Math.Abs(r.R - wa.R) <= 2 : Math.Abs(r.T - wa.T) <= 2 && Math.Abs(r.B - wa.B) <= 2;
            bool against = dock switch { 0 => Math.Abs(r.L - wa.L) <= 2, 1 => Math.Abs(r.T - wa.T) <= 2, 2 => Math.Abs(r.R - wa.R) <= 2, _ => Math.Abs(r.B - wa.B) <= 2 };
            if (spans && against) DockTo(dock, r); else Undock(true);
        }
        Save(); UpdateHz();
    }

    /// <summary>Times the animations to the refresh rate of the screen the widget is on (a 240 Hz main screen, a 60 Hz second one).</summary>
    private unsafe void UpdateHz()
    {
        var mi = stackalloc int[26]; // MONITORINFOEXW: 40 bytes, then the device name (32 UTF-16 chars)
        mi[0] = 104;
        if (GetMonitorInfoW(MonitorFromWindow(Hwnd, 2), mi) == 0) return;
        var name = new string((char*)(mi + 10));
        var dm = stackalloc byte[220]; // DEVMODEW
        new Span<byte>(dm, 220).Clear();
        *(short*)(dm + 68) = 220;
        if (EnumDisplaySettingsW(name, -1, dm) == 0) return;
        var hz = *(int*)(dm + 184);
        Tr($"screen {name} {hz} Hz");
        if (hz > 1) Motion.SetHz(hz);
    }

    /// <summary>Largest size: the screen's work area (the full view can take half the screen, or all of a second one).
    /// Maximise and minimise requests are refused.</summary>
    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x24, WM_SYSCOMMAND = 0x112, SC_MAXIMIZE = 0xF030, SC_MINIMIZE = 0xF020;
        if (msg == 0x7E) UpdateHz(); // WM_DISPLAYCHANGE
        // WPF takes WS_EX_LAYERED off any window it did not create transparent (HwndTarget, WM_STYLECHANGING): kept on
        // while the widget is see-through, so the whole-window alpha holds.
        if (msg == 0x7C && (int)wParam == -20 && _seeThrough) // WM_STYLECHANGING, GWL_EXSTYLE
        {
            Marshal.WriteInt32(lParam, 4, Marshal.ReadInt32(lParam, 4) | 0x80000 | (_passClicks ? 0x20 : 0)); // STYLESTRUCT.styleNew |= WS_EX_LAYERED (and TRANSPARENT)
            handled = true;
            return 0;
        }
        if (msg == 0x312 && (int)wParam == HotkeyId) { OnMarkKey(); handled = true; return 0; } // WM_HOTKEY
        if (TrayMessage(msg, lParam)) { handled = true; return 0; }
        if (AppBarMessage(msg, wParam)) { handled = true; return 0; }
        if (msg == 0x3 && TraceFile is not null) { var m = Now(); Tr($"moved to {m.L},{m.T},{m.R},{m.B}"); } // WM_MOVE
        if (msg == WM_GETMINMAXINFO && !_placing)
        {
            var wa = BaseWork(MonitorFromWindow(hwnd, 2));
            var m = 2 * Px(Margin0);
            Marshal.WriteInt32(lParam, 32, wa.R - wa.L + m);
            Marshal.WriteInt32(lParam, 36, wa.B - wa.T + m);
        }
        else if (msg == WM_SYSCOMMAND && ((int)wParam & 0xFFF0) is SC_MAXIMIZE or SC_MINIMIZE) handled = true;
        return 0;
    }

    /// <summary>Back to the default size, top right of the screen it is on.</summary>
    private void ResetSize() => Unseen(ResetSizeNow);

    private void ResetSizeNow()
    {
        Undock(true);
        var wa = WorkAreaPx(MonitorFromWindow(Hwnd, 2));
        var k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)(Settings.DefaultWidth * k), h = (int)(Settings.DefaultHeight * k), m = Px(Margin0);
        SetWindowPos(Hwnd, 0, wa.R - w + m - (int)(16 * k), wa.T - m + (int)(16 * k), w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        Save();
    }

    private Rc? _beforeFill;
    private int? _beforeFillDock;

    /// <summary>Whether it fills the work area of its screen (its own strip counted as free).</summary>
    private bool Filled() => Hwnd != 0 && Same(Now(), BaseWork(MonitorFromWindow(Hwnd, 2)));

    /// <summary>The double click: fills the screen it is on, as a maximised window would; again, back where it was (on its
    /// edge again if it was kept there). Filled some other way, back to the dashboard's size.</summary>
    private void ToggleFill() => Unseen(ToggleFillNow);

    private void ToggleFillNow()
    {
        var wa = BaseWork(MonitorFromWindow(Hwnd, 2));
        var now = Now();
        if (Same(now, wa))
        {
            if (_beforeFill is { } b && !Same(b, wa))
            {
                SetWindowPos(Hwnd, 0, b.L, b.T, b.R - b.L, b.B - b.T, SWP_NOZORDER | SWP_NOACTIVATE);
                if (_beforeFillDock is { } edge) DockTo(edge, b);
            }
            else FullSize();
            _beforeFill = null; _beforeFillDock = null;
        }
        else
        {
            _beforeFill = now; _beforeFillDock = _appBar ? _set.Dock : null;
            SetWindowPos(Hwnd, 0, wa.L, wa.T, wa.R - wa.L, wa.B - wa.T, SWP_NOZORDER | SWP_NOACTIVATE);
            Undock(true);
        }
        Save();
        UpdateHz();
        (_current as SettingsView)?.Placed();
    }

    /// <summary>The dashboard's page at its own size: 1680 × 800 on a landscape screen (fewer if it is smaller), most of a
    /// portrait one; kept where it is as far as the screen allows.</summary>
    private void FullSize() => Unseen(FullSizeNow);

    private void FullSizeNow()
    {
        Undock(true);
        var wa = WorkAreaPx(MonitorFromWindow(Hwnd, 2));
        var k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int waW = wa.R - wa.L, waH = wa.B - wa.T, edge = (int)(16 * k);
        int w, h;
        if (waH > waW) { w = waW - 2 * edge; h = Math.Min(waH - 2 * edge, (int)(w * 1.45)); }
        else { w = Math.Min(waW - 2 * edge, (int)(1680 * k)); h = Math.Min(waH - 2 * edge, (int)(800 * k)); }
        GetWindowRect(Hwnd, out var r);
        int x = Math.Clamp(r.L, wa.L + edge, Math.Max(wa.L + edge, wa.R - w - edge)), y = Math.Clamp(r.T, wa.T + edge, Math.Max(wa.T + edge, wa.B - h - edge));
        SetWindowPos(Hwnd, 0, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
        Save();
        UpdateHz();
    }

    private static unsafe Rc WorkAreaPx(nint monitor)
    {
        var info = stackalloc int[10];
        info[0] = 40;
        if (monitor == 0 || GetMonitorInfoW(monitor, info) == 0) return new Rc { L = 0, T = 0, R = 1920, B = 1080 };
        return new Rc { L = info[5], T = info[6], R = info[7], B = info[8] }; // rcWork
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rc { public int L, T, R, B; }
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Pt p);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out Rc r);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(Pt p, uint flags);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] private static unsafe partial int GetMonitorInfoW(nint monitor, int* info);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static unsafe partial int EnumDisplaySettingsW(string device, int mode, byte* devMode);
    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint hwnd, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);
}
