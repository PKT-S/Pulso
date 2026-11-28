using System.Runtime.InteropServices;

namespace Pulso.Agent.Games;

/// <summary>
/// What was over the game when Windows changed how it shows it. Independent flip (the game alone on the screen) stops
/// as soon as any visible window overlaps the game on its monitor: an overlay, a notification, a tooltip, a volume
/// indicator. At each change the windows above the game in Z-order, on its monitor, are listed (program and window
/// class only, never titles), marking the ones that were not there at the previous change (or now cover more of it).
/// </summary>
public static partial class Covers
{
    public sealed record Win(string Exe, string Class, bool Topmost, bool Layered, bool ClickThrough, double Cover, bool New);
    public sealed record Snapshot(int Mode, string GameClass, bool GameFillsMonitor, List<Win> Above);

    private static readonly object Lock = new();
    private static Dictionary<nint, double> _last = [];
    private static int _lastPid;

    /// <summary>The windows over the game's window now; null if the game has no foreground window.</summary>
    public static Snapshot? Take(int gamePid, int mode)
    {
        lock (Lock) return TakeLocked(gamePid, mode);
    }

    private static Snapshot? TakeLocked(int gamePid, int mode)
    {
        if (gamePid != _lastPid) { _last = []; _lastPid = gamePid; } // a new game: every window counts as new at its first change
        var game = Win32.GetForegroundWindow();
        if (game == 0 || Win32.GetWindowThreadProcessId(game, out var fp) == 0 || fp != gamePid) return null;
        var mi = new Win32.MonitorInfo { Size = Marshal.SizeOf<Win32.MonitorInfo>() };
        if (!Win32.GetMonitorInfo(Win32.MonitorFromWindow(game, 2), ref mi)) return null;
        var mon = mi.Monitor;
        double monArea = (double)(mon.Right - mon.Left) * (mon.Bottom - mon.Top);
        var g = Bounds(game);
        var fills = g.Left <= mon.Left && g.Top <= mon.Top && g.Right >= mon.Right && g.Bottom >= mon.Bottom;

        var above = new List<Win>();
        var seen = new Dictionary<nint, double>();
        var names = new Dictionary<uint, string>();
        var h = GetTopWindow(0);
        for (var i = 0; h != 0 && h != game && i < 4000; i++, h = GetWindow(h, 2 /* GW_HWNDNEXT */))
        {
            if (!IsWindowVisible(h) || IsIconic(h) || Cloaked(h)) continue;
            var r = Bounds(h);
            int w = Math.Min(r.Right, mon.Right) - Math.Max(r.Left, mon.Left), ht = Math.Min(r.Bottom, mon.Bottom) - Math.Max(r.Top, mon.Top);
            if (w <= 0 || ht <= 0) continue;
            var cover = Math.Round(w * (double)ht / monArea, 4);
            seen[h] = cover;
            if (above.Count >= 16) continue;
            Win32.GetWindowThreadProcessId(h, out var pid);
            if (!names.TryGetValue(pid, out var exe))
                names[pid] = exe = Win32.ImagePath((int)pid) is { } p ? Path.GetFileName(p) : pid == 4 ? "System" : "?";
            var ex = (long)GetWindowLongPtr(h, -20 /* GWL_EXSTYLE */);
            above.Add(new Win(exe, ClassOf(h), (ex & 0x8) != 0, (ex & 0x80000) != 0, (ex & 0x20) != 0,
                cover, !_last.TryGetValue(h, out var before) || cover > before + 0.001));
        }
        _last = seen;
        return new Snapshot(mode, ClassOf(game), fills, above);
    }

    private static unsafe string ClassOf(nint h)
    {
        var buf = stackalloc char[128];
        var n = GetClassName(h, buf, 128);
        return n > 0 ? new string(buf, 0, n) : "";
    }

    /// <summary>The visible rectangle (without the invisible resize borders, which reach into the next monitor).</summary>
    private static unsafe Win32.Rect Bounds(nint h)
    {
        Win32.Rect r;
        if (DwmGetWindowAttribute(h, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, &r, (uint)sizeof(Win32.Rect)) == 0) return r;
        return Win32.GetWindowRect(h, out r) ? r : default;
    }

    private static unsafe bool Cloaked(nint h)
    {
        int c = 0;
        return DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, &c, sizeof(int)) == 0 && c != 0;
    }

    [LibraryImport("user32.dll")] private static partial nint GetTopWindow(nint parent);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint h, uint cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint h, int index);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")] private static unsafe partial int GetClassName(nint h, char* name, int max);
    [LibraryImport("dwmapi.dll")] private static unsafe partial int DwmGetWindowAttribute(nint h, uint attr, void* value, uint size);
}
