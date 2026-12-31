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
    private void InitToast(Grid layer) { _layer = layer; layer.Children.Add(_toast); }
    private Grid? _layer;

    // ---- a newer version (Updates.cs)
    private readonly DateTime _openedAt = DateTime.Now;
    private DateTime _updateAsked = DateTime.MinValue;
    private bool _updateAsking;
    private string? _updateShown; // the version the card told of: a newer one released meanwhile is told too
    private UpdateCard? _updateCard;
    public Release? NewerVersion { get; private set; }
    /// <summary>The agent can install updates itself (an installed release with the signature key, as administrator).</summary>
    public bool CanInstallUpdate { get; private set; }
    private bool _updating;
    private bool _resultAsked;

    /// <summary>Asks a minute after opening and then twice a day; tells of each version once per run, out of a game,
    /// unless it was answered «Ahora no».</summary>
    private void WatchUpdates(Snapshot s)
    {
        // Test aid: PULSO_WIDGET_DEMO_UPDATE=v1.0.1 with a demo shows the card at once (nothing is asked to GitHub).
        if (Program.Demo)
        {
            // PULSO_WIDGET_DEMO_UPDATE_STATE=progress|failed|download shows the card in that state.
            if (Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_UPDATE") is { Length: > 0 } demo && demo != _updateShown && s.Game is null)
            {
                _updateShown = demo;
                var state = Environment.GetEnvironmentVariable("PULSO_WIDGET_DEMO_UPDATE_STATE");
                CanInstallUpdate = state != "download";
                ShowUpdate(demo, DateTime.Now.AddDays(-1), "v1.0.0",
                    ["Fallos duros de verdad: solo en rojo cuando falta RAM", "La bajada y la subida, sin contar cuatro veces la misma tarjeta", "Actualizar en un clic, solo con releases firmadas"]);
                if (state == "progress") _updateCard?.Progress(Updates.Words(new AgentUpdate("downloading", demo, 42, null, null)), 0.42);
                else if (state == "failed") _updateCard?.Failed("No se ha podido descargar: revisa la conexión y vuelve a intentarlo.");
            }
            return;
        }
        if (Updates.Installed is null) return;
        var now = DateTime.Now;
        // how the last update went, once, a few seconds after opening (install.ps1 opens this widget right after it)
        if (!_resultAsked && now - _openedAt > TimeSpan.FromSeconds(4)) { _resultAsked = true; _ = TellLastUpdate(); }
        if (!_set.UpdateCheck) return;
        if (!_updateAsking && now - _openedAt > TimeSpan.FromSeconds(60) && now - _updateAsked > TimeSpan.FromHours(12))
        {
            _updateAsking = true;
            _ = AskUpdates();
        }
        // A copy that installs updates itself waits for the version to be signed, which the agent requires.
        if (NewerVersion is { } n && n.Tag != _updateShown && s.Game is null && n.Tag != _set.UpdateSkip && (n.Signed || !CanInstallUpdate))
        { _updateShown = n.Tag; ShowUpdate(n.Tag, n.Published, Updates.Installed, n.Notes); }
    }

    /// <summary>An update that ended in the last ten minutes, told once: done, or why not and which version is back.</summary>
    private async Task TellLastUpdate()
    {
        if (await Updates.AgentState() is not { Last: { When: { } when } last }) return;
        var stamp = $"{last.Version} {when:o}";
        if (DateTime.Now - when > TimeSpan.FromMinutes(10) || _set.UpdateTold == stamp) return;
        _set.UpdateTold = stamp;
        Save();
        if (last.Result == "ok") _toast.Show($"Pulso {last.Version} instalado", Palette.Frames, 8);
        else _toast.Show(last.Words, Palette.Warn, 20, "Descargar", () => Updates.Open(last.Version));
    }

    private async Task AskUpdates()
    {
        var again = TimeSpan.Zero;
        try
        {
            NewerVersion = await Updates.Newer();
            if (NewerVersion is not null) CanInstallUpdate = await Updates.AgentState() is { Unavailable: null };
            // published but not signed yet: ask again in an hour, not in twelve
            if (NewerVersion is { Signed: false } && CanInstallUpdate) again = TimeSpan.FromHours(11);
        }
        finally { _updateAsked = DateTime.Now - again; _updateAsking = false; }
    }

    /// <summary>«Actualizar» in Ajustes: the card, already installing.</summary>
    public void UpdateNow()
    {
        if (NewerVersion is not { } n || Updates.Installed is null) return;
        _updateShown = n.Tag;
        ShowUpdate(n.Tag, n.Published, Updates.Installed, n.Notes);
        if (CanInstallUpdate) _ = RunUpdate(_updateCard);
    }

    /// <summary>The agent installs it; the card (or, in a small widget, the line at the top) says how it goes until the
    /// agent stops, then install.ps1 closes this widget and opens the new one; or it says why it could not.</summary>
    private async Task RunUpdate(UpdateCard? card)
    {
        if (_updating) return;
        _updating = true;
        void Say(AgentUpdate u)
        {
            if (card is not null) card.Progress(Updates.Words(u), u.Phase == "downloading" ? (u.Percent ?? 0) / 100.0 : null);
        }
        void Fail(string why)
        {
            if (card is not null) card.Failed(why);
            else _toast.Show(why, Palette.Warn, 12, "Descargar", () => { if (NewerVersion is { } n) Updates.Open(n.Tag); });
        }
        try
        {
            if (card is null) _toast.Show($"Actualizando Pulso a {NewerVersion?.Tag}: se cerrará unos segundos y volverá", Palette.Frames, 8);
            else card.Progress("Preparando…", null);
            var u = await Updates.Install();
            if (u is null) { Fail("El agente no responde: vuelve a intentarlo en un momento."); return; }
            var last = u;
            while (true)
            {
                if (u.Phase == "failed") { Fail(u.Error ?? "No se ha podido actualizar."); return; }
                if (u.Phase == "idle") { Fail("No se ha podido actualizar."); return; }
                Say(u);
                await Task.Delay(400);
                var next = await Updates.AgentState();
                // the agent has stopped to be replaced: install.ps1 takes over and opens Pulso again
                if (next is null)
                {
                    if (last.Phase == "installing") Say(last);
                    else Fail("El agente ha dejado de responder.");
                    return;
                }
                last = u = next;
            }
        }
        finally { _updating = false; }
    }

    private void ShowUpdate(string tag, DateTime? published, string installed, IReadOnlyList<string>? notes = null)
    {
        // Too small for the card (the bar, the band): the line at the top says it instead.
        if (_layer is null || ActualWidth < 340 || ActualHeight < 250)
        {
            if (CanInstallUpdate) _toast.Show($"Pulso {tag} ya está aquí", Palette.Frames, 20, "Actualizar", () => _ = RunUpdate(null));
            else _toast.Show($"Pulso {tag} ya está aquí", Palette.Frames, 20, "Descargar", () => Updates.Open(tag));
            return;
        }
        if (_updateCard is null)
        {
            var card = _updateCard = new UpdateCard();
            card.Install += t => { if (!Program.Demo) _ = RunUpdate(card); };
            card.Download += t => { Updates.Open(t); _ = DropUpdateCard(card); };
            card.Later += t => { if (!Program.Demo) { _set.UpdateSkip = t; Save(); } _ = DropUpdateCard(card); };
            _layer.Children.Add(card.Scrim);
            _layer.Children.Add(card);
        }
        _updateCard.Scale = _mode == Mode.Full ? _scale : Math.Max(0.85, _scale);
        _updateCard.Show(tag, published, installed, CanInstallUpdate, notes);
    }

    /// <summary>Once it has slid away, the card leaves the window (its mark animates for as long as it is there).</summary>
    private async Task DropUpdateCard(UpdateCard card)
    {
        await Task.Delay(700);
        _layer?.Children.Remove(card.Scrim);
        _layer?.Children.Remove(card);
        if (_updateCard == card) _updateCard = null;
    }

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
        // the first time the agent answers (and no game is running), the first-run page
        if (!_set.WelcomeSeen && !_welcomeShown && !Program.Demo && s.Game is null) Welcome();
        else if (!_weeklyTried && s.Game is null && !Program.Demo && _set.WeeklySummary) { _weeklyTried = true; _ = Weekly(); }
        _toast.Scale = _mode == Mode.Full ? _scale : Math.Max(0.8, _scale);
        _alerts.GpuTemp = _set.AlertGpuTemp; _alerts.CpuTemp = _set.AlertCpuTemp; _alerts.Off = [.. _set.AlertsOff];
        if (_set.Alerts && _alerts.Check(s) is { } a) _toast.Show(a.Text, a.Tone, _set.AlertSeconds);
        var playing = s.Game is not null && !s.Background && !_interactive;
        PassClicks(_set.ClickThrough && playing);
        Motion.SetPlaying(playing);
        WatchUpdates(s);
        if (s.Game is not null && _updateCard is { Showing: true, Busy: false } uc) { uc.Hide(); _ = DropUpdateCard(uc); } // a game starts: out of the way

        if (s.Recording) { _wasRecording = true; _recGame = s.Game; return; }
        if (!_wasRecording) return;
        _wasRecording = false;
        var game = _recGame;
        if (_set.SessionSummary) _ = SessionSaved(game);
    }

    private bool _weeklyTried;

    /// <summary>Once a week, out of a game: last week (Monday to Sunday) against the one before.</summary>
    private async Task Weekly()
    {
        var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
        var lastMonday = monday.AddDays(-7);
        if (_set.WeeklyDone == lastMonday.ToString("yyyy-MM-dd")) return;
        await Task.Delay(4000); // after the widget has settled
        if (!await History.Load()) return;
        var week = History.Sessions.Where(x => x.Start >= lastMonday && x.Start < monday).ToList();
        _set.WeeklyDone = lastMonday.ToString("yyyy-MM-dd"); _set.Save();
        if (week.Count == 0) return;
        var before = History.Sessions.Where(x => x.Start >= lastMonday.AddDays(-7) && x.Start < lastMonday).ToList();
        var minutes = week.Sum(x => x.Minutes);
        var top = week.GroupBy(x => x.Game).OrderByDescending(g => g.Sum(x => x.Minutes)).First();
        var text = $"Tu semana: {Ui.Duration(minutes)} en {week.Count} {Fmt.Plural(week.Count, "sesión", "sesiones")}" +
                   (week.Select(x => x.Game).Distinct().Count() > 1 ? $" ({History.Game(top.Key).Name}, {Ui.Duration(top.Sum(x => x.Minutes))})" : $" de {History.Game(top.Key).Name}");
        double PerMin(List<SessionRow> rs) => rs.Sum(x => x.Stutters) / Math.Max(1, rs.Sum(x => x.Minutes));
        // the same game on both weeks, so a change of game does not read as a change of the PC
        var sameBefore = before.Where(x => x.Game == top.Key).ToList();
        var sameNow = top.ToList();
        var tone = Palette.Pos;
        if (sameBefore.Count > 0 && sameNow.Average(x => x.Low ?? 0) > 0 && sameBefore.Average(x => x.Low ?? 0) > 0)
        {
            double lowNow = sameNow.Average(x => x.Low ?? 0), lowThen = sameBefore.Average(x => x.Low ?? 0), ch = (lowNow - lowThen) / lowThen;
            text += $". En {History.Game(top.Key).Name}, 1% low {Palette.Num(lowNow, 0)} FPS ({(Math.Abs(ch) < 0.03 ? "como la semana anterior" : $"{Ui.Signed(ch * 100, 0)} %")})" +
                    $" y {Palette.Num(PerMin(sameNow), 1)} tirones/min (antes {Palette.Num(PerMin(sameBefore), 1)})";
            if (ch <= -0.05 || PerMin(sameNow) > PerMin(sameBefore) * 1.2) tone = Palette.Warn;
        }
        var newDriver = History.Changes.Where(c => c.Day >= lastMonday && c.Day < monday && c.Game is null).Select(c => c.Label).Distinct().ToList();
        if (newDriver.Count > 0) text += $". Cambios: {string.Join(", ", newDriver).ToLowerInvariant()}";
        _toast.Show(text + ".", tone, 25, "Ver análisis", () => { _back.Clear(); Analysis(); });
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
            var (text, tone) = Summary(s);
            _toast.Show(text, tone, 20, "Ver diagnóstico", () => Session(s));
            return;
        }
    }

    /// <summary>The end-of-game line: how long, and the 1% low and stutters against your usual in this game.</summary>
    private static (string Text, System.Windows.Media.Color Tone) Summary(SessionRow s)
    {
        var head = $"{History.Game(s.Game).Name} guardada · {Ui.Duration(s.Minutes)}";
        var avg = History.GameAverages(s.Game, s.Id);
        if (avg is null || avg.Count < 2)
            return ($"{head}, {s.Stutters} {Fmt.Plural(s.Stutters, "tirón", "tirones")}. Con unas sesiones más te diré cómo va frente a tu media", Palette.Pos);
        var parts = new List<string>();
        int better = 0, worse = 0;
        if (s.Low is { } low && avg.Low is > 0 and var al)
        {
            var ch = (low - al) / al;
            parts.Add($"1% low {Palette.Num(low, 0)} FPS ({(Math.Abs(ch) < 0.03 ? "como siempre" : $"{Ui.Signed(ch * 100, 0)} % frente a tu media")})");
            if (ch >= 0.03) better++; else if (ch <= -0.03) worse++;
        }
        if (avg.StuttersPerHour > 0)
        {
            double mine = s.StuttersPerHour / 60, usual = avg.StuttersPerHour / 60, r = mine / usual;
            parts.Add($"{Palette.Num(mine, 1)} tirones/min ({(Math.Abs(r - 1) < 0.1 ? "como siempre" : $"tu media, {Palette.Num(usual, 1)}")})");
            if (r <= 0.9) better++; else if (r >= 1.1) worse++;
        }
        var verdict = worse > better ? "Peor que de costumbre: " : better > worse ? "Mejor que de costumbre: " : "";
        return ($"{head}. {verdict}{string.Join(" · ", parts)}", worse > better ? Palette.Warn : Palette.Pos);
    }

    [LibraryImport("user32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint hwnd, int id);
}
