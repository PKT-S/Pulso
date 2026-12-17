using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>What «Ajustes» changes in the window (implemented by it).</summary>
public interface ISettingsHost
{
    Settings Prefs { get; }
    void SavePrefs();
    FrameworkElement PlacePicker(Action placed, double k);
    void SetMakeRoom(bool on);
    /// <summary>The opacity while it is dragged (<paramref name="keep"/> false) and once let go (true: saved).</summary>
    void SetOpacity(double v, bool keep);
    void SetTopmost(bool on);
    void StartSize();
    string? MarkKey { get; }
    CoolerFans.Header[] Fans();
    void SetFan(string? choice);
    void TestAlert();
    void OpenPrefsFolder();
    void Welcome();
    /// <summary>A newer release than the installed one, if the last check found one (Updates.cs).</summary>
    Release? NewerVersion { get; }
    /// <summary>The agent installs it itself: «Actualizar» instead of «Descargar».</summary>
    bool CanInstallUpdate { get; }
    void UpdateNow();
}

/// <summary>
/// «Ajustes» (the gear beside «En vivo» and «Análisis»), three pairs of cards, the same shape on each side: where the
/// widget goes and the window; the in-game alerts and what else it does during a game; the sensors and Pulso itself.
/// Every change applies and is kept at once.
/// </summary>
public sealed class SettingsView : Page
{
    private readonly ISettingsHost _host;
    private readonly Card _place, _window, _alerts, _game, _sensors, _about;
    private readonly Border _pickSlot = new();
    private double _w = 1200;
    private const double PickScale = 1.45;

