using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Pulso.Widget;

/// <summary>What the widget says on its own while you play: alerts, the mark hotkey and "session saved".</summary>
public sealed partial class WidgetWindow
{
    private readonly Alerts _alerts = new();
    private readonly Toast _toast = new();
    private bool _hotkey;
    private bool _wasRecording;
    private string? _recGame;
    private const int HotkeyId = 0x504C; // "PL"

    /// <summary>The message layer goes over the whole window, whatever the layout.</summary>
    private void InitToast(Grid layer) => layer.Children.Add(_toast);

    /// <summary>The mark key: the first of these that no other program holds (Ctrl+Alt+M is often taken).</summary>
    private static readonly (string Name, uint Mods, uint Vk)[] MarkKeys = [("Ctrl+Alt+M", 0x3, 0x4D), ("Ctrl+Alt+K", 0x3, 0x4B), ("Ctrl+Alt+F8", 0x3, 0x77)];
    private string? _markKey;

    private void RegisterMarkKey()
    {
        const uint MOD_NOREPEAT = 0x4000;
        foreach (var (name, mods, vk) in MarkKeys)
        {
            _hotkey = RegisterHotKey(Hwnd, HotkeyId, mods | MOD_NOREPEAT, vk);
            Tr($"hotkey {name} registered={_hotkey} err={Marshal.GetLastPInvokeError()}");
            if (_hotkey) { _markKey = name; break; }
        }
        Closing += (_, _) => { if (_hotkey) UnregisterHotKey(Hwnd, HotkeyId); };
    }

    /// <summary>The mark key during a game: the moment is kept, to be found later in the session's replay.</summary>
    private void OnMarkKey()
    {
        Tr($"mark key, game={_last?.Game} rec={_last?.Recording}");
        var s = _last;
        if (s is { Game: { } g, Recording: true })
        {
            Marks.Add(DateTime.Now, s.Game);
            _toast.Show("Momento marcado: lo verás en la repetición de la sesión", Mark.Color, 3.5);
        }
        else if (s?.Game is not null) _toast.Show("La partida aún no se está grabando: esta marca no se guarda", Palette.Muted, 4);
        else _toast.Show("No hay ninguna partida en marcha que marcar", Palette.Muted, 3.5);
    }

    /// <summary>Called with every reading: alerts, and the moment a recorded session ends.</summary>
    private void Watch(Snapshot? s)
    {
        if (s is null) return;
        if (s.RamTotal is > 0) Diagnosis.RamTotal = s.RamTotal;
        _toast.Scale = _mode == Mode.Full ? _scale : Math.Max(0.8, _scale);
        if (_set.Alerts && _alerts.Check(s) is { } a) _toast.Show(a.Text, a.Tone, 6);

        if (s.Recording) { _wasRecording = true; _recGame = s.Game; return; }
        if (!_wasRecording) return;
        _wasRecording = false;
        var game = _recGame;
        _ = SessionSaved(game);
    }

    /// <summary>A session just ended: once the agent has saved it, offer its diagnosis.</summary>
    private async Task SessionSaved(string? game)
    {
        var ended = DateTime.Now;
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(2500);
            if (!await History.Load()) continue;
            var last = History.Sessions.LastOrDefault();
            if (last is null || Math.Abs((last.End - ended).TotalMinutes) > 3) continue;
            _analysis = null; // its figures are out of date
            var s = last;
            _toast.Show($"Sesión de {History.Game(s.Game).Name} guardada · {Ui.Duration(s.Minutes)}, {s.Stutters} {Fmt.Plural(s.Stutters, "tirón", "tirones")}",
                Palette.Pos, 15, "Ver diagnóstico", () => { _back.Clear(); EnsureFull(); Session(s); });
            return;
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint hwnd, int id);
}
