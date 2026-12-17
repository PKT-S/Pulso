using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>A program's traffic during a network lag, Mb/s on average.</summary>
public sealed record NetLagProc(string Name, double Down, double Up);

/// <summary>
/// A network lag found by the agent (with or without a game): when, how long, every ping against its usual, packets
/// lost, the traffic and who made it, and where it came from (<see cref="Cause"/>: busy, local, isp, server, unknown).
/// </summary>
public sealed class NetLag
{
    public long Id { get; init; }
    public DateTime Start { get; init; }
    public DateTime End { get; init; }
    public string? Exe { get; init; }
    public long? Session { get; init; }
    public string? Server { get; init; }
    public string? Link { get; init; }
    public string Cause { get; init; } = "unknown";
    public double? GwUsual { get; init; }
    public double? GwPeak { get; init; }
    public double? InetUsual { get; init; }
    public double? InetPeak { get; init; }
    public double? SrvUsual { get; init; }
    public double? SrvPeak { get; init; }
    public int LostInet { get; init; }
    public int LostSrv { get; init; }
    public double? DownUsual { get; init; }
    public double? UpUsual { get; init; }
    public double? DownMax { get; init; }
    public double? UpMax { get; init; }
    public double? CpuMax { get; init; }
    public List<NetLagProc> Procs { get; init; } = [];
    /// <summary>Saved before v1.2.0, when Pulso counted each network card's traffic several times over: its Mb/s are
    /// not shown, only how many times over its usual it went (that holds).</summary>
    public bool OldTraffic { get; init; }
    /// <summary>On Wi‑Fi: the signal's usual (%) and its lowest during the lag (saved since 2026-12-17).</summary>
    public double? WifiUsual { get; init; }
    public double? WifiMin { get; init; }

    /// <summary>The Wi‑Fi signal fell clearly below its usual during the lag.</summary>
    public bool SignalDropped => WifiUsual is { } u && WifiMin is { } m && u - m >= 15;

    public double Seconds => Math.Max(1, (End - Start).TotalSeconds);

    /// <summary>The causes in the order they are shown, with their name and colour.</summary>
    public static readonly string[] Causes = ["busy", "local", "isp", "server", "unknown"];
    public static string Name(string cause, string? link = null) => cause switch
    {
        "busy" => "Tu conexión, llena",
        "local" => link == "wifi" ? "Tu Wi‑Fi" : "Tu red local",
        "isp" => "Tu proveedor",
        "server" => "El servidor del juego",
        _ => "Sin causa clara",
    };
    public static Color Tone(string cause) => cause switch
    {
        "busy" => Palette.Warn,
        "local" => Palette.Neg,
        "isp" => Palette.Disk,
        "server" => Palette.Net,
        _ => Palette.Muted,
    };
    public string CauseName => Name(Cause, Link);

    /// <summary>What happened, in a sentence or two: the hop that rose against its usual, and what else was going on.</summary>
    public string Explain()
    {
        static string Ms(double? v) => $"{Palette.Num(v, v < 10 ? 1 : 0)} ms";
        var parts = new List<string>();
        var top = Procs.FirstOrDefault();
        switch (Cause)
        {
            case "busy":
                var down = (DownMax ?? 0) >= 20 && (DownMax ?? 0) >= 3 * Math.Max(1, DownUsual ?? 0);
                if (OldTraffic)
                {
                    var (max, usual) = down ? (DownMax ?? 0, DownUsual ?? 0) : (UpMax ?? 0, UpUsual ?? 0);
                    var times = usual >= 0.1 ? $"llegó a {Palette.Num(max / usual, 0)} veces lo normal" : "se disparó sobre lo normal";
                    parts.Add($"Tu línea iba llena: la {(down ? "bajada" : "subida")} {times}, y el ping subió con ella. Es de antes de la v1.2.0, que contaba la red varias veces: por eso no salen los Mb/s.");
                }
                else
                {
                    var dir = down ? $"bajada a {Palette.Num(DownMax, 0)} Mb/s (lo normal, {Palette.Num(DownUsual, 1)})"
                        : $"subida a {Palette.Num(UpMax, 1)} Mb/s (lo normal, {Palette.Num(UpUsual, 1)})";
                    parts.Add($"Tu línea iba llena: {dir}, y el ping subió con ella.");
                }
                if (top is not null) parts.Add($"Lo que más usaba la red: {top.Name} ({Palette.Num(top.Down, 1)} Mb/s de bajada, {Palette.Num(top.Up, 1)} de subida).");
                break;
            case "local":
                parts.Add($"Tu router pasó de {Ms(GwUsual)} a {Ms(GwPeak)}: el problema estaba en tu casa ({(Link == "wifi" ? "el Wi‑Fi" : "el cable o el router")}), antes de internet.");
                if (SignalDropped) parts.Add($"La señal del Wi‑Fi bajó al {Palette.Num(WifiMin, 0)} % (lo normal, {Palette.Num(WifiUsual, 0)} %): algo se interpuso, o te alejaste del router.");
                else if (WifiMin is { } wm && Link == "wifi") parts.Add($"La señal se mantuvo ({Palette.Num(wm, 0)} % como mucho bajo): más bien interferencias de otras redes en tu canal, o el router saturado.");
                break;
            case "isp":
                parts.Add(InetPeak is not null && InetUsual is not null && InetPeak - InetUsual >= 30
                    ? $"Internet pasó de {Ms(InetUsual)} a {Ms(InetPeak)} con tu router bien ({Ms(GwPeak ?? GwUsual)}): tu proveedor o la línea."
                    : $"Se perdieron {LostInet} pings a internet con tu router bien: tu proveedor o la línea.");
                break;
            case "server":
                parts.Add(SrvPeak is not null && SrvUsual is not null && SrvPeak - SrvUsual >= 30
                    ? $"Solo el servidor subió, de {Ms(SrvUsual)} a {Ms(SrvPeak)}; tu internet iba bien ({Ms(InetPeak ?? InetUsual)}): el servidor del juego o su ruta."
                    : $"Se perdieron {LostSrv} pings al servidor con tu internet bien: el servidor del juego o su ruta.");
                break;
            default:
                parts.Add("Los pings subieron un poco a la vez, sin un tramo que destaque.");
                break;
        }
        if (Cause != "busy" && top is not null && top.Down + top.Up >= 5) parts.Add($"Mientras tanto, {top.Name} usaba {Palette.Num(top.Down + top.Up, 1)} Mb/s.");
        if (Cause != "local" && SignalDropped) parts.Add($"La señal del Wi‑Fi también bajó, al {Palette.Num(WifiMin, 0)} % (lo normal, {Palette.Num(WifiUsual, 0)} %).");
        if (Cause is not ("isp" or "server") && LostInet + LostSrv > 0) parts.Add($"Pings perdidos: {LostInet + LostSrv}.");
        if (CpuMax >= 95) parts.Add($"Tu CPU iba al {Palette.Num(CpuMax, 0)} %.");
        return string.Join(" ", parts);
    }

