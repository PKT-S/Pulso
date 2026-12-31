using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// «Minimizar»: the widget goes to the taskbar, where (only while it is away) it has a button that brings it back as it
/// was, or (chosen in «Ajustes») to the hidden icons by the clock, where a click on Pulso's icon does; opening Pulso
/// again from the Start menu does too. A strip kept against an edge is given back meanwhile, so
/// maximised windows get the whole screen, and taken again on return. Windows' own minimise (Win+M, the system menu)
/// is still refused: only the button and the menu put it away.
/// </summary>
public sealed partial class WidgetWindow
{
    private bool _minimized, _tray, _button;
    // the small views have no tabs: the button sits at the end of their header, bar or band instead (Relayout)
    private readonly Border _minBtn = new() { ToolTip = "Minimizar" };
    private readonly Viewbox _minIcon = new();

    private void InitMinimize()
    {
        var icon = new Path
        {
            Data = Geometry.Parse("M6 12h12"), Stroke = Palette.Brush(Palette.Muted), StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        };
        var art = new Canvas { Width = 24, Height = 24 };
        art.Children.Add(icon);
        _minIcon.Child = art;
        _minBtn.Child = _minIcon;
        _minBtn.BorderBrush = Palette.Brush(Palette.Muted, 0.25); _minBtn.BorderThickness = new Thickness(1);
        _minBtn.Background = Brushes.Transparent;
        _minBtn.MouseEnter += (_, _) => { icon.Stroke = Palette.Brush(Palette.Text); _minBtn.Background = Palette.Brush(Palette.Muted, 0.12); };
        _minBtn.MouseLeave += (_, _) => { icon.Stroke = Palette.Brush(Palette.Muted); _minBtn.Background = Brushes.Transparent; };
        Press.Click(_minBtn, PutAway);
        _tabs.Minimize += PutAway;
    }

    /// <summary>The small views' button at this scale, placed by Relayout (the full view has it beside its tabs).</summary>
    private Border MinButton(double s, Thickness margin, VerticalAlignment v = VerticalAlignment.Center)
    {
        _minBtn.Width = _minBtn.Height = 26 * s;
        _minBtn.CornerRadius = new CornerRadius(7 * s);
        _minIcon.Width = _minIcon.Height = 16 * s;
        _minBtn.Margin = margin; _minBtn.VerticalAlignment = v;
        return _minBtn;
    }

    /// <summary>«Minimizar»: to the taskbar or to the hidden icons, as chosen in «Ajustes».</summary>
    private void PutAway()
    {
        if (_minimized || _tray || _preview || Hwnd == 0) return;
        Undock(false); // the edge stays in the settings: Redock takes the strip again on return
        if (_set.MinimizeToTray && AddTrayIcon())
        {
            Tr("to the tray");
            _tray = true;
            Hide();
            Seen(false);
            return;
        }
        Tr("minimize");
        _minimized = true;
        TaskbarButton();
        WindowState = WindowState.Minimized;
        Seen(false);
    }

    /// <summary>Put away, nothing moves and the agent is asked once a second: enough for the alerts and the end of a
    /// session, and for the readings to be up to date when it comes back.</summary>
    private void Seen(bool on)
    {
        Motion.SetAway(!on);
        if (_client is { } c) c.Away = !on;
    }

    /// <summary>Back from the taskbar or the hidden icons (also when Pulso is opened again from the Start menu).</summary>
    private void BringBack()
    {
        if (_minimized) { WindowState = WindowState.Normal; return; } // OnStateChanged does the rest
        if (!_tray) return;
        Tr("back from the tray");
        _tray = false;
        RemoveTrayIcon();
        Seen(true);
        ShowActivated = _interactive; // a widget never takes the focus; a page does
        Show();
        Returned();
    }

    /// <summary>Only a minimise asked for here is kept; never maximised. Back from the taskbar: a widget again.</summary>
    private void OnStateChanged()
    {
        if (WindowState == WindowState.Minimized) { if (!_minimized) WindowState = WindowState.Normal; return; }
        if (WindowState == WindowState.Maximized) { WindowState = WindowState.Normal; return; }
        if (!_minimized) return;
        Tr("restored");
        _minimized = false;
        Seen(true);
        TaskbarButton();
        Returned();
    }

    private void Returned()
    {
        Topmost = false; Topmost = !_interactive && _set.Topmost;
        if (_interactive) Activate();
        Redock();
    }

    // ------------------------------------------------------------------ the hidden icons (notification area)
    private const int TrayMsg = 0x8051; // WM_APP + 0x51: clicks on the icon (0x8050 is the app bar's)
    private const uint NIM_ADD = 0, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private nint _trayIcon;

    private NotifyIconData TrayData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(), hWnd = Hwnd, uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = TrayMsg, hIcon = _trayIcon, szTip = "Pulso",
    };

    private bool AddTrayIcon()
    {
        if (_trayIcon == 0)
        {
            var ico = System.IO.Path.Combine(AppContext.BaseDirectory, "Pulso.ico");
            const int SM_CXSMICON = 49, SM_CYSMICON = 50;
            _trayIcon = LoadImageW(0, ico, 1, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0x10); // IMAGE_ICON, LR_LOADFROMFILE
        }
        var d = TrayData();
        var ok = _trayIcon != 0 && Shell_NotifyIconW(NIM_ADD, ref d);
        if (!ok) Tr("tray icon refused: to the taskbar instead"); // never hidden with no way back
        return ok;
    }

    private void RemoveTrayIcon()
    {
        var d = TrayData();
        Shell_NotifyIconW(NIM_DELETE, ref d);
    }

    /// <summary>The icon's clicks (left: back; right: a small menu), and Explorer restarted (the icon is added again).</summary>
    private bool TrayMessage(int msg, nint lParam)
    {
        if (msg == TrayMsg)
        {
            switch ((int)lParam & 0xFFFF)
            {
                case 0x202: BringBack(); break;        // WM_LBUTTONUP
                case 0x205: TrayMenu(); break;         // WM_RBUTTONUP
            }
            return true;
        }
        if (_tray && TaskbarCreated != 0 && msg == (int)TaskbarCreated) AddTrayIcon(); // and the app bar hears it too
        return false;
    }

    private void TrayMenu()
    {
        var menu = MenuStyle.Menu();
        var show = new MenuItem { Header = "Mostrar Pulso", Icon = MenuStyle.Icon(MenuStyle.Expand) };
        show.Click += (_, _) => BringBack();
        var close = new MenuItem { Header = "Cerrar widget", Icon = MenuStyle.Icon(Icons.Close), Tag = "danger" };
        close.Click += (_, _) => Close();
        menu.Items.Add(show); menu.Items.Add(new Separator()); menu.Items.Add(close);
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private void ForgetTray()
    {
        if (_tray) RemoveTrayIcon();
        if (_trayIcon != 0) { DestroyIcon(_trayIcon); _trayIcon = 0; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint msg, ref NotifyIconData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImageW(nint inst, string name, uint type, int cx, int cy, uint load);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
