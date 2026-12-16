using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pulso.Widget;

/// <summary>A newer release; <see cref="Signed"/> once the maintainer has signed it (Pulso-win-x64.zip.sig), the only
/// kind the agent installs; <see cref="Notes"/>, what it brings (the release's bullet points, as plain text).</summary>
public sealed record Release(string Tag, DateTime? Published, bool Signed, IReadOnlyList<string> Notes);

/// <summary>What the agent says while it updates Pulso (GET/POST /api/update, Updater.cs), and how the last update ended.</summary>
public sealed record AgentUpdate(string Phase, string? Tag, int? Percent, string? Error, string? Unavailable, LastUpdate? Last = null)
{
    public bool Busy => Phase is "checking" or "downloading" or "verifying" or "installing";
}

/// <summary>The last update (install.ps1's resultado.txt): ok, rolledback (the new version did not start and the one
/// before is back) or failed (nothing changed).</summary>
public sealed record LastUpdate(string Version, string? From, DateTime? When, string Result, string? Text)
{
    /// <summary>In a sentence: «De la v1.2.0 a la v1.2.1, ayer: instalada.»</summary>
    public string Words => Result switch
    {
        "ok" => $"{(From is null ? $"A la {Version}" : $"De la {From} a la {Version}")}{(When is { } w ? $", {Updates.Ago(w)}" : "")}: instalada.",
        "rolledback" => Text ?? $"La {Version} no arrancó en este PC y se ha vuelto a la anterior.",
        _ => Text ?? $"No se pudo instalar la {Version}.",
    };
}