    public SettingsView(INav nav, ISettingsHost host) : base(nav)
    {
        _host = host;
        var set = host.Prefs;
        H1.Text = "Ajustes";
        Subline.Set("Cada cambio se aplica y se guarda al momento.");

        _place = NewCard(Palette.Frames, "Posición en la pantalla");
        _window = NewCard(Palette.Gpu, "Ventana");
        _alerts = NewCard(Palette.Warn, "Avisos en partida");
        _game = NewCard(Palette.Pos, "Durante la partida");
        _sensors = NewCard(Palette.Cpu, "Sensores");
        _about = NewCard(Palette.Frames, "Pulso");

        // ---- where it goes
        var place = new StackPanel();
        place.Children.Add(Note("Un clic y el widget pasa a esa parte de la pantalla. En las esquinas mantiene su tamaño.", 14));
        _pickSlot.Child = host.PlacePicker(() => { }, PickScale);
        place.Children.Add(_pickSlot);
        var room = new Toggle(set.MakeRoom);
        room.Changed += host.SetMakeRoom;
        place.Children.Add(Row("Apartar las ventanas maximizadas",
            "En una mitad, o en un tercio pegado al borde, el widget se queda ese trozo como la barra de tareas y las ventanas maximizadas ocupan el resto. Si lo mueves a mano, lo devuelve.", room));
        _place.Body.Children.Add(place);

        // ---- the window
        var win = new StackPanel();
        var op = new Level(set.Opacity, 0.4, 1, 0.05, v => $"{v * 100:0} %");
        var (scene, mini) = OpacityPreview(set.Opacity);
        op.Changed += v => { host.SetOpacity(v, false); mini.Opacity = v; };
        op.Done += v => host.SetOpacity(v, true);
        win.Children.Add(Row("Opacidad", "Cuánto se ve el juego a través del widget. Arrastra o usa la rueda.", op, rule: false));
        win.Children.Add(scene);
        var top = new Toggle(set.Topmost);
        top.Changed += v => host.SetTopmost(v);
        win.Children.Add(Row("Siempre encima", "Por encima del juego y de las demás ventanas.", top));
        var locked = new Toggle(set.Locked);
        locked.Changed += v => { set.Locked = v; host.SavePrefs(); };
        win.Children.Add(Row("Fijar posición", "Que no se mueva ni cambie de tamaño al arrastrarlo.", locked));
        win.Children.Add(Row("Tamaño inicial", $"Vuelve a {Settings.DefaultWidth:0} × {Settings.DefaultHeight:0} arriba a la derecha.", new Btn("Restablecer", host.StartSize)));
        win.Children.Add(Row("Llenar la pantalla", "Doble clic en el widget: ocupa toda la pantalla en la que está. Otro doble clic lo devuelve a su sitio.", Key("Doble clic")));
        var away = new Seg<bool>([(false, "Barra de tareas"), (true, "Iconos ocultos")], set.MinimizeToTray);
        away.Changed += v => { set.MinimizeToTray = v; host.SavePrefs(); };
        win.Children.Add(Row("Al minimizar", "Con el botón «–»: a la barra de tareas, o junto al reloj en los iconos ocultos (^). Un clic en el icono de Pulso lo devuelve a su sitio.", away));
        _window.Body.Children.Add(win);

        // ---- in-game alerts
        var alerts = new StackPanel();
        var body = new StackPanel();
        var all = new Toggle(set.Alerts);
        void Dim() { body.IsEnabled = all.On; body.Opacity = all.On ? 1 : 0.4; }
        all.Changed += v => { set.Alerts = v; host.SavePrefs(); Dim(); };
        var master = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        master.Children.Add(new Btn("Probar", host.TestAlert, height: 30) { Margin = new Thickness(0, 0, 14, 0) });
        master.Children.Add(all);
        alerts.Children.Add(Row("Avisos activados", "Un aviso pequeño arriba del widget mientras dura el problema. «Probar» enseña uno.", master, rule: false));
        body.Children.Add(Row("Temperatura de la GPU", "Avisa desde esta temperatura.", Limit(Settings.GpuPresets, set.AlertGpuTemp, v => set.AlertGpuTemp = v)));
        body.Children.Add(Row("Temperatura de la CPU", "Avisa desde esta temperatura.", Limit(Settings.CpuPresets, set.AlertCpuTemp, v => set.AlertCpuTemp = v)));
        var secs = new Seg<double>(new[] { 4.0, 6, 10, 15 }.Select(v => (v, $"{v:0} s")), Nearest(set.AlertSeconds, [4, 6, 10, 15]));
        secs.Changed += v => { set.AlertSeconds = v; host.SavePrefs(); };
        body.Children.Add(Row("Cuánto se queda", "Tiempo en pantalla de cada aviso; un clic lo cierra antes.", secs));
        var kinds = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 0) };
        // in pairs (the last one, seventh, across both columns)
        var kindsAll = new[] { ("ram", "RAM casi llena"), ("vram", "VRAM casi llena"), ("server", "Tirones del servidor"), ("ping", "Tu conexión, lenta"),
                               ("loss", "Pérdida de paquetes"), ("streak", "Racha de tirones"), ("composed", "Windows componiendo el juego") };
        var kindsLast = new UniformGrid { Columns = 1 };
        foreach (var (k, label) in kindsAll)
        {
            var into = kinds.Children.Count < kindsAll.Length - 1 ? kinds : kindsLast;
            var kind = k;
            var t = new Toggle(!set.AlertsOff.Contains(kind));
            t.Changed += on => { set.AlertsOff.Remove(kind); if (!on) set.AlertsOff.Add(kind); host.SavePrefs(); };
            var left = into == kindsLast || kinds.Children.Count % 2 == 0;
            var cell = new DockPanel { MinHeight = 40, Margin = new Thickness(left ? 0 : 12, 0, left && into == kinds ? 12 : 0, 0) };
            DockPanel.SetDock(t, Dock.Right); cell.Children.Add(t);
            cell.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Palette.Brush(Palette.Soft), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) });
            into.Children.Add(cell);
        }
        var kindsRow = new StackPanel();
        kindsRow.Children.Add(Ui.Rule());
        kindsRow.Children.Add(Title("Qué avisa"));
        kindsRow.Children.Add(kinds);
        kindsRow.Children.Add(kindsLast);
        body.Children.Add(kindsRow);
        alerts.Children.Add(body);
        Dim();
        _alerts.Body.Children.Add(alerts);

        // ---- during a game
        var game = new StackPanel();
        var pass = new Toggle(set.ClickThrough);
        pass.Changed += v => { set.ClickThrough = v; host.SavePrefs(); };
        game.Children.Add(Row("Dejar pasar los clics", "Mientras el juego tiene la pantalla, los clics atraviesan el widget y llegan al juego. Al salir del juego (Alt+Tab) vuelve a responder.", pass, rule: false));
        game.Children.Add(Row("Marcar un momento", host.MarkKey is null ? "Otro programa usa las tres teclas posibles; puedes marcar desde el clic derecho." : "Sin salir del juego; lo verás en la repetición de la sesión.",
            Key(host.MarkKey ?? "Sin tecla")));
        var after = new Toggle(set.SessionSummary);
        after.Changed += v => { set.SessionSummary = v; host.SavePrefs(); };
        game.Children.Add(Row("Resumen al terminar", "Al cerrar el juego: cuánto has jugado, el 1% low y los tirones frente a tu media en ese juego.", after));
        var week = new Toggle(set.WeeklySummary);
        week.Changed += v => { set.WeeklySummary = v; host.SavePrefs(); };
        game.Children.Add(Row("Resumen de la semana", "El lunes, fuera de partida: horas, juego principal y cómo fue frente a la semana anterior.", week));
        var samples = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        samples.Children.Add(Ui.Rule());
        samples.Children.Add(Title("Así se ven"));
        samples.Children.Add(Sample("Cyberpunk 2077 guardada · 1 h 12 min. Mejor que de costumbre: 1% low 92 FPS (+4 % frente a tu media)", Palette.Pos));
        samples.Children.Add(Sample("Tu semana: 9 h 40 min en 6 sesiones (Cyberpunk 2077, 5 h 2 min)", Palette.Pos));
        samples.Children.Add(Sample("Momento marcado: lo verás en la repetición de la sesión", Mark.Color));
        game.Children.Add(samples);
        _game.Body.Children.Add(game);

        // ---- sensors
        var sens = new StackPanel();
        var heads = host.Fans();
        var fans = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
        var choices = new List<(string Label, string? Choice)> { ("Automático: la bomba y el más rápido", null) };
        choices.AddRange(heads.Where(h => !CoolerFans.IsPump(h)).Select(h => ($"{CoolerFans.Spanish(h.Name)} ({Palette.Num(h.Rpm, 0)} rpm)", (string?)h.Name)));
        choices.Add(("Solo la bomba", "pump"));
        var radios = new List<(Ellipse Dot, string? Choice)>();
        void Paint() { foreach (var (dot, c) in radios) dot.Visibility = set.CpuFan == c ? Visibility.Visible : Visibility.Hidden; }
        foreach (var (label, choice) in choices)
        {
            var c = choice;
            var ring = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            ring.Children.Add(new Ellipse { Stroke = Palette.Brush(Palette.Hex("#4a4a56")), StrokeThickness = 1.5 });
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Palette.Brush(Palette.Frames) };
            ring.Children.Add(dot);
            radios.Add((dot, c));
            var row = new DockPanel { Height = 34 };
            DockPanel.SetDock(ring, Dock.Left); row.Children.Add(ring);
            row.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Palette.Brush(Palette.Soft), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            Press.Click(row, () => { host.SetFan(c); Paint(); });
            fans.Children.Add(row);
        }
        Paint();
        var fanTitle = Title("Ventiladores de la CPU");
        fanTitle.Margin = new Thickness(0, 0, 0, 2);
        sens.Children.Add(fanTitle);
        sens.Children.Add(Note(heads.Length > 0 ? "La placa no distingue el radiador de un ventilador de la caja: elige cuál enseña el widget junto a la CPU."
                                                : "Sin datos de los ventiladores de la placa: hacen falta el agente como administrador y PawnIO.", 0));
        if (heads.Length > 0) sens.Children.Add(fans);
        _sensors.Body.Children.Add(sens);

        // ---- Pulso itself
        var about = new StackPanel();
        var saved = new TextBlock { Text = "Contando…", FontSize = 13, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Muted) };
        about.Children.Add(Row("Sesiones guardadas", "Se graban solas cuando un juego lleva 15 s a pantalla completa.", saved, rule: false));
        _ = Count(saved);
        about.Children.Add(Row("Dónde se guardan", "Solo los administradores pueden leerlas o cambiarlas.", Key(@"%ProgramData%\Pulso")));
        // ---- your data: its size, a copy, slimming the old sessions (filled when the agent answers)
        var data = new StackPanel();
        about.Children.Add(data);
        _ = DataRows(data);
        var price = new Seg<double>(new[] { 0.10, 0.15, 0.20, 0.25, 0.30 }.Select(v => (v, $"{Palette.Num(v, 2)} €")), Nearest(set.EnergyPrice, [0.10, 0.15, 0.20, 0.25, 0.30]));
        price.Changed += v => { set.EnergyPrice = v; host.SavePrefs(); };
        about.Children.Add(Row("Precio de la luz", "Lo que pagas por kWh, para el «Consumo» de Análisis. Viene en tu factura.", price));
        about.Children.Add(Row("Ajustes del widget", "Posición, tamaño y todo lo de esta página (widget.json).", new Btn("Abrir carpeta", host.OpenPrefsFolder)));
        about.Children.Add(Row("Cómo funciona Pulso", "Qué hace falta, qué guarda y dónde, y por qué pide administrador.", new Btn("Abrir", host.Welcome)));
        // ---- versions (Updates.cs)
        if (Updates.Installed is null)
            about.Children.Add(Row("Versión", "Compilada desde el código: se pone al día con git y install.cmd.", Key("Desde el código")));
        else
        {
            var check = new Toggle(set.UpdateCheck);
            check.Changed += v => { set.UpdateCheck = v; host.SavePrefs(); };
            about.Children.Add(Row("Avisar de versiones nuevas",
                "Dos veces al día pregunta a GitHub cuál es la última; GitHub solo ve tu IP. Solo instala cuando tú pulsas «Actualizar».", check));
            var asked = Updates.LastChecked is { } c ? (c.Date == DateTime.Today ? $"hoy, {c:HH:mm}" : $"{Updates.Ago(c)}, {c:HH:mm}") : "aún no en esta sesión";
            about.Children.Add(Row("Versión", $"La última vez que preguntó a GitHub: {asked}.", Key(Updates.Installed)));
            if (host.NewerVersion is { } n)
            {
                var brings = n.Notes.Count > 0 ? $"Trae: {string.Join("; ", n.Notes)}. " : "";
                if (host.CanInstallUpdate && n.Signed)
                    about.Children.Add(Row($"Pulso {n.Tag} ya está aquí", brings + "Se descarga, se comprueba su firma y se instala sola: Pulso se cierra unos segundos y vuelve. Tus sesiones y ajustes se quedan.",
                        new Btn("Actualizar", host.UpdateNow, primary: true)));
                else
                    about.Children.Add(Row($"Pulso {n.Tag} ya está aquí", brings + "Descarga el ZIP y abre «Instalar Pulso.cmd». Tus sesiones y ajustes se quedan.",
                        new Btn("Descargar", () => Updates.Open(n.Tag), primary: true)));
            }
            // how the last update ended, once the agent says (it keeps the installer's result)
            var last = new StackPanel();
            about.Children.Add(last);
            _ = LastUpdate(last);
        }
        _about.Body.Children.Add(about);
        Arrange();
    }

    /// <summary>«Tus datos»: how big the database is, a copy of it in your Documents, and slimming the sessions older than
    /// six months (two clicks: it cannot be undone).</summary>
    private static async Task DataRows(StackPanel into)
    {
        const int months = 6;
        var info = await History.Data(months);
        if (info is null) return; // an older agent, or none
        string Mb(long b) => b >= 1_000_000_000 ? $"{Palette.Num(b / 1e9, 1)} GB" : $"{Palette.Num(b / 1e6, 0)} MB";
        into.Children.Add(Row("Tamaño de tus datos", info.Oldest is { } o ? $"{info.Sessions} {Fmt.Plural(info.Sessions, "sesión", "sesiones")} desde el {Fmt.LongDate(o.Date)}." : "Sin sesiones todavía.", Key(Mb(info.Bytes))));

        var copyNote = new TextBlock { Text = @"Una copia de todas tus sesiones en Documentos\Pulso\Copias, para guardarla donde quieras. No se puede durante una partida.", FontSize = 13, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap };
        Btn? copy = null;
        copy = new Btn("Copiar", async () =>
        {
            copy!.IsEnabled = false;
            copyNote.Text = "Copiando…";
            var (file, error) = await History.CopyData();
            copy.IsEnabled = true;
            copyNote.Text = file is not null ? $"Copiada: {file}" : error ?? "No se ha podido copiar.";
            copyNote.Foreground = Palette.Brush(file is not null ? Palette.Soft : Palette.Warn);
        });
        into.Children.Add(RowWith("Copia de seguridad", copyNote, copy));

        if (info.Old == 0) return;
        var trimNote = new TextBlock
        {
            Text = $"{info.Old} {Fmt.Plural(info.Old, "sesión", "sesiones")} de hace más de {months} meses guardan aún su detalle segundo a segundo (unos {Mb(info.OldBytes)}). Aligerarlas lo borra: se quedan sus cifras, sus tirones y sus causas, pero no se podrán repetir. No se puede deshacer.",
            FontSize = 13, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap,
        };
        Btn? trim = null;
        var armed = false;
        trim = new Btn("Aligerar…", async () =>
        {
            if (!armed)
            {
                armed = true;
                trim!.Text.Text = "Sí, aligerar";
                trimNote.Text = $"¿Seguro? Borra el detalle de {info.Old} {Fmt.Plural(info.Old, "sesión", "sesiones")} para siempre. Pulsa otra vez para confirmar.";
                trimNote.Foreground = Palette.Brush(Palette.Warn);
                _ = Task.Delay(6000).ContinueWith(_ => trim.Dispatcher.Invoke(() => { if (armed && trim.IsEnabled) { armed = false; trim.Text.Text = "Aligerar…"; trimNote.Foreground = Palette.Brush(Palette.Muted); } }));
                return;
            }
            armed = false;
            trim!.IsEnabled = false;
            trimNote.Text = "Aligerando y compactando…";
            var (n, freed, error) = await History.TrimData(months);
            trimNote.Text = error ?? $"Hecho: {n} {Fmt.Plural(n, "sesión", "sesiones")} aligeradas, {Mb(freed)} libres.";
            trimNote.Foreground = Palette.Brush(error is null ? Palette.Soft : Palette.Warn);
            trim.Text.Text = "Aligerar…";
            trim.IsEnabled = error is not null;
        });
        into.Children.Add(RowWith("Aligerar las sesiones antiguas", trimNote, trim));
    }

    /// <summary>A row like <see cref="Row"/> whose note is a text block that changes (the result of the action).</summary>
    private static FrameworkElement RowWith(string title, TextBlock note, UIElement control)
    {
        var text = new StackPanel { Margin = new Thickness(0, 10, 16, 10) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text) });
        note.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(note);
        return new SettingRow(text, control, Ui.Rule());
    }

    /// <summary>The last update, if there has been one: how it ended, in words.</summary>
    private static async Task LastUpdate(StackPanel into)
    {
        if (await Updates.AgentState() is not { Last: { } l }) return;
        var (word, tone) = l.Result switch { "ok" => ("Instalada", Palette.Soft), "rolledback" => ("Vuelta atrás", Palette.Warn), _ => ("Falló", Palette.Warn) };
        var key = Key(word);
        ((TextBlock)key.Child).Foreground = Palette.Brush(tone);
        var note = l.Result == "ok" ? l.Words : l.Words + @" El detalle queda en %ProgramData%\Pulso\update\update.log (solo administradores).";
        into.Children.Add(Row("Última actualización", note, key));
    }

    /// <summary>How much is saved: sessions, hours played and since when.</summary>
    private static async Task Count(TextBlock into)
    {
        if (!History.Loaded && !await History.Load()) { into.Text = "Sin conexión con el agente"; return; }
        var all = History.Sessions;
        if (all.Count == 0) { into.Text = "Aún ninguna"; return; }
        into.Text = $"{all.Count} {Fmt.Plural(all.Count, "sesión", "sesiones")} · {Ui.Duration(all.Sum(x => x.Minutes))} · desde {all.Min(x => x.Start).ToString("MMM yyyy", Palette.Es)}";
        into.Foreground = Palette.Brush(Palette.Text);
    }

    /// <summary>The opacity on a picture of a game: a dusk landscape with the widget's little panel over it, as see-through
    /// as the setting.</summary>
    private static (FrameworkElement Scene, UIElement Mini) OpacityPreview(double opacity)
    {
        var scene = new Grid { Height = 150, Margin = new Thickness(0, 4, 0, 14), ClipToBounds = true };
        var frame = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Hex("#2a2a34")), ClipToBounds = true };
        var art = new Grid
        {
            Background = Palette.Frozen(new LinearGradientBrush(new GradientStopCollection
            {
                new(Palette.Hex("#2b3f73"), 0), new(Palette.Hex("#8a4f7d"), 0.55), new(Palette.Hex("#e39a6b"), 1),
            }, 90)),
        };
        // the sun, two ridges and the ground: a game behind the glass
        art.Children.Add(new Ellipse { Width = 54, Height = 54, Fill = Palette.Brush(Palette.Hex("#ffd59a"), 0.9), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(70, 50, 0, 0) });
        Path Ridge(string d, string c) => new() { Data = Geometry.Parse(d), Fill = Palette.Brush(Palette.Hex(c)), Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Bottom };
        var far = Ridge("M0 60 L60 25 L110 45 L170 10 L240 40 L300 20 L360 50 L400 35 L400 80 L0 80 Z", "#4a2f5c"); far.Height = 80;
        var near = Ridge("M0 40 L80 15 L150 35 L230 5 L320 30 L400 12 L400 60 L0 60 Z", "#1c1730"); near.Height = 52;
        art.Children.Add(far); art.Children.Add(near);
        var mini = new Border
        {
            Width = 214, Height = 92, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), BorderBrush = Palette.Brush(Palette.Hex("#2a2a34")),
            Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#131318"), Palette.Ground, 90)),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 14, 0), Opacity = opacity,
            Padding = new Thickness(12, 9, 12, 9),
        };
        var inner = new StackPanel();
        var fps = new StackPanel { Orientation = Orientation.Horizontal };
        fps.Children.Add(new TextBlock { Text = "144", FontSize = 26, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Text) });
        fps.Children.Add(new TextBlock { Text = "FPS", FontSize = 11, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Muted), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 5) });
        inner.Children.Add(fps);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (label, value, c) in new[] { ("GPU", "71°", Palette.Gpu), ("CPU", "64°", Palette.Cpu), ("1%", "118", Palette.Frames) })
        {
            line.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            line.Children.Add(new TextBlock { Text = $"{label} {value}", FontSize = 11, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Soft), Margin = new Thickness(0, 0, 10, 0) });
        }
        inner.Children.Add(line);
        mini.Child = inner;
        art.Children.Add(mini);
        frame.Child = art;
        scene.Children.Add(frame);
        return (scene, mini);
    }

    /// <summary>What a message from the widget looks like (the toast, drawn still).</summary>
    private static Border Sample(string text, Color tone)
    {
        var row = new DockPanel();
        var dot = new Grid { Width = 19, Height = 19, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-5, -1, 5, 0) };
        dot.Children.Add(new Ellipse { Fill = Palette.Brush(tone, 0.25) });
        dot.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = Palette.Brush(tone) });
        DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Text), TextWrapping = TextWrapping.Wrap, LineHeight = 18 });
        return new Border
        {
            Child = row, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 9, 16, 9), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0),
            Background = Palette.Brush(Palette.Raised, 0.97), BorderBrush = Palette.Brush(tone, 0.55), HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    /// <summary>A temperature limit: three usual values, «Manual» (any degree, with − and +) and «Nunca».</summary>
    private FrameworkElement Limit(int[] presets, int value, Action<int> save)
    {
        const int Manual = -1;
        var start = value == 0 || presets.Contains(value) ? value : Manual;
        var seg = new Seg<int>(presets.Select(v => (v, $"{v} °C")).Append((Manual, "Manual")).Append((0, "Nunca")), start);
        var step = new Stepper(start == Manual ? value : presets[1], 60, 105, 1, v => $"{v} °C") { Margin = new Thickness(0, 8, 0, 0) };
        step.Visibility = start == Manual ? Visibility.Visible : Visibility.Collapsed;
        seg.Changed += v => { step.Visibility = v == Manual ? Visibility.Visible : Visibility.Collapsed; save(v == Manual ? step.Value : v); _host.SavePrefs(); };
        step.Changed += v => { save(v); _host.SavePrefs(); };
        var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        box.Children.Add(seg); box.Children.Add(step);
        return box;
    }

    /// <summary>After the widget moved: the picker shows where it is now.</summary>
    public void Placed() => _pickSlot.Child = _host.PlacePicker(() => { }, PickScale);

    protected override void Layout(double width) { _w = width; Arrange(); }

    private void Arrange()
    {
        Body.Children.Clear();
        var cols = _w >= 884 ? 2 : 1;
        foreach (var (a, b) in new[] { (_place, _window), (_alerts, _game), (_sensors, _about) })
        {
            Page.Detach(a); Page.Detach(b);
            var row = Columns(cols, 24, [(a, 1), (b, 1)]);
            row.Margin = new Thickness(-12, Body.Children.Count == 0 ? -12 : 12, -12, -12); // the cards carry 12 on each side: 24 between rows, as between columns
            Body.Children.Add(row);
        }
        EnterOnce([_place, _window, _alerts, _game, _sensors, _about]);
    }

    private static double Nearest(double v, double[] options) => options.OrderBy(o => Math.Abs(o - v)).First();

    private static TextBlock Title(string text) => new() { Text = text, FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 12, 0, 2) };

    private static TextBlock Note(string text, double below) => new()
    {
        Text = text, FontSize = 12.5, LineHeight = 18, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, below),
    };

    /// <summary>A setting: its name and what it does on the left, its control on the right, a rule above.</summary>
    private static FrameworkElement Row(string title, string note, UIElement control, bool rule = true)
    {
        var text = new StackPanel { Margin = new Thickness(0, 10, 16, 10) };
        text.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text) });
        var n = Note(note, 0);
        n.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(n);
        return new SettingRow(text, control, rule ? Ui.Rule() : null);
    }

    /// <summary>The text and the control side by side while the text keeps a readable width (220); narrower, the
    /// control goes under the text, on the right.</summary>
    private sealed class SettingRow : Panel
    {
        private readonly UIElement _text, _control;
        private readonly UIElement? _rule;
        private bool _stacked;
        private const double TextMin = 220;

        public SettingRow(UIElement text, UIElement control, UIElement? rule)
        {
            _text = text; _control = control; _rule = rule;
            if (rule is not null) Children.Add(rule);
            Children.Add(text); Children.Add(control);
            MinHeight = 60;
        }

        protected override Size MeasureOverride(Size avail)
        {
            var w = double.IsInfinity(avail.Width) ? 1200 : avail.Width;
            _rule?.Measure(new Size(w, double.PositiveInfinity));
            _control.Measure(new Size(w, double.PositiveInfinity));
            var cw = _control.DesiredSize.Width;
            _stacked = w - cw < TextMin;
            _text.Measure(new Size(_stacked ? w : Math.Max(0, w - cw), double.PositiveInfinity));
            var h = _stacked ? _text.DesiredSize.Height + _control.DesiredSize.Height + 10
                             : Math.Max(_text.DesiredSize.Height, _control.DesiredSize.Height);
            return new Size(w, Math.Max(60, h));
        }

        protected override Size ArrangeOverride(Size size)
        {
            _rule?.Arrange(new Rect(0, 0, size.Width, _rule.DesiredSize.Height));
            var cw = _control.DesiredSize.Width; var ch = _control.DesiredSize.Height; var th = _text.DesiredSize.Height;
            if (_stacked)
            {
                _text.Arrange(new Rect(0, 0, size.Width, th));
                _control.Arrange(new Rect(size.Width - cw, th, cw, ch));
            }
            else
            {
                _text.Arrange(new Rect(0, (size.Height - th) / 2, Math.Max(0, size.Width - cw), th));
                _control.Arrange(new Rect(size.Width - cw, (size.Height - ch) / 2, cw, ch));
            }
            return size;
        }
    }

    /// <summary>A key or gesture, as a keycap.</summary>
    private static Border Key(string text) => new()
    {
        Padding = new Thickness(10, 4, 10, 5), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1, 1, 1, 2),
        Background = Palette.Brush(Palette.Surface), BorderBrush = Palette.Brush(Palette.Hex("#34343d")),
        Child = new TextBlock { Text = text, FontSize = 12.5, FontFamily = Palette.MonoMedium, Foreground = Palette.Brush(Palette.Soft) },
    };
}
