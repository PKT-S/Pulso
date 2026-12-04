using System.IO;
using System.Security.Principal;
using System.Windows.Threading;

namespace Pulso.Widget;

/// <summary>
/// Errors the widget did not expect, kept in %LOCALAPPDATA%\Pulso\widget-errores.log so a tester can send them. An
/// error in drawing or layout (one card at a size it was not made for) is written down and the widget keeps running,
/// instead of closing; one that brings the process down is written down on the way out.
/// Like widget.json: only ever written as the ordinary user, never through a link, and kept small.
/// </summary>
public static class Crash
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso");
    public static readonly string File = Path.Combine(Dir, "widget-errores.log");
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Seen = [];
    private static int _written;

    public static void Install(System.Windows.Application app)
    {
        app.DispatcherUnhandledException += (_, e) => { Write(e.Exception, fatal: false); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Write(x, fatal: true); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, fatal: false); e.SetObserved(); };
    }

    private static void Write(Exception e, bool fatal)
    {
        try
        {
            lock (Gate)
            {
                // A drawing error repeats every frame: each one is written once, with a count, and at most 50 per run.
                var key = e.GetType().FullName + "|" + e.StackTrace;
                Seen[key] = Seen.TryGetValue(key, out var n) ? n + 1 : 1;
                if (Seen[key] > 1 && !fatal) return;
                if (_written++ >= 50) return;
                if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
                Directory.CreateDirectory(Dir);
                var fi = new FileInfo(File);
                if (fi.Exists && fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                if (fi.Exists && fi.Length > MaxBytes) fi.Delete();
                var version = typeof(Crash).Assembly.GetName().Version;
                System.IO.File.AppendAllText(File,
                    $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} · Pulso {version} · {(fatal ? "se cerró" : "siguió abierto")}{Environment.NewLine}" +
                    $"{e}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch { /* never let the log itself take the widget down */ }
    }
}
