using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>Where the pages send the user (implemented by the window).</summary>
public interface INav
{
    void Live();
    void Analysis();
    void Session(SessionRow s);
    void PickCompare(SessionRow a);
    void Compare(SessionRow a, SessionRow b);
    void Back();
    /// <summary>A message at the bottom of the window, with an optional action.</summary>
    void Toast(string text, System.Windows.Media.Color tone, string? action = null, Action? act = null);
}

/// <summary>
/// A page of the app beside «En vivo»: a fixed header (title, a line under it, controls and the tab switch on the
/// right) over a body that scrolls. Laid out at the dashboard's pixel sizes and scaled with the window, like the live view.
/// </summary>
public abstract class Page : Grid
{
    protected readonly INav Nav;
    protected readonly StackPanel HeadLeft = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    protected readonly StackPanel HeadRight = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    public readonly Border TabsSlot = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    protected readonly Scroller Scroll = new();
    protected readonly StackPanel Body = new() { Margin = new Thickness(0, 0, 8, 24) };
    // the same title row as «En vivo» (FullView.TitleRow): 32 px high, the mark, a 26 px title and the line beside it
    protected readonly TextBlock H1 = new() { FontSize = 26, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center };
    protected readonly SwapText Subline = new(0, 6, 0.28) { FontSize = 14, Foreground = Palette.Brush(Palette.Soft), FontFamily = Palette.Sans, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly List<Card> _cards = [];
    private readonly Border _backBtn;

    /// <summary>There is a screen behind this one: the arrow shows (not on the tabs' own pages, opened afresh).</summary>
    public bool CanGoBack { set => _backBtn.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
    private readonly DockPanel _head;
    private double _width;
    private bool _entered;

    protected Page(INav nav)
    {
        Nav = nav;
        Margin = new Thickness(16);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // One row, exactly as the live view's: the tabs stay in the same place on every page.
        var head = _head = new DockPanel { LastChildFill = true, Height = 32, Margin = new Thickness(0, 0, 0, 16) };
        var mark = new MarkView { Width = 30, Height = 30, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        // the back arrow, first, when there is a screen to go back to (Esc and the mouse's back button do the same)
        var arrow = Icons.Stroke(Icons.Back, Palette.Soft, 14);
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        var back = _backBtn = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = Palette.Brush(Palette.Muted, 0.25), BorderThickness = new Thickness(1), Background = Brushes.Transparent, Child = arrow, ToolTip = "Volver (Esc)",
        };
        back.MouseEnter += (_, _) => { back.Background = Palette.Brush(Palette.Muted, 0.12); arrow.Stroke = Palette.Brush(Palette.Text); };
        back.MouseLeave += (_, _) => { back.Background = Brushes.Transparent; arrow.Stroke = Palette.Brush(Palette.Soft); };
        Press.Click(back, nav.Back);
        HeadLeft.Children.Add(H1);
        HeadRight.Children.Add(TabsSlot);
        DockPanel.SetDock(back, Dock.Left); DockPanel.SetDock(mark, Dock.Left); DockPanel.SetDock(HeadLeft, Dock.Left); DockPanel.SetDock(HeadRight, Dock.Right);
        HeadRight.Margin = new Thickness(0, -6, 0, -6); // controls up to 44 px tall overhang the row, as the tabs do in the live view
        head.Children.Add(back); head.Children.Add(mark); head.Children.Add(HeadLeft); head.Children.Add(HeadRight); head.Children.Add(Subline);
        Children.Add(head);
        SetRow(Scroll, 1);
        Scroll.Content = Body;
        Children.Add(Scroll);
        // Test aid (with a demo): PULSO_WIDGET_SCROLL=<px> scrolls the page down a few seconds after it opens.
        if (Program.Demo && double.TryParse(Environment.GetEnvironmentVariable("PULSO_WIDGET_SCROLL"), out var sy))
            Loaded += async (_, _) => { await Task.Delay(6000); Scroll.ScrollTo(sy); };
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - _width) < 1) return;
            _width = e.NewSize.Width;
            Layout(_width - 8);
        };
    }

    /// <summary>
    /// The whole page as a picture (header and every card, not only what is scrolled into view), at twice its size so it
    /// stays sharp, on the app's own background. Nothing leaves the PC: it is only saved where the caller says.
    /// </summary>
    public System.Windows.Media.Imaging.BitmapSource Picture()
    {
        const double k = 2, pad = 24;
        double w = Math.Max(_head.ActualWidth, Body.ActualWidth), hh = _head.ActualHeight + 16, bh = Body.ActualHeight;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Palette.Brush(Palette.Ground), null, new Rect(0, 0, w + 2 * pad, hh + bh + 2 * pad));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(_head) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left },
                null, new Rect(pad, pad, _head.ActualWidth, _head.ActualHeight));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(Body) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left, AlignmentY = System.Windows.Media.AlignmentY.Top },
                null, new Rect(pad, pad + hh, Body.ActualWidth, bh));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling((w + 2 * pad) * k), (int)Math.Ceiling((hh + bh + 2 * pad) * k), 96 * k, 96 * k,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Keys while the page is shown (Esc is handled by the window: back).</summary>
    public virtual void Key(System.Windows.Input.KeyEventArgs e) { }

    /// <summary>Lays the body out for its width (in the dashboard's pixels).</summary>
    protected abstract void Layout(double width);

    /// <summary>A card of the page, sized like the dashboard's analysis cards.</summary>
    protected Card NewCard(Color tone, string? title)
    {
        var c = new Card(tone, title == "" ? null : title) { ClipToBounds = true };
        c.Web(false);
        _cards.Add(c);
        return c;
    }

    public double CacheScale { set { foreach (var c in _cards) c.CacheScale = value; foreach (var t in this.Descendants<TimeChart>()) t.CacheScale = value; } }

    /// <summary>The cards spring into place one after the other when the page opens.</summary>
    protected void EnterOnce(params FrameworkElement[] items)
    {
        if (_entered) return;
        _entered = true;
        for (var i = 0; i < items.Length; i++) Ui.Enter(items[i], i * 0.06);
    }

    // ------------------------------------------------------------------ small builders
    public static TextBlock Label(string text, double size = 13, Color? c = null) => Ui.Text(size, c ?? Palette.Muted, null, text);
    public static TextBlock SectionTitle(string text) => new() { Text = text, FontSize = 22, FontFamily = Palette.Sans, FontWeight = FontWeights.Bold, Foreground = Palette.Brush(Palette.Text), Margin = new Thickness(0, 0, 0, 14) };

    /// <summary>.grad-text in the game's (or area's) colour.</summary>
    public static Brush GradText(Color tone)
    {
        var mix = Color.FromRgb((byte)(tone.R * 0.7 + 255 * 0.3), (byte)(tone.G * 0.7 + 255 * 0.3), (byte)(tone.B * 0.7 + 255 * 0.3));
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0.42), EndPoint = new Point(1, 0.58) };
        g.GradientStops.Add(new GradientStop(Colors.White, 0.2));
        g.GradientStops.Add(new GradientStop(mix, 0.6));
        g.GradientStops.Add(new GradientStop(Colors.White, 0.9));
        return Palette.Frozen(g);
    }

    /// <summary>A label and a value at either end of a row, with a rule above (the dashboard's table-like lines).</summary>
    public static Grid Line(UIElement left, UIElement right, double height = 36, bool rule = true)
    {
        var g = new Grid { Height = height };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (rule) { var r = Ui.Rule(); SetColumnSpan(r, 2); g.Children.Add(r); }
        g.Children.Add(left);
        SetColumn(right, 1); g.Children.Add(right);
        return g;
    }

    /// <summary>A grid of <paramref name="cols"/> equal columns with gaps, filled in order (spans allowed).</summary>
    public static Grid Columns(int cols, double gap, IEnumerable<(UIElement E, int Span)> items)
    {
        var g = new Grid { Margin = new Thickness(-gap / 2, 0, -gap / 2, 0) };
        for (var i = 0; i < cols; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int col = 0, row = 0;
        foreach (var (e, span0) in items)
        {
            var span = Math.Min(span0, cols);
            if (col + span > cols) { col = 0; row++; }
            while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (e is FrameworkElement fe) fe.Margin = new Thickness(gap / 2, 0, gap / 2, gap);
            Detach(e);
            SetRow(e, row); SetColumn(e, col); SetColumnSpan(e, span);
            g.Children.Add(e);
            col += span;
        }
        return g;
    }

    public static void Detach(UIElement e)
    {
        switch (VisualTreeHelper.GetParent(e) ?? LogicalTreeHelper.GetParent(e))
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl cc: cc.Content = null; break;
        }
    }
}

