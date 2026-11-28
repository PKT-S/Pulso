using System.Runtime.InteropServices;
using System.Windows;

namespace Pulso.Widget;

/// <summary>
/// Placed on a half of the screen (or a third against an edge), the widget keeps that part to itself the way the taskbar
/// does: it registers as an app bar, Windows takes its strip out of the work area, and maximised windows (now and later)
/// keep to the rest. Moving it by hand, picking a part that is not against an edge or closing it gives the space back.
/// </summary>
public sealed partial class WidgetWindow
{
    private const int AppBarMsg = 0x8050; // WM_APP + 0x50: Explorer's notes about the app bars
    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    private const int ABN_POSCHANGED = 1;
    private static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private bool _appBar, _docking;
    private nint _barHwnd; // kept for the exit handler, which runs off the window's thread
    private Rc _dockRc;
    private Rc _want; // the strip picked, in pixels

    /// <summary>The edge a part of the screen lies along its whole length (0 left, 1 top, 2 right, 3 bottom), or null:
    /// quarters, the middle third, the whole screen and the corners float.</summary>
    private static int? EdgeOf(Zone z)
    {
        const double e = 0.001;
        if (z.Corner) return null;
        bool wide = z.X < e && z.W > 1 - e, tall = z.Y < e && z.H > 1 - e;
        if (wide && tall) return null;
        if (wide) return z.Y < e ? 1 : z.Y + z.H > 1 - e ? 3 : null;
        if (tall) return z.X < e ? 0 : z.X + z.W > 1 - e ? 2 : null;
        return null;
    }

    /// <summary>Keeps <paramref name="r"/> along <paramref name="edge"/> as an app bar (when «Apartar las ventanas» is on)
    /// and puts the window where Windows allows it (another bar may already be there).</summary>
    private void DockTo(int edge, Rc r)
    {
        _set.Dock = edge;
        _want = r;
        if (!_set.MakeRoom || Hwnd == 0 || Program.Demo) return;
        _barHwnd = Hwnd;
        if (!_appBar)
        {
            var abd = Bar();
            abd.Callback = AppBarMsg;
            if (SHAppBarMessage(ABM_NEW, ref abd) == 0) { Tr("appbar: refused"); return; }
            _appBar = true;
            _dockRc = default;
            AppDomain.CurrentDomain.ProcessExit -= OnExitUndock;
            AppDomain.CurrentDomain.ProcessExit += OnExitUndock;
        }
        Hold();
    }

    /// <summary>Asks Windows for the strip that was picked (<see cref="_want"/>, on the edge in the settings) and keeps the
    /// one it allows. Always from the picked strip, never from where the window happens to be: asking again changes
    /// nothing unless another bar or the taskbar really moved.</summary>
    private void Hold()
    {
        if (!_appBar || _set.Dock is not { } edge) return;
        var r = _want;
        int thick = edge is 1 or 3 ? r.B - r.T : r.R - r.L;
        var abd = Bar(); abd.Edge = (uint)edge; abd.Rc = r;
        SHAppBarMessage(ABM_QUERYPOS, ref abd);
        switch (edge) // Windows moved the inner edge to keep clear of other bars: our thickness from there
        {
            case 0: abd.Rc.R = abd.Rc.L + thick; break;
            case 1: abd.Rc.B = abd.Rc.T + thick; break;
            case 2: abd.Rc.L = abd.Rc.R - thick; break;
            default: abd.Rc.T = abd.Rc.B - thick; break;
        }
        Tr($"appbar edge={edge} want {r.L},{r.T},{r.R},{r.B} -> {abd.Rc.L},{abd.Rc.T},{abd.Rc.R},{abd.Rc.B}");
        if (!Same(abd.Rc, _dockRc) || _dockRc.R == _dockRc.L)
        {
            SHAppBarMessage(ABM_SETPOS, ref abd);
            _dockRc = abd.Rc;
        }
        if (!Same(Now(), _dockRc))
        {
            _docking = true;
            try { SetWindowPos(Hwnd, 0, _dockRc.L, _dockRc.T, _dockRc.R - _dockRc.L, _dockRc.B - _dockRc.T, SWP_NOZORDER | SWP_NOACTIVATE); }
            finally { _docking = false; }
            (_current as SettingsView)?.Placed();
        }
    }

    /// <summary>Gives the space back; <paramref name="forget"/> also drops the edge (moved by hand, or another part).</summary>
    private void Undock(bool forget)
    {
        if (forget) _set.Dock = null;
        if (!_appBar) return;
        _appBar = false;
        var abd = Bar();
        SHAppBarMessage(ABM_REMOVE, ref abd);
        Tr("appbar removed");
    }

    private void OnExitUndock(object? sender, EventArgs e) => Undock(false);