/// <summary>
/// «Hay una versión nueva»: twice a day the widget asks GitHub for the latest release of Pulso and, if it is newer than
/// the one installed, says so. «Actualizar» asks the agent to install it (Updater.cs): the agent downloads it, checks
/// the maintainer's signature and installs it with no permission prompt, and Pulso opens again. A copy that cannot do
/// that (compiled from the source, or a version from before the signatures) offers the release page instead.
/// The installed version is the release.txt that install.ps1 copies into Program Files with a prebuilt release; a copy
/// compiled from the source has none, and is never told to update.
/// </summary>
public static partial class Updates
{
    public const string Repo = "PKT-S/Pulso";
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repo}/releases/latest");

    [GeneratedRegex(@"^v(\d{1,4})\.(\d{1,4})\.(\d{1,4})$")] private static partial Regex Stable();
    [GeneratedRegex(@"^v(\d{1,4})\.(\d{1,4})\.(\d{1,4})([-.][0-9A-Za-z.-]{1,40})?$")] private static partial Regex AnyVersion();

    /// <summary>The installed release ("v1.0.1"), or null when it was compiled from the source.</summary>
    public static readonly string? Installed = ReadInstalled();

    private static string? ReadInstalled()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "release.txt");
            var fi = new FileInfo(file);
            if (!fi.Exists || fi.Length > 4096) return null;
            foreach (var line in File.ReadLines(file))
                if (line.StartsWith("version=", StringComparison.Ordinal) && AnyVersion().IsMatch(line[8..].Trim())) return line[8..].Trim();
        }
        catch { /* unreadable: treated as compiled from the source */ }
        return null;
    }

    /// <summary>The release page of a version (built from a checked tag, never from what the server sends).</summary>
    public static string Page(string tag) => $"https://github.com/{Repo}/releases/tag/{tag}";

    public static void Open(string tag)
    {
        if (!Stable().IsMatch(tag)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Page(tag)) { UseShellExecute = true })?.Dispose(); }
        catch { /* no browser */ }
    }

    /// <summary>When GitHub last answered which release is the latest (null: not yet in this run).</summary>
    public static DateTime? LastChecked { get; private set; }

    /// <summary>A newer stable release than the installed one, or null (none, no network, or compiled from the source).</summary>
    public static async Task<Release?> Newer()
    {
        if (Installed is null || Parse(Installed) is not { } mine) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 256 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Pulso-widget");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(Latest));
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (Parse(tag) is not { } latest || !Stable().IsMatch(tag)) return null;
            LastChecked = DateTime.Now;
            DateTime? published = doc.RootElement.TryGetProperty("published_at", out var p) && p.TryGetDateTime(out var d) ? d.ToLocalTime() : null;
            var signed = doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array
                         && assets.EnumerateArray().Any(a => a.TryGetProperty("name", out var n) && n.GetString() == "Pulso-win-x64.zip.sig");
            // A newer number, or the final of the pre-release installed (v1.1.0 over v1.1.0-beta).
            var cmp = latest.Version.CompareTo(mine.Version);
            var body = doc.RootElement.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
            return cmp > 0 || (cmp == 0 && mine.Pre) ? new Release(tag, published, signed, Notes(body)) : null;
        }
        catch { return null; } // offline, GitHub down, rate limited: try again later
    }

    [GeneratedRegex(@"\s+by @[\w-]+ in https://\S+$")] private static partial Regex ByWhom();
    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();

    /// <summary>
    /// What a release brings, from its notes on GitHub: the bullet points («* » or «- »), at most four, as plain text
    /// (links keep their words, the «by @someone in https://…» GitHub adds goes, and so do bold and code marks). Shown
    /// as text, never as a link or markup.
    /// </summary>
    public static List<string> Notes(string? body)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(body)) return list;
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (!(line.StartsWith("* ") || line.StartsWith("- "))) continue;
            line = ByWhom().Replace(Link().Replace(line[2..], "$1"), "").Replace("**", "").Replace("`", "").Trim();
            if (line.Length == 0 || line.Contains("://")) continue;
            list.Add(line.Length > 140 ? line[..139].TrimEnd() + "…" : line);
            if (list.Count == 4) break;
        }
        return list;
    }

    private static readonly HttpClient Agent = new(AgentPipe.Handler, disposeHandler: false) { BaseAddress = AgentPipe.Base, Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>How the agent's update is going, or null if the agent does not answer (or is older than the updates).</summary>
    public static Task<AgentUpdate?> AgentState() => Ask(HttpMethod.Get);

    /// <summary>Asks the agent to install the newest signed release.</summary>
    public static Task<AgentUpdate?> Install() => Ask(HttpMethod.Post);

    private static async Task<AgentUpdate?> Ask(HttpMethod method)
    {
        try
        {
            using var res = await Agent.SendAsync(new HttpRequestMessage(method, "api/update"));
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? I(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
            LastUpdate? last = null;
            if (r.TryGetProperty("last", out var l) && l.ValueKind == JsonValueKind.Object)
            {
                string? L(string k) => l.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                DateTime? when = l.TryGetProperty("when", out var w) && w.ValueKind == JsonValueKind.String && w.TryGetDateTimeOffset(out var d) ? d.LocalDateTime : null;
                if (L("version") is { } v && L("result") is { } outcome) last = new LastUpdate(v, L("from"), when, outcome, L("text"));
            }
            return new AgentUpdate(S("phase") ?? "idle", S("tag"), I("percent"), S("error"), S("unavailable"), last);
        }
        catch { return null; }
    }

    /// <summary>The line the card and the messages show while it updates.</summary>
    public static string Words(AgentUpdate u) => u.Phase switch
    {
        "checking" => "Buscando la versión nueva…",
        "downloading" => u.Percent is { } p ? $"Descargando… {p} %" : "Descargando…",
        "verifying" => "Comprobando la firma…",
        "installing" => "Instalando: Pulso se cierra y vuelve a abrirse en unos segundos…",
        "failed" => u.Error ?? "No se ha podido actualizar.",
        _ => "",
    };

    private static (Version Version, bool Pre)? Parse(string tag)
    {
        var m = AnyVersion().Match(tag);
        if (!m.Success) return null;
        return (new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)), m.Groups[4].Success);
    }

    /// <summary>"hoy", "ayer", "hace 3 días".</summary>
    public static string Ago(DateTime when)
    {
        var days = (int)(DateTime.Today - when.Date).TotalDays;
        return days <= 0 ? "hoy" : days == 1 ? "ayer" : $"hace {days} días";
    }
}

