using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Pulso.Widget;

/// <summary>
/// Opened as an app (from the Start menu): the window's icon, bringing the open widget forward when it is opened again,
/// and starting the agent when it is not running. The agent is only ever the installed copy in Program Files, which
/// ordinary users cannot change, and Windows asks for permission (UAC) each time; the widget itself stays a normal user.
/// </summary>
public sealed partial class WidgetWindow
{
    private static readonly string AgentExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Pulso", "Pulso.Agent.exe");
    private readonly TextBlock _offHint = new() { Text = "", FontFamily = Palette.Sans, Foreground = Palette.Brush(Palette.Muted), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 300, Margin = new Thickness(0, 4, 0, 0) };
    private Btn? _startBtn;
    private bool _autoTried, _starting;

    /// <summary>The offline notice: what is wrong and, when Pulso is installed, a button that starts it.</summary>
    private void InitStart()
    {
        // The taskbar and Alt+Tab icon (shown while the window is a normal one, on «Análisis»).
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "Pulso.ico");
            if (File.Exists(ico)) Icon = BitmapFrame.Create(new Uri(ico), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { /* no icon: Windows' default */ }

        _offHint.Text = File.Exists(AgentExe) ? "Windows pedirá permiso: lo necesita para leer temperaturas y el ping del juego" : "Instálalo con scripts\\install.cmd";
        _offline.Children.Add(_offHint);
        if (File.Exists(AgentExe))
        {
            _startBtn = new Btn("Arrancar Pulso", () => StartAgent(), primary: true) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            _offline.Children.Add(_startBtn);
        }
        ListenForShow();
    }

    /// <summary>Not connected: opened from the Start menu, Pulso starts by itself (once; after that, with the button).</summary>
    private void OfflineSeen()
    {
        if (_autoTried || !Program.StartAgent || _preview || Program.Demo) return;
        _autoTried = true;
        StartAgent();
    }

    private void StartAgent()
    {
        if (_starting || !File.Exists(AgentExe)) return;
        if (AgentRunning()) { _offHint.Text = "Pulso se está iniciando…"; return; }
        _starting = true;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AgentExe)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(AgentExe)!,
            });
            _offHint.Text = "Pulso se está iniciando…";
            Tr("agent started");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) // the user said no
        {
            _offHint.Text = "Sin permiso no se puede arrancar. Pulsa el botón cuando quieras";
        }
        catch (Exception e)
        {
            _offHint.Text = "No se ha podido arrancar Pulso";
            Tr($"agent start failed: {e.Message}");
        }
        finally { _starting = false; }
    }

    private static bool AgentRunning()
    {
        var ps = System.Diagnostics.Process.GetProcessesByName("Pulso.Agent");
        foreach (var p in ps) p.Dispose();
        return ps.Length > 0;
    }

    /// <summary>Opened again while open: this one comes forward (and starts the agent if it is not running).</summary>
    private void ListenForShow()
    {
        if (_preview || Program.ShowSignal is not { } signal) return;
        var t = new Thread(() =>
        {
            try { while (signal.WaitOne()) Dispatcher.BeginInvoke(Forward); }
            catch (ObjectDisposedException) { /* closing */ }
        }) { IsBackground = true, Name = "Pulso.Widget.Show" };
        t.Start();

        void Forward()
        {
            Tr("shown again");
            if (_minimized || _tray) BringBack(); // back from the taskbar or the hidden icons
            else if (_interactive) Activate();
            else { Topmost = false; Topmost = _set.Topmost; }
            if (_offline.Visibility == Visibility.Visible) StartAgent();
        }
    }
}
