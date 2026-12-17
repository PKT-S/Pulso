using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pulso.Widget;

/// <summary>
/// The pages beside «En vivo» (Análisis, a session, a comparison) and the switch between them. On «En vivo» the window
/// is the widget (on top, never takes focus, out of Alt+Tab); on any other page it behaves like an ordinary window
/// (taskbar, Alt+Tab, keyboard, not on top), because those pages are read with the mouse, outside the game.
/// </summary>
public sealed partial class WidgetWindow : INav, ISettingsHost
{
    private enum PageKind { Live, Analysis, Session, Picker, Compare, Welcome, Settings, Detail }
    private bool _welcomeShown;
    private PageKind _page = PageKind.Live;
    private readonly Grid _app = new();          // the page shown in the full view, scaled with the window
    private readonly TipLayer _tips = new();
    private readonly NavTabs _tabs = new();        // «En vivo» / «Análisis» / «Ajustes», as the dashboard's rail buttons
    private AnalysisView? _analysis;
    private Page? _current;
    /// <summary>The screens behind the current one, newest on top: «atrás» (the arrow, Esc, the mouse's back button) goes
    /// back one at a time. The tabs (En vivo, Análisis, Ajustes) start it again.</summary>
    private readonly Stack<(PageKind Kind, Page? Page)> _back = new();
    private bool _interactive;