/// <summary>
/// The new-version card: rises from the bottom of the widget with the brand mark drawing its trace, the version in the
/// brand gradient and a light that runs once along its edge. «Actualizar» has the agent install it, and the card follows
/// it (download, signature, install) where the buttons were; «Descargar» opens the release page when this copy cannot
/// update itself; «Ahora no» stops asking about that version (Ajustes keeps the button).
/// </summary>
public sealed class UpdateCard : Border
{
    private readonly Run _version = new();
    private readonly TextBlock _sub = new() { FontSize = 13, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TranslateTransform _y = new(0, 28);
    private readonly ScaleTransform _scale = new(1, 1), _grow = new(0.97, 0.97);
    private readonly TranslateTransform _glint = new(-1, 0);
    private readonly Spring _in;
    private string? _tag;
    private bool _canInstall, _failed;
    private readonly StackPanel _news = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _note = new() { FontSize = 12.5, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Btn _primary, _secondary;
    private readonly StackPanel _progress = new() { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { FontSize = 12.5, Foreground = Palette.Brush(Palette.Text), TextWrapping = TextWrapping.Wrap };
    private readonly ScaleTransform _bar = new(0, 1);
    private readonly Border _track;

    /// <summary>«Actualizar» (and «Reintentar»): the agent installs it. «Descargar»: the release page.</summary>
    public event Action<string>? Install, Download, Later;

    /// <summary>The veil that goes under the card, across the whole widget (added to the window just before the card).</summary>
    public readonly Border Scrim = new() { VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Opacity = 0, Visibility = Visibility.Collapsed };

    public UpdateCard()
    {
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(16, 0, 16, 16); MaxWidth = 420;
        CornerRadius = new CornerRadius(16); BorderThickness = new Thickness(1); Padding = new Thickness(0);
        Background = Palette.Brush(Palette.Hex("#16161c"));
        // Behind it, the widget darkens from the bottom, so the card stands out from the cards it covers.
        var veil = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        veil.GradientStops.Add(new GradientStop(Palette.A(Palette.Ground, 0), 0));
        veil.GradientStops.Add(new GradientStop(Palette.A(Palette.Ground, 0.72), 0.45));
        veil.GradientStops.Add(new GradientStop(Palette.A(Palette.Ground, 0.9), 1));
        Scrim.Background = Palette.Frozen(veil);
        // The edge: the brand gradient.
        var edge = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        edge.GradientStops.Add(new GradientStop(Palette.A(Palette.Frames, 0.75), 0));
        edge.GradientStops.Add(new GradientStop(Palette.A(Palette.Gpu, 0.45), 0.55));
        edge.GradientStops.Add(new GradientStop(Palette.A(Palette.Gpu, 0.15), 1));
        BorderBrush = Palette.Frozen(edge);

        // A soft light from the mark's corner, as on the cards of the full view.
        var glow = new RadialGradientBrush { Center = new Point(0.08, 0.1), GradientOrigin = new Point(0.08, 0.1), RadiusX = 0.75, RadiusY = 1.1 };
        glow.GradientStops.Add(new GradientStop(Palette.A(Palette.Frames, 0.16), 0));
        glow.GradientStops.Add(new GradientStop(Palette.A(Palette.Gpu, 0.05), 0.55));
        glow.GradientStops.Add(new GradientStop(Palette.A(Palette.Gpu, 0), 1));
        var lit = new Border { CornerRadius = new CornerRadius(15), Background = Palette.Frozen(glow), Padding = new Thickness(16, 16, 18, 16) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = new MarkView { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
        grid.Children.Add(mark);

        var text = new StackPanel();
        Grid.SetColumn(text, 1);
        var title = new TextBlock { FontSize = 17, FontFamily = Palette.SansSemi, Foreground = Palette.Brush(Palette.Text) };
        title.Inlines.Add(new Run("Pulso "));
        _version.Foreground = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#7fb2ff"), Palette.Hex("#b9a6ff"), 0));
        title.Inlines.Add(_version);
        title.Inlines.Add(new Run(" ya está aquí"));
        text.Children.Add(title);
        text.Children.Add(_sub);
        text.Children.Add(_news);
        text.Children.Add(_note);
        _primary = new Btn("Actualizar", () =>
        {
            if (_tag is not { } t) return;
            if (_canInstall) Install?.Invoke(t);
            else { Hide(); Download?.Invoke(t); }
        }, primary: true, height: 32);
        // «Ahora no»; after a failure, «Descargar a mano»
        _secondary = new Btn("Ahora no", () =>
        {
            if (_tag is not { } t) return;
            Hide();
            if (_failed) Download?.Invoke(t); else Later?.Invoke(t);
        }, height: 32) { Margin = new Thickness(8, 0, 0, 0) };
        _buttons.Children.Add(_primary);
        _buttons.Children.Add(_secondary);
        text.Children.Add(_buttons);
        // While it installs: what it is doing, and a thin bar in the brand gradient for the download.
        _progress.Children.Add(_status);
        var fill = new Border { CornerRadius = new CornerRadius(2), Background = Palette.Frozen(new LinearGradientBrush(Palette.Hex("#7fb2ff"), Palette.Hex("#b9a6ff"), 0)), RenderTransform = _bar };
        _track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 9, 0, 0), Background = Palette.Brush(Palette.A(Palette.Text, 0.08)), Child = fill, ClipToBounds = true };
        _progress.Children.Add(_track);
        text.Children.Add(_progress);
        grid.Children.Add(text);
        lit.Child = grid;
        // ...and a glint that runs along it once when the card arrives: a narrow band of light slid across the edge.
        var band = new LinearGradientBrush { StartPoint = new Point(0, 0.3), EndPoint = new Point(1, 0.7), RelativeTransform = _glint };
        band.GradientStops.Add(new GradientStop(Palette.A(Palette.Text, 0), 0.38));
        band.GradientStops.Add(new GradientStop(Palette.A(Palette.Text, 0.9), 0.5));
        band.GradientStops.Add(new GradientStop(Palette.A(Palette.Text, 0), 0.62));
        var sheen = new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), BorderBrush = band, Margin = new Thickness(-1), IsHitTestVisible = false };
        var layers = new Grid();
        layers.Children.Add(lit); layers.Children.Add(sheen);
        Child = layers;

        var g = new TransformGroup(); g.Children.Add(_grow); g.Children.Add(_scale); g.Children.Add(_y);
        RenderTransform = g; RenderTransformOrigin = new Point(0.5, 1);
        Visibility = Visibility.Collapsed; Opacity = 0;
        _in = new Spring(220, 24, 0.002, v =>
        {
            Opacity = Scrim.Opacity = Math.Clamp(v, 0, 1);
            _y.Y = (1 - v) * 28;
            _grow.ScaleX = _grow.ScaleY = 0.97 + 0.03 * v;
            if (v <= 0.001) Visibility = Scrim.Visibility = Visibility.Collapsed;
        });
    }

    public bool Showing => Visibility == Visibility.Visible;

    /// <summary>The agent is installing it: the card stays, whatever else happens.</summary>
    public bool Busy { get; private set; }

    /// <summary>Scales the card with the widget, like the messages at the top.</summary>
    public double Scale { set { _scale.ScaleX = _scale.ScaleY = Math.Clamp(value, 0.8, 1.4); Scrim.Height = 300 * _scale.ScaleY; } }

    public void Show(string tag, DateTime? published, string installed, bool canInstall, IReadOnlyList<string>? notes = null)
    {
        _tag = tag;
        // what it brings, one point per row, a long one wrapping under its own text (not under the dot)
        _news.Children.Clear();
        foreach (var n in notes ?? [])
        {
            var row = new DockPanel { Margin = new Thickness(0, _news.Children.Count > 0 ? 2 : 0, 0, 0) };
            var dot = new TextBlock { Text = "•", Width = 14, FontSize = 12.5, LineHeight = 18, Foreground = Palette.Brush(Palette.Frames) };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = n, FontSize = 12.5, LineHeight = 18, Foreground = Palette.Brush(Palette.Soft), TextWrapping = TextWrapping.Wrap });
            _news.Children.Add(row);
        }
        _news.Visibility = _news.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _canInstall = canInstall;
        _version.Text = tag;
        _sub.Text = published is { } p ? $"Salió {Updates.Ago(p)}. Tienes la {installed}." : $"Tienes la {installed}.";
        Buttons(canInstall ? "Se descarga, se comprueba su firma y se instala sola: Pulso se cierra unos segundos y vuelve. Tus sesiones y ajustes se quedan."
                           : "Descarga el ZIP y abre «Instalar Pulso.cmd». Tus sesiones y ajustes se quedan.", failed: false);
        Visibility = Scrim.Visibility = Visibility.Visible;
        _in.To(1);
        // the glint crosses the edge once, after the card has settled
        var run = Motion.Rate(new DoubleAnimation(-0.7, 0.7, TimeSpan.FromSeconds(1.4)) { BeginTime = TimeSpan.FromSeconds(0.35), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        _glint.BeginAnimation(TranslateTransform.XProperty, run);
    }

    public void Hide() { Busy = false; _in.To(0); }

    /// <summary>What the agent is doing; <paramref name="fraction"/> fills the bar (null: hidden).</summary>
    public void Progress(string text, double? fraction)
    {
        Busy = true;
        _buttons.Visibility = Visibility.Collapsed;
        _note.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _status.Text = text;
        _track.Visibility = fraction is null ? Visibility.Collapsed : Visibility.Visible;
        _bar.ScaleX = Math.Clamp(fraction ?? 0, 0, 1);
    }

    /// <summary>It did not install: why, and «Reintentar» / «Descargar a mano».</summary>
    public void Failed(string why) => Buttons(why, failed: true);

    private void Buttons(string note, bool failed)
    {
        Busy = false;
        _failed = failed;
        _note.Text = note;
        _note.Foreground = Palette.Brush(failed ? Palette.Warn : Palette.Muted);
        _note.Visibility = _buttons.Visibility = Visibility.Visible;
        _progress.Visibility = Visibility.Collapsed;
        _primary.Text.Text = failed ? "Reintentar" : _canInstall ? "Actualizar" : "Descargar";
        _secondary.Text.Text = failed ? "Descargar a mano" : "Ahora no";
    }
}