    /// <summary>At start: back on its edge if it was left there (and the window is still against it).</summary>
    private void Redock()
    {
        if (_set.Dock is not { } edge || !_set.MakeRoom) return;
        GetWindowRect(Hwnd, out var r);
        var wa = WorkAreaPx(MonitorFromWindow(Hwnd, 2));
        bool against = edge switch { 0 => Math.Abs(r.L - wa.L) <= 2, 1 => Math.Abs(r.T - wa.T) <= 2, 2 => Math.Abs(r.R - wa.R) <= 2, _ => Math.Abs(r.B - wa.B) <= 2 };
        if (against) DockTo(edge, r); else _set.Dock = null;
    }

    /// <summary>«Apartar las ventanas maximizadas» switched on or off.</summary>
    private void SetMakeRoom(bool on)
    {
        _set.MakeRoom = on;
        if (!on) Undock(false);
        else if (_set.Dock is { } edge) DockTo(edge, _want.R > _want.L ? _want : Now());
        Save();
    }

    /// <summary>Explorer's notes: another bar or the taskbar moved (keep our strip), or Explorer restarted (register again).</summary>
    private bool AppBarMessage(int msg, nint wParam)
    {
        if (msg == AppBarMsg)
        {
            Tr($"appbar note {(int)wParam}");
            if ((int)wParam == ABN_POSCHANGED && _appBar && !_docking) Dispatcher.InvokeAsync(Hold);
            return true;
        }
        if (TaskbarCreated != 0 && msg == (int)TaskbarCreated && _set.Dock is { } edge)
        {
            _appBar = false;
            Dispatcher.InvokeAsync(() => { if (_set.Dock == edge) DockTo(edge, _want.R > _want.L ? _want : Now()); });
            return true;
        }
        if (msg == 0x2) Undock(false); // WM_DESTROY
        return false;
    }

    /// <summary>The work area as if this widget held no strip: what its own pictures and limits are measured against.</summary>
    private Rc Unreserved(Rc work, Rc bounds)
    {
        if (!_appBar || _dockRc.L < bounds.L || _dockRc.R > bounds.R || _dockRc.T < bounds.T || _dockRc.B > bounds.B) return work;
        switch (_set.Dock)
        {
            case 0: work.L = Math.Min(work.L, _dockRc.L); break;
            case 1: work.T = Math.Min(work.T, _dockRc.T); break;
            case 2: work.R = Math.Max(work.R, _dockRc.R); break;
            case 3: work.B = Math.Max(work.B, _dockRc.B); break;
        }
        return work;
    }

    /// <summary>Test aid: PULSO_WIDGET_TEST_PLACE="1:Mitad de arriba;full;2:Mitad de abajo;…" places the widget step by
    /// step (screen number and part, «full» for the double click, «float» for the default size), 3 s apart, and
    /// traces every screen's work area after each step. Moves real windows: only with PULSO_WIDGET_TRACE set.</summary>
    private async void TestPlace()
    {
        if (TraceFile is null || Environment.GetEnvironmentVariable("PULSO_WIDGET_TEST_PLACE") is not { } steps) return;
        await Task.Delay(3000);
        TraceAreas("start");
        foreach (var step in steps.Split(';'))
        {
            if (step == "full") ToggleFill();
            else if (step == "float") ResetSize();
            else if (step.Split(':') is [var n, var name])
            {
                var screens = Screens().Select(x => x with { Work = Unreserved(x.Work, x.Bounds) }).ToList();
                var sc = screens[int.Parse(n) - 1];
                Place(sc, Zones(sc).First(z => z.Name == name));
            }
            await Task.Delay(StepMs);
            TraceAreas(step);
        }
    }

    private static readonly int StepMs = int.TryParse(Environment.GetEnvironmentVariable("PULSO_WIDGET_TEST_STEP_MS"), out var ms) ? ms : 3000;

    private void TraceAreas(string after)
    {
        var r = Now();
        Tr($"--- after {after}: window {r.L},{r.T},{r.R},{r.B} appbar={_appBar} dock={_set.Dock}");
        foreach (var s in Screens()) Tr($"    screen {s.Bounds.L},{s.Bounds.T},{s.Bounds.R},{s.Bounds.B} work {s.Work.L},{s.Work.T},{s.Work.R},{s.Work.B}");
    }

    /// <summary>The work area of a monitor, with this widget's own strip given back.</summary>
    private unsafe Rc BaseWork(nint monitor)
    {
        var info = stackalloc int[10];
        info[0] = 40;
        if (monitor == 0 || GetMonitorInfoW(monitor, info) == 0) return WorkAreaPx(monitor);
        return Unreserved(new Rc { L = info[5], T = info[6], R = info[7], B = info[8] }, new Rc { L = info[1], T = info[2], R = info[3], B = info[4] });
    }

    private Rc Now() { GetWindowRect(Hwnd, out var r); return r; }

    private AppBarData Bar() => new() { Size = (uint)Marshal.SizeOf<AppBarData>(), Hwnd = _barHwnd };

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Hwnd;
        public uint Callback, Edge;
        public Rc Rc;
        public nint Param;
    }

    [LibraryImport("shell32.dll")] private static partial nuint SHAppBarMessage(uint msg, ref AppBarData data);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessageW(string name);
}