    private void InitPages()
    {
        TipLayer.Current = _tips;
        _app.LayoutTransform = _fullScale;
        // a tab starts its section again, also from a screen opened inside it (already on the tab's own page: nothing)
        _tabs.Changed += v =>
        {
            if (v == 1) { if (_page != PageKind.Analysis) Analysis(); }
            else if (v == 2) { if (_page != PageKind.Settings) OpenSettings(); }
            else if (_page != PageKind.Live) Live();
        };
        PutTabs(_full.TabsSlot);
        _full.Open += a => Go(new DetailView(this, a), PageKind.Detail);
        // Test aid (with a demo): PULSO_WIDGET_PAGE=analysis | session[:id] | compare opens that page at start.
        if (Program.Demo && Environment.GetEnvironmentVariable("PULSO_WIDGET_PAGE") is { } start)
            Loaded += async (_, _) =>
            {
                await Task.Delay(400);
                if (start == "analysis") { Analysis(); return; }
                if (start == "welcome") { Welcome(); return; }
                if (start == "settings") { OpenSettings(); return; }
                if (start.StartsWith("detail:") && Enum.TryParse<DetailView.Area>(start[7..], true, out var area)) { EnsureFull(); Go(new DetailView(this, area), PageKind.Detail); return; }
                await History.Load();
                var last = History.Sessions.LastOrDefault();
                if (start.StartsWith("session") && last is not null)
                    Session(start.Split(':') is [_, var id] && History.ById(long.Parse(id)) is { } s0 ? s0 : last);
                else if (start == "compare" && History.Sessions.Count > 1) Compare(History.Sessions[^2], last!);
            };
        // Test aid (with a demo): PULSO_WIDGET_SNAP=<file.png> draws the window (or the whole page shown) into that file
        // after PULSO_WIDGET_SNAP_DELAY seconds (9 by default) and closes: no screen capture, so it works off screen.
        if (Program.Demo && Environment.GetEnvironmentVariable("PULSO_WIDGET_SNAP") is { Length: > 0 } snap)
            Loaded += async (_, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("PULSO_WIDGET_SNAP_DELAY"), out var dl) ? dl : 9));
                System.Windows.Media.Imaging.BitmapSource bmp;
                // PULSO_WIDGET_SNAP_PART=menu|place: the right-click menu (and its alerts submenu) or the placement panel,
                // drawn without opening them on screen
                if (Environment.GetEnvironmentVariable("PULSO_WIDGET_SNAP_PART") is { Length: > 0 } part) bmp = SnapPart(part);
                else if (_page != PageKind.Live && _current is { } pg) bmp = pg.Picture();
                else
                {
                    var el = (FrameworkElement)Content;
                    var rt = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rt.Render(el);
                    bmp = rt;
                }
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using (var fs = System.IO.File.Create(snap)) enc.Save(fs);
                Application.Current.Shutdown();
            };
        // Test aid (with a demo): PULSO_WIDGET_TOGGLE=1 switches «En vivo» ↔ «Análisis» every 3 s, as a click on the tabs.
        if (Program.Demo && Environment.GetEnvironmentVariable("PULSO_WIDGET_TOGGLE") == "1")
        {
            var flip = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            flip.Tick += (_, _) => { Tr($"toggle to {(_page == PageKind.Live ? "analysis" : "live")}"); _tabs.Pick(_page == PageKind.Live ? 1 : 0, true); };
            flip.Start();
        }
        PreviewKeyDown += (_, e) =>
        {
            if (_page == PageKind.Live) return;
            // typing in a text box (a session's note): its keys are its own; Esc only leaves it
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            {
                if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); FocusManager.SetFocusedElement(this, this); }
                return;
            }
            if (e.Key == Key.Escape) { e.Handled = true; Back(); return; }
            _current?.Key(e);
        };
        // the mouse's back button, as in a browser
        PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && _page != PageKind.Live) { e.Handled = true; Back(); } };
    }

    private void ShowInApp(UIElement page)
    {
        _tips.Hide();
        foreach (UIElement c in _app.Children.Cast<UIElement>().ToList()) _app.Children.Remove(c);
        _app.Children.Add(page); _app.Children.Add(_tips);
    }

    private void PutTabs(Border slot) { Page.Detach(_tabs); slot.Child = _tabs; }

    /// <summary>The live view: the window goes back to being the widget.</summary>
    public void Live()
    {
        _page = PageKind.Live; _current = null; _back.Clear();
        _tabs.Pick(0, false);
        PutTabs(_full.TabsSlot);
        if (_mode == Mode.Full) ShowInApp(_full);
        Interactive(false);
        Render(_last);
    }

    public void Analysis()
    {
        EnsureFull();
        _analysis ??= new AnalysisView(this);
        _back.Clear();
        Show(_analysis, PageKind.Analysis);
        _analysis.Reload();
        _analysis.Live(_last);
    }

    public void Session(SessionRow s) => Go(new SessionView(this, s), PageKind.Session);

    /// <summary>A screen opened from another: the one it was opened from is remembered for «atrás».</summary>
    private void Go(Page p, PageKind k)
    {
        EnsureFull();
        _back.Push((_page, _current));
        Show(p, k);
    }

    /// <summary>«Cómo funciona Pulso»: what it needs and whether it is in place, what it keeps, the keys. Opens by itself the first time.</summary>
    public void Welcome()
    {
        _welcomeShown = true;
        if (!_set.WelcomeSeen) { _set.WelcomeSeen = true; _set.Save(); } // shown by itself once, however it is left
        Go(new WelcomeView(this, _last, _markKey, Back), PageKind.Welcome);
    }

    /// <summary>«Ajustes»: where the widget goes, the window, the in-game alerts, the fans and the keys.</summary>
    public void OpenSettings()
    {
        EnsureFull();
        _back.Clear();
        Show(new SettingsView(this, this), PageKind.Settings);
    }

    // «Ajustes» changes the window through these
    Settings ISettingsHost.Prefs => _set;
    void ISettingsHost.SavePrefs() => Save();
    FrameworkElement ISettingsHost.PlacePicker(Action placed, double k) => PlacePicker(placed, k);
    void ISettingsHost.SetOpacity(double v, bool keep) { ApplyOpacity(v); _set.Opacity = v; if (keep) Save(); }
    void ISettingsHost.SetMakeRoom(bool on) => SetMakeRoom(on);
    void ISettingsHost.TestAlert() => _toast.Show("GPU a 86 °C: cerca de su límite (aviso de prueba)", Palette.Neg, _set.AlertSeconds);
    void ISettingsHost.OpenPrefsFolder()
    {
        var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso");
        try { System.IO.Directory.CreateDirectory(dir); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false }); }
        catch { /* no Explorer: nothing to open */ }
    }
    // on a page the window is ordinary (not on top); the live view puts it back on top if asked
    void ISettingsHost.SetTopmost(bool on) { _set.Topmost = on; if (!_interactive) Topmost = on; Save(); }
    void ISettingsHost.StartSize() => ResetSize();
    string? ISettingsHost.MarkKey => _markKey;
    CoolerFans.Header[] ISettingsHost.Fans() => _last?.Raw is { } raw && raw.Is() ? CoolerFans.Read(raw.O("cpu")) : [];
    void ISettingsHost.SetFan(string? choice) { _set.CpuFan = CoolerFans.Choice = choice; Save(); Render(_last); }

    /// <summary>Test aid: the menu or the placement panel drawn on the app's ground, off screen.</summary>
    private System.Windows.Media.Imaging.BitmapSource SnapPart(string part)
    {
        var parts = new List<FrameworkElement>();
        if (part == "place")
        {
            GetWindowRect(Hwnd, out var now);
            var screens = Screens();
            for (var i = 0; i < screens.Count; i++) parts.Add(MenuStyle.Panel(PlacerPanel(screens, i, now, _ => { })));
        }
        else
        {
            var menu = MenuStyle.Menu();
            FillMenu(menu);
            parts.Add(menu);
            // each submenu as its own panel beside the menu
            foreach (var sub in menu.Items.OfType<MenuItem>().Where(m => m.Items.Count > 0).ToList())
            {
                var m = MenuStyle.Menu();
                var items = sub.Items.Cast<object>().ToList();
                sub.Items.Clear();
                foreach (var i in items) m.Items.Add(i);
                parts.Add(m);
            }
        }
        // a context menu cannot have a parent: each part is laid out on its own and drawn side by side
        double x = 16, hMax = 0;
        foreach (var p in parts) { p.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); p.Arrange(new Rect(p.DesiredSize)); p.UpdateLayout(); hMax = Math.Max(hMax, p.ActualHeight); }
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Palette.Brush(Palette.Ground), null, new Rect(0, 0, parts.Sum(p => p.ActualWidth + 16) + 16, hMax + 32));
            foreach (var p in parts)
            {
                dc.DrawRectangle(new System.Windows.Media.VisualBrush(p) { Stretch = System.Windows.Media.Stretch.None }, null, new Rect(x, 16, p.ActualWidth, p.ActualHeight));
                x += p.ActualWidth + 16;
            }
        }
        var rt = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling((x) * 2), (int)Math.Ceiling((hMax + 32) * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        rt.Render(dv);
        return rt;
    }

    public void Toast(string text, System.Windows.Media.Color tone, string? action = null, Action? act = null) => _toast.Show(text, tone, 8, action, act);

    public void PickCompare(SessionRow a) => Go(new ComparePicker(this, a), PageKind.Picker);

    public void Compare(SessionRow a, SessionRow b) => Go(new CompareView(this, a, b), PageKind.Compare);

    /// <summary>Back one screen (the arrow, Esc or the mouse's back button). On a tab with nothing behind it: «En vivo».</summary>
    public void Back()
    {
        if (_back.Count == 0) { if (_page != PageKind.Live) Live(); return; }
        var (k, p) = _back.Pop();
        if (k == PageKind.Live || p is null) { Live(); return; }
        Show(p, k);
        (p as AnalysisView)?.Live(_last);
    }

    private void Show(Page p, PageKind k)
    {
        _page = k; _current = p;
        p.CanGoBack = _back.Count > 0;
        // the tabs' own pages light theirs; a screen opened from one keeps its section's tab lit
        if (k == PageKind.Analysis) _tabs.Pick(1, false);
        else if (k == PageKind.Settings) _tabs.Pick(2, false);
        PutTabs(p.TabsSlot);
        if (_mode == Mode.Full) ShowInApp(p);
        p.CacheScale = _scale;
        Interactive(true);
    }

    /// <summary>Big enough for the pages: if the widget is small, it first takes the dashboard's size.</summary>
    private void EnsureFull()
    {
        if (_mode != Mode.Full) FullSize();
    }

    /// <summary>Ordinary window (pages) or widget (live).</summary>
    private void Interactive(bool on)
    {
        if (_interactive == on || Hwnd == 0) return;
        if (on) PassClicks(false); // a page is used with the pointer
        _interactive = on;
        TaskbarButton();
        Topmost = !on && _set.Topmost;
        if (on) { Activate(); Focus(); }
    }

    /// <summary>A taskbar button (and focus, like any window) while a page is open or the widget is minimised; otherwise
    /// it is a widget: no button, out of Alt+Tab, never takes focus.</summary>
    private void TaskbarButton()
    {
        var on = _interactive || _minimized;
        if (on == _button || Hwnd == 0) return;
        _button = on;
        const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        // Not ShowInTaskbar: WPF hides and shows the window again to apply it, which flashes. The style changes in place
        // and the taskbar is told directly.
        var ex = GetWindowLongPtr(Hwnd, GWL_EXSTYLE);
        ex = on ? (ex & ~(nint)(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW)) | WS_EX_APPWINDOW : (ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW) & ~(nint)WS_EX_APPWINDOW;
        SetWindowLongPtr(Hwnd, GWL_EXSTYLE, ex);
        try
        {
            if (Taskbar.Value is { } tb) { if (on) tb.AddTab(Hwnd); else tb.DeleteTab(Hwnd); }
        }
        catch (COMException) { /* no taskbar button: a page is still usable with Alt+Tab */ }
    }

    private static readonly Lazy<ITaskbarList?> Taskbar = new(() =>
    {
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"));
            if (t is null || Activator.CreateInstance(t) is not ITaskbarList list) return null;
            list.HrInit();
            return list;
        }
        catch (COMException) { return null; }
    });

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
    }

    /// <summary>The pages only exist in the full view: when the window gets too small for it, back to live.</summary>
    private void PagesLeftFull()
    {
        if (_page != PageKind.Live) Live();
        foreach (UIElement c in _app.Children.Cast<UIElement>().ToList()) _app.Children.Remove(c);
    }

    private void PagesEnteredFull()
    {
        if (_page == PageKind.Live || _current is null) ShowInApp(_full); else ShowInApp(_current);
    }
}
