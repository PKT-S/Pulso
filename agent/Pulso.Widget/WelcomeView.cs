using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// The first-run page (and «Cómo funciona Pulso» in the menu): whether everything Pulso needs is in place right now,
/// what it records and where, what it never does, why it asks for administrator, and the keys and clicks to know.
/// Two pairs of cards, the same shape on each side.
/// </summary>
public sealed class WelcomeView : Page
{
    private readonly Card _status, _data, _perms, _keys;
    private readonly Action _done;
    private double _w = 1200;

    public WelcomeView(INav nav, Snapshot? live, string? markKey, Action done) : base(nav)
    {
        _done = done;
        H1.Text = "Cómo funciona Pulso";
        Subline.Set("Graba solo tus partidas para explicarte el rendimiento y cada tirón. Todo se queda en este PC.");
        HeadRight.Children.Insert(0, new Btn("Entendido", Finish, primary: true) { Margin = new Thickness(0, 0, 8, 0) });

        _status = NewCard(Palette.Pos, "Qué hace falta");
        _data = NewCard(Palette.Frames, "Qué guarda y dónde");
        _perms = NewCard(Palette.Cpu, "Por qué pide administrador");
        _keys = NewCard(Palette.Net, "Atajos y avisos");

        var agent = live?.Raw is { ValueKind: System.Text.Json.JsonValueKind.Object } raw ? raw.O("agent") : default;
        bool connected = live is not null, elevated = agent.B("elevated"), pawn = agent.B("pawnIo");
        var pm = agent.S("presentMon");
        var status = new StackPanel();
        status.Children.Add(Check(connected, "El agente de Pulso está en marcha", connected ? "El widget habla con él." : "Ábrelo desde el menú Inicio (Pulso) o con «Arrancar Pulso»."));
        status.Children.Add(Check(connected && elevated, "Con permiso de administrador",
            elevated ? "Lee la temperatura de la CPU, el servidor del juego y los drivers." : "Sin él no hay temperatura ni consumo de la CPU, ni servidor del juego."));
        status.Children.Add(Check(connected && pawn, "PawnIO instalado",
            pawn ? "El driver con el que se leen la CPU y los ventiladores." : "Opcional: instálalo desde pawnio.eu para ver la CPU y los ventiladores; sin él salen como «—»."));
        status.Children.Add(Check(connected && pm is "running" or "restarting", "Midiendo los frames (PresentMon)",
            pm is "running" or "restarting" ? "FPS, frametimes y tirones de cualquier juego." : $"No está en marcha ({pm ?? "sin datos"}): mira el registro del agente."));
        _status.Body.Children.Add(status);

        _data.Body.Children.Add(Lines(
            "Cada partida: FPS y frametimes, temperaturas, uso de RAM, ping al servidor y cada tirón con su causa.",
            "En cada tirón, los programas que usaban más CPU de lo normal y, si cambia, qué ventana se puso encima del juego: solo el programa, nunca el título ni lo que muestra.",
            "Todo en %ProgramData%\\Pulso\\pulso.db, que solo pueden leer los administradores. Al desinstalar se queda; bórralo si quieres empezar de cero.",
            "Nada sale del PC: el agente no abre ningún puerto ni envía datos. Lo único que manda a la red son pings, una vez por segundo, a tu router, a 1.1.1.1 y al servidor de tu juego. No registra teclas ni hace capturas."));

        _perms.Body.Children.Add(Lines(
            "Windows lo pide al arrancar Pulso. Hace falta para leer la temperatura y el consumo de la CPU, encontrar el servidor del juego y medir los drivers.",
            "Solo arranca como administrador desde Program Files, donde nada más puede cambiar sus archivos, y solo escribe en su carpeta de %ProgramData%.",
            "El widget nunca corre como administrador. Habla con el agente por una conexión interna de Windows que solo admite a tu usuario, y comprueba que al otro lado está el agente de Pulso."));

        _keys.Body.Children.Add(Lines(
            $"{markKey ?? "Ctrl+Alt+M"} durante una partida marca el momento; lo verás después en la repetición de la sesión.",
            "Doble clic en el widget le hace llenar la pantalla (otro, de vuelta a su sitio); clic derecho, el menú (Análisis, Ajustes, opacidad, avisos).",
            "En partida avisa de lo que dura: temperaturas altas, RAM o VRAM casi llenas, ping disparado, rachas de tirones y Windows componiendo el juego.",
            "Al acabar una partida te dice cómo fue frente a tu media; en Análisis tienes cada sesión con su diagnóstico."));
        Arrange();
    }

    private void Finish() => _done();

    protected override void Layout(double width) { _w = width; Arrange(); }

    private void Arrange()
    {
        Body.Children.Clear();
        var cols = _w >= 884 ? 2 : 1;
        foreach (var (a, b) in new[] { (_status, _data), (_perms, _keys) })
        {
            Page.Detach(a); Page.Detach(b);
            var row = Columns(cols, 24, [(a, 1), (b, 1)]);
            row.Margin = new Thickness(-12, Body.Children.Count == 0 ? -12 : 12, -12, -12); // the cards carry 12 on each side: 24 between rows, as between columns
            Body.Children.Add(row);
        }
        EnterOnce([_status, _data, _perms, _keys]);
    }

    /// <summary>One requirement: a green tick or an amber dot, what it is and what it means right now.</summary>
    private static FrameworkElement Check(bool ok, string title, string text)
    {
        var tone = ok ? Palette.Pos : Palette.Warn;
        var g = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var dot = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
        dot.Children.Add(new Ellipse { Fill = Palette.Brush(tone, 0.2) });
        dot.Children.Add(ok ? Icons.Stroke(Geometry.Parse("M4 8 L7 11 L12 5"), tone, 10) : new Ellipse { Width = 6, Height = 6, Fill = Palette.Brush(tone) });
        g.Children.Add(dot);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text) });
        t.Children.Add(new TextBlock { Text = text, FontSize = 13, LineHeight = 19, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(t, 1); g.Children.Add(t);
        return g;
    }

    /// <summary>Short paragraphs, each after a dash.</summary>
    private static FrameworkElement Lines(params string[] lines)
    {
        var st = new StackPanel();
        foreach (var l in lines)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var dash = new TextBlock { Text = "—", Foreground = Palette.Brush(Palette.Muted), FontSize = 13, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(dash, Dock.Left); row.Children.Add(dash);
            row.Children.Add(new TextBlock { Text = l, FontSize = 13, LineHeight = 19, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap });
            st.Children.Add(row);
        }
        return st;
    }
}