    public static List<NetLag> Parse(JsonElement root) => root.ValueKind != JsonValueKind.Array ? [] : root.EnumerateArray().Select(e => new NetLag
    {
        Id = (long)(e.N("id") ?? 0),
        Start = DateTimeOffset.FromUnixTimeSeconds((long)(e.N("start") ?? 0)).LocalDateTime,
        End = DateTimeOffset.FromUnixTimeSeconds((long)(e.N("end") ?? 0)).LocalDateTime,
        Exe = e.S("exe")?.ToLowerInvariant(), Session = e.N("session") is { } s ? (long)s : null, Server = e.S("server"), Link = e.S("link"), Cause = e.S("cause") ?? "unknown",
        GwUsual = e.N("gwUsual"), GwPeak = e.N("gwPeak"), InetUsual = e.N("inetUsual"), InetPeak = e.N("inetPeak"), SrvUsual = e.N("srvUsual"), SrvPeak = e.N("srvPeak"),
        LostInet = (int)(e.N("lostInet") ?? 0), LostSrv = (int)(e.N("lostSrv") ?? 0),
        DownUsual = e.N("downUsual"), UpUsual = e.N("upUsual"), DownMax = e.N("downMax"), UpMax = e.N("upMax"), CpuMax = e.N("cpuMax"),
        OldTraffic = e.TryGetProperty("oldTraffic", out var old) && old.ValueKind == JsonValueKind.True, WifiUsual = e.N("wifiUsual"), WifiMin = e.N("wifiMin"),
        Procs = e.A("procs").Select(p => new NetLagProc(p.S("name") ?? "?", p.N("down") ?? 0, p.N("up") ?? 0)).ToList(),
    }).ToList();
}

/// <summary>A list of network lags: when, how long, where from (a coloured chip) and what happened, newest first.</summary>
public sealed class NetLagList : StackPanel
{
    public NetLagList(IEnumerable<NetLag> lags, int max, bool showGame, string empty)
    {
        var list = lags.Take(max).ToList();
        if (list.Count == 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Palette.Brush(Palette.Pos), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Page.Label(empty, 13.5));
            Children.Add(row);
            return;
        }
        var first = true;
        foreach (var l in list)
        {
            if (!first) Children.Add(Ui.Rule());
            first = false;
            var g = new Grid { Margin = new Thickness(0, 10, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var when = new StackPanel();
            when.Children.Add(new TextBlock { Text = l.Start.Date == DateTime.Today ? l.Start.ToString("HH:mm:ss") : $"{Fmt.ShortDate(l.Start)} {l.Start:HH:mm}", FontFamily = Palette.Mono, FontSize = 13, Foreground = Palette.Brush(Palette.Soft) });
            var dur = l.Seconds < 60 ? $"{Palette.Num(l.Seconds, 0)} s" : $"{Palette.Num(l.Seconds / 60, 1)} min";
            var sub = dur + (showGame && l.Exe is { } x ? $" · {History.Game(x).Name}" : "");
            when.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Palette.Brush(Palette.Muted), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            g.Children.Add(when);
            var body = new StackPanel();
            var tone = NetLag.Tone(l.Cause);
            body.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 1, 8, 2), CornerRadius = new CornerRadius(9),
                Background = Palette.Brush(tone, 0.16), BorderBrush = Palette.Brush(tone, 0.5), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = l.CauseName, FontSize = 12, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Text) },
            });
            body.Children.Add(new TextBlock { Text = l.Explain(), FontSize = 13.5, Foreground = Palette.Brush(Palette.Text), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            Grid.SetColumn(body, 1);
            g.Children.Add(body);
            Children.Add(g);
        }
    }
}
