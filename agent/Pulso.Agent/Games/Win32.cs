using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Pulso.Agent.Games;

internal static partial class Win32
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    [LibraryImport("user32.dll")] public static partial IntPtr GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetClassName(IntPtr hwnd, [Out] char[] name, int max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [LibraryImport("user32.dll")] public static partial IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [LibraryImport("kernel32.dll")] public static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool CloseHandle(IntPtr h);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] name, ref uint size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(IntPtr process, out uint code);

    private const uint QueryLimited = 0x1000;

    public static (int Pid, bool Fullscreen) Foreground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsPulsoWindow(hwnd)) return (0, false);
        GetWindowThreadProcessId(hwnd, out var pid);
        var full = false;
        if (GetWindowRect(hwnd, out var r))
        {
            var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi))
                full = r.Left <= mi.Monitor.Left && r.Top <= mi.Monitor.Top && r.Right >= mi.Monitor.Right && r.Bottom >= mi.Monitor.Bottom;
        }
        return ((int)pid, full);
    }

    /// <summary>
    /// The widget's own windows. It runs inside dotnet.exe (signed, so Smart App Control lets it start), so its exe
    /// name says nothing; WPF names its window class after the app, "HwndWrapper[Pulso.Widget;;guid]". Without this a
    /// widget in front counts as a game and Pulso measures itself. A window that fakes the class only gets ignored.
    /// </summary>
    private static bool IsPulsoWindow(IntPtr hwnd)
    {
        var buf = new char[256];
        var n = GetClassName(hwnd, buf, buf.Length);
        return n > 0 && new string(buf, 0, n).StartsWith("HwndWrapper[Pulso.Widget;", StringComparison.Ordinal);
    }

    /// <summary>Full exe path; works for elevated / protected game processes with limited query rights.</summary>
    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(QueryLimited, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            return QueryFullProcessImageName(h, 0, buf, ref size) ? new string(buf, 0, (int)size) : null;
        }
        finally { CloseHandle(h); }
    }

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    /// <summary>When the process started (FILETIME), or null when it cannot be asked. With the PID it names one
    /// process: Windows reuses PIDs, never the pair.</summary>
    public static long? StartTime(int pid)
    {
        var h = OpenProcess(QueryLimited, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try { return GetProcessTimes(h, out var created, out _, out _, out _) ? created : null; }
        finally { CloseHandle(h); }
    }

    public static bool IsAlive(int pid)
    {
        var h = OpenProcess(QueryLimited, false, (uint)pid);
        if (h == IntPtr.Zero)
        {
            // Sandboxed or anti-cheat-protected processes refuse even limited access: fall back to the
            // process list, which needs no rights on the process itself.
            try { using var p = Process.GetProcessById(pid); return !p.HasExitedSafe(); }
            catch (ArgumentException) { return false; }
        }
        try { return GetExitCodeProcess(h, out var code) && code == 259; } // STILL_ACTIVE
        finally { CloseHandle(h); }
    }

    private static bool HasExitedSafe(this Process p)
    {
        try { return p.HasExited; } catch { return false; } // access denied: it is listed, so it is running
    }

    public static string FriendlyName(string exe, string? path)
    {
        if (KnownGames.TryGetValue(exe.ToLowerInvariant(), out var known)) return known;
        if (path is not null)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                foreach (var cand in new[] { v.ProductName, v.FileDescription })
                {
                    var c = cand?.Trim();
                    if (!string.IsNullOrEmpty(c) && c.Length > 2 && !Generic.Any(g => c.Contains(g, StringComparison.OrdinalIgnoreCase))) return c;
                }
            }
            catch { /* no version info */ }
        }
        // an engine's build name, without its platform and build suffixes (SandFall-Win64-Shipping → SandFall)
        var bare = Path.GetFileNameWithoutExtension(exe);
        foreach (var suffix in new[] { "-Win64-Shipping", "-WinGDK-Shipping", "-Win64-Test", "-Shipping", "-Win64", "_Win64", "_x64" })
            if (bare.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && bare.Length > suffix.Length + 1) return bare[..^suffix.Length];
        return bare;
    }

    private static readonly string[] Generic = ["Unreal Engine", "UnrealGame", "Unity", "Launcher", "Shipping", "BootstrapPackagedGame"];

    public static readonly Dictionary<string, string> KnownGames = new()
    {
        ["cs2.exe"] = "Counter-Strike 2",
        ["cyberpunk2077.exe"] = "Cyberpunk 2077",
        ["bg3.exe"] = "Baldur's Gate 3",
        ["bg3_dx11.exe"] = "Baldur's Gate 3",
        ["helldivers2.exe"] = "Helldivers 2",
        ["forzahorizon5.exe"] = "Forza Horizon 5",
        ["eldenring.exe"] = "Elden Ring",
        ["valorant-win64-shipping.exe"] = "Valorant",
        ["r5apex.exe"] = "Apex Legends",
        ["r5apex_dx12.exe"] = "Apex Legends",
        ["fortniteclient-win64-shipping.exe"] = "Fortnite",
        ["leagueoflegends.exe"] = "League of Legends",
        ["league of legends.exe"] = "League of Legends",
        ["rocketleague.exe"] = "Rocket League",
        ["overwatch.exe"] = "Overwatch 2",
        ["dota2.exe"] = "Dota 2",
        ["rdr2.exe"] = "Red Dead Redemption 2",
        ["gta5.exe"] = "Grand Theft Auto V",
        ["gta5_enhanced.exe"] = "Grand Theft Auto V",
        ["witcher3.exe"] = "The Witcher 3",
        ["starfield.exe"] = "Starfield",
        ["minecraft.windows.exe"] = "Minecraft",
        ["eurotrucks2.exe"] = "Euro Truck Simulator 2",
        ["marvel-win64-shipping.exe"] = "Marvel Rivals",
        ["cod.exe"] = "Call of Duty",
        ["cod24-cod.exe"] = "Call of Duty",
    };

    /// <summary>Apps that present frames but are not games.</summary>
    public static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "dwm.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "brave.exe", "vivaldi.exe",
        "discord.exe", "spotify.exe", "code.exe", "devenv.exe", "rider64.exe", "steamwebhelper.exe", "steam.exe", "epicgameslauncher.exe",
        "battle.net.exe", "eadesktop.exe", "galaxyclient.exe", "ms-teams.exe", "teams.exe", "slack.exe", "obs64.exe", "vlc.exe",
        "mpc-hc64.exe", "presentmon.exe", "pulso.agent.exe", "pulso.widget.exe", "applicationframehost.exe", "textinputhost.exe", "searchhost.exe",
        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "lockapp.exe", "windowsterminal.exe", "conhost.exe",
        "nvidia overlay.exe", "nvidia app.exe", "radeonsoftware.exe", "msedgewebview2.exe", "photos.exe", "notepad.exe", "<unknown>",
    };
}
