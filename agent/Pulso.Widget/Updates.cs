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

/// <summary>
/// «Hay una versión nueva»: twice a day the widget (never the agent, which runs as administrator) asks GitHub for the
/// latest release of Pulso and, if it is newer than the one installed, says so. It only reads the version number: it
/// downloads nothing and runs nothing. Installing stays the user's double click on «Instalar Pulso.cmd».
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

    /// <summary>A newer stable release than the installed one, or null (none, no network, or compiled from the source).</summary>
    public static async Task<(string Tag, DateTime? Published)?> Newer()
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
            DateTime? published = doc.RootElement.TryGetProperty("published_at", out var p) && p.TryGetDateTime(out var d) ? d.ToLocalTime() : null;
            // A newer number, or the final of the pre-release installed (v1.1.0 over v1.1.0-beta).
            var cmp = latest.Version.CompareTo(mine.Version);
            return cmp > 0 || (cmp == 0 && mine.Pre) ? (tag, published) : null;
        }
        catch { return null; } // offline, GitHub down, rate limited: try again later
    }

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
/// brand gradient and a light that runs once along its edge. «Descargar» opens the release page; «Ahora no» stops
/// asking about that version (Ajustes keeps the link).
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

    public event Action<string>? Download, Later;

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
        text.Children.Add(new TextBlock
        {
            Text = "Descarga el ZIP y abre «Instalar Pulso.cmd». Tus sesiones y ajustes se quedan.",
            FontSize = 12.5, LineHeight = 18, Foreground = Palette.Brush(Palette.Muted), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(new Btn("Descargar", () => { if (_tag is { } t) { Hide(); Download?.Invoke(t); } }, primary: true, height: 32));
        var later = new Btn("Ahora no", () => { if (_tag is { } t) { Hide(); Later?.Invoke(t); } }, height: 32) { Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(later);
        text.Children.Add(buttons);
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

    /// <summary>Scales the card with the widget, like the messages at the top.</summary>
    public double Scale { set { _scale.ScaleX = _scale.ScaleY = Math.Clamp(value, 0.8, 1.4); Scrim.Height = 300 * _scale.ScaleY; } }

    public void Show(string tag, DateTime? published, string installed)
    {
        _tag = tag;
        _version.Text = tag;
        _sub.Text = published is { } p ? $"Salió {Updates.Ago(p)}. Tienes la {installed}." : $"Tienes la {installed}.";
        Visibility = Scrim.Visibility = Visibility.Visible;
        _in.To(1);
        // the glint crosses the edge once, after the card has settled
        var run = Motion.Rate(new DoubleAnimation(-0.7, 0.7, TimeSpan.FromSeconds(1.4)) { BeginTime = TimeSpan.FromSeconds(0.35), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        _glint.BeginAnimation(TranslateTransform.XProperty, run);
    }

    public void Hide() => _in.To(0);
}
