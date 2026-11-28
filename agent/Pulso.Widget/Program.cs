using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;

namespace Pulso.Widget;

public static class Program
{
    /// <summary>PULSO_WIDGET_DEMO is set: a test aid, which never saves the user's settings.</summary>
    public static readonly bool Demo = Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO") is { Length: > 0 };
    /// <summary>PULSO_WIDGET_DEMO_ID: lets several demos run side by side (letters and digits only).</summary>
    private static readonly string DemoId = new((Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_ID") ?? "").Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
    /// <summary>Opened from the Start menu: start the agent too if it is not running.</summary>
    public static bool StartAgent { get; private set; }
    /// <summary>Set by a second launch: the open widget comes forward.</summary>
    public static EventWaitHandle? ShowSignal { get; private set; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);

    [STAThread]
    public static int Main(string[] args)
    {
        // Off the V-Cache CCD the game runs on: the widget never takes a core or cache from it.
        OffVcache.Apply();
        // Drawn by the GPU: the animations run at the screen's refresh rate, as on the dashboard, and the CPU only builds
        // what changed. PULSO_WIDGET_SOFTWARE=1 draws on the CPU instead (fine for still pictures, slow for motion).
        if (Environment.GetEnvironmentVariable("PULSO_WIDGET_SOFTWARE") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        // Test aid: --render out.png 380x260 draws the widget off-screen with live data into a PNG and exits.
        var ri = Array.IndexOf(args, "--render");
        if (ri >= 0 && args.Length > ri + 2)
        {
            var wh = args[ri + 2].Split('x');
            var app0 = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var win = new WidgetWindow(preview: true) { Width = double.Parse(wh[0]), Height = double.Parse(wh[1]), Left = -20000, Top = -20000 };
            win.Loaded += async (_, _) => { await Task.Delay(3000); win.RenderTo(args[ri + 1]); win.Close(); };
            return app0.Run(win);
        }
        StartAgent = args.Contains("--start-agent");
        // One widget at a time (a demo, a test aid, runs beside the real one). Opened again (from the Start menu), the
        // open one is told to come forward, with the right to take the foreground that this launch was given.
        using var single = new Mutex(true, Demo ? @"Local\Pulso.Widget.Demo" + DemoId : @"Local\Pulso.Widget", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Demo ? @"Local\Pulso.Widget.Demo.Show" + DemoId : @"Local\Pulso.Widget.Show");
        if (!first) { AllowSetForegroundWindow(-1); show.Set(); return 0; }
        ShowSignal = show;
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new WidgetWindow());
    }
}

/// <summary>Position, size and options, kept per user in %LOCALAPPDATA%\Pulso\widget.json.</summary>
/// <summary>Changed only to get a build Smart App Control lets load (it judges each new DLL on its own).</summary>
internal static class Build { public static readonly int BuildSalt = 10; }

public sealed class Settings
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public const double DefaultWidth = 440, DefaultHeight = 500;
    public double Width { get; set; } = DefaultWidth;
    public double Height { get; set; } = DefaultHeight;
    public double Opacity { get; set; } = 1;
    public bool Topmost { get; set; } = true;
    public bool Locked { get; set; }
    public bool Alerts { get; set; } = true;
    /// <summary>In-game alerts: GPU and CPU temperature limits (°C; 0 = never), and the kinds switched off.</summary>
    public int AlertGpuTemp { get; set; } = 85;
    public int AlertCpuTemp { get; set; } = 88;
    public List<string> AlertsOff { get; set; } = [];
    /// <summary>The first-run page has been shown once (it then only opens from the menu).</summary>
    public bool WelcomeSeen { get; set; }
    /// <summary>The Monday of the last week summarised ("yyyy-MM-dd").</summary>
    public string? WeeklyDone { get; set; }
    /// <summary>Which motherboard header is the CPU cooler's fans: null picks by itself, "pump" shows the pump alone.</summary>
    public string? CpuFan { get; set; }

    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso", "widget.json");
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static Settings Load()
    {
        // Test aid: PULSO_WIDGET_RECT=x,y,w,h places the widget there (with a demo).
        if (Program.Demo && Environment.GetEnvironmentVariable("PULSO_WIDGET_RECT")?.Split(',') is [var x, var y, var w, var h])
            return new() { Left = double.Parse(x), Top = double.Parse(y), Width = double.Parse(w), Height = double.Parse(h) };
        try
        {
            var fi = new FileInfo(File);
            if (fi.Exists && fi.Length < 4096 && !fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File), Json) ?? new();
        }
        catch { /* corrupt: defaults */ }
        return new();
    }

    public void Save()
    {
        if (Program.Demo) return;
        // Never write to a user folder while elevated (the widget is meant to run as the normal user anyway).
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Json));
        }
        catch { /* not important */ }
    }
}