public static class TreeExt
{
    public static IEnumerable<T> Descendants<T>(this DependencyObject root) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in c.Descendants<T>()) yield return d;
        }
    }
}

/// <summary>
/// The list of sessions (the dashboard's table): start, game, length, FPS, 1% low, hottest GPU, ping and stutters.
/// A row lights in its game's colour under the pointer; clicking opens the session.
/// </summary>
public sealed class SessionTable : StackPanel
{
    private static readonly (string Head, double Width, bool Right)[] Cols =
    [
        ("Inicio", 1.25, false), ("Juego", 1.6, false), ("Duración", 1, true), ("FPS medio", 0.85, true), ("1% low", 0.8, true),
        ("GPU máx.", 0.85, true), ("Ping", 0.8, true), ("Tirones", 0.75, true),
    ];
    private readonly Action<SessionRow> _open;
    private readonly long? _highlight;

    /// <summary><paramref name="highlight"/>: a row shown lit; with <paramref name="tag"/> it also carries that label and
    /// is not a link (the session already chosen, in «Comparar»).</summary>
    public SessionTable(IEnumerable<SessionRow> rows, Action<SessionRow> open, long? highlight = null, int stagger = 12, string? tag = null)
    {
        _open = open; _highlight = highlight;
        Children.Add(Row(Cols.Select(c => (UIElement)Cell(c.Head, c.Right, Palette.Muted, 12, Palette.SansMedium)).ToArray(), 38, null, false));
        var i = 0;
        foreach (var s in rows)
        {
            var g = History.Game(s.Game);
            var game = new StackPanel { Orientation = Orientation.Horizontal };
            game.Children.Add(new GameChip(g));
            var name = Cell(g.Name, false, Palette.Text); name.Margin = new Thickness(8, 0, 0, 0);
            game.Children.Add(name);
            var chosen = s.Id == _highlight && tag is not null;
            if (chosen)
                game.Children.Add(new Border
                {
                    Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(8, 1, 8, 2), CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center,
                    Background = Palette.Brush(g.Color, 0.18), BorderBrush = Palette.Brush(g.Color, 0.55), BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = tag, FontSize = 11.5, FontFamily = Palette.SansMedium, Foreground = Palette.Brush(Palette.Text) },
                });
            var start = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontFamily = Palette.Mono, FontSize = 13.5, Foreground = Palette.Brush(Palette.Soft) };
            start.Inlines.Add(new System.Windows.Documents.Run(Fmt.IsoDate(s.Start) + " "));
            start.Inlines.Add(new System.Windows.Documents.Run(Fmt.Clock(s.Start)) { Foreground = Palette.Brush(Palette.Muted), FontSize = 12.5 });
            var cells = new UIElement[]
            {
                start, game, Num(Ui.Duration(s.Minutes)), Num(Palette.Num(s.Fps, 0), Palette.Text), Num(Palette.Num(s.Low, 0)),
                Num(s.GpuMax is null ? "—" : $"{Palette.Num(s.GpuMax, 0)} °C"), Num(s.Ping is null ? "—" : $"{Palette.Num(s.Ping, 0)} ms", s.Ping is null ? Palette.Muted : Palette.Soft),
                Num(s.Stutters.ToString(Palette.Es)),
            };
            var row = Row(cells, 44, g.Color, true, s.Id == _highlight);
            var row0 = s;
            if (!chosen) Press.Click(row, () => _open(row0));
            if (i < stagger) Slide(row, i * 0.025);
            Children.Add(row);
            i++;
        }
    }

    private static TextBlock Cell(string t, bool right, Color c, double size = 14, FontFamily? f = null) => new()
    {
        Text = t, FontSize = size, FontFamily = f ?? Palette.Sans, Foreground = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
    };
    private static TextBlock Num(string t, Color? c = null) => Cell(t, true, c ?? Palette.Soft, 13.5, Palette.Mono);

    private static Grid Row(UIElement[] cells, double h, Color? tone, bool rule, bool on = false)
    {
        var g = new Grid { Height = h };
        foreach (var c in Cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.Width, GridUnitType.Star) });
        if (tone is { } t)
        {
            // hover: a wash of the game's colour and a bar on the left edge
            var wash = new Grid { IsHitTestVisible = false };
            wash.Children.Add(new Border { Background = Palette.Brush(t, 0.08), CornerRadius = new CornerRadius(6) });
            wash.Children.Add(new Rectangle { Width = 3, HorizontalAlignment = HorizontalAlignment.Left, Fill = Palette.Brush(t), RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 6, 0, 6) });
            Grid.SetColumnSpan(wash, cells.Length);
            g.Children.Add(wash);
            Press.Hover(g, wash);
            if (on) { g.MouseLeave += (_, _) => wash.Opacity = 1; wash.Opacity = 1; }
        }
        if (rule) { var r = Ui.Rule(); Grid.SetColumnSpan(r, cells.Length); g.Children.Add(r); }
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is FrameworkElement fe) fe.Margin = new Thickness(12, 0, 12, 0);
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    private static void Slide(FrameworkElement e, double delay)
    {
        var tt = new TranslateTransform(-8, 0);
        e.RenderTransform = tt; e.Opacity = 0;
        var d = new Duration(TimeSpan.FromSeconds(0.3));
        var o = Motion.Rate(new System.Windows.Media.Animation.DoubleAnimation(0, 1, d) { BeginTime = TimeSpan.FromSeconds(delay), FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        o.Completed += (_, _) => { e.Opacity = 1; e.RenderTransform = null; };
        e.BeginAnimation(OpacityProperty, o);
        tt.BeginAnimation(TranslateTransform.XProperty, Motion.Rate(new System.Windows.Media.Animation.DoubleAnimation(-8, 0, d) { BeginTime = TimeSpan.FromSeconds(delay), EasingFunction = Motion.Spring }));
    }
}
