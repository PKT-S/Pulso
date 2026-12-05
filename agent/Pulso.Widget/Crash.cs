using System.IO;
using System.Security.Principal;
using System.Windows.Threading;

namespace Pulso.Widget;

/// <summary>
/// Errors the widget did not expect, kept in %LOCALAPPDATA%\Pulso\widget-errores.log so a tester can send them. An
/// error in drawing or layout (one card at a size it was not made for) is written down and the widget keeps running,
/// instead of closing. Any other (saving the settings, talking to the agent…) is written down and closes it: left open
/// half done, it could stay broken without anyone noticing.
/// Like widget.json: only ever written as the ordinary user, never through a link, and kept small.
/// </summary>
public static class Crash
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulso");
    public static readonly string File = Path.Combine(Dir, "widget-errores.log");
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Seen = [];
    private const int MaxSeen = 200;
    private static int _written;
    private static Exception? _closing; // written by the dispatcher's handler on its way out: not twice

    public static void Install(System.Windows.Application app)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            var layout = InLayout(e.Exception);
            Write(e.Exception, fatal: !layout);
            if (layout) e.Handled = true;
            else _closing = e.Exception;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x && x != _closing) Write(x, fatal: true); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, fatal: false); e.SetObserved(); };
    }

    /// <summary>An error of measuring, arranging or drawing: the kind WPF throws for a size or a figure out of range,
    /// raised while laying out or rendering an element.</summary>
    public static bool InLayout(Exception e)
    {
        if (e is not (ArgumentException or InvalidOperationException)) return false;
        var stack = e.StackTrace ?? "";
        return stack.Contains("MeasureOverride", StringComparison.Ordinal) || stack.Contains("ArrangeOverride", StringComparison.Ordinal)
            || stack.Contains("OnRender", StringComparison.Ordinal);
    }

    private static void Write(Exception e, bool fatal)
    {
        try
        {
            lock (Gate)
            {
                // A drawing error repeats every frame: each one is written once, with a count, and at most 50 per run.
                var key = e.GetType().FullName + "|" + e.StackTrace;
                if (Seen.TryGetValue(key, out var n)) Seen[key] = n + 1;
                else if (Seen.Count < MaxSeen) Seen[key] = 1;
                else if (!fatal) return; // so many kinds already: a new one is not worth an unbounded table
                if (Seen.GetValueOrDefault(key) > 1 && !fatal) return;
                if (_written++ >= 50) return;
                if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return;
                // never through a link: neither the folder nor the file
                var dir = Directory.CreateDirectory(Dir);
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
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
