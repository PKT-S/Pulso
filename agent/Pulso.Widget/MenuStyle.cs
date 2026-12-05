using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pulso.Widget;

/// <summary>
/// The right-click menu drawn like the app (dark panel, rounded, an icon column, a switch for what is on or off, the
/// current value or key on the right). Windows' own templates paint submenus on a light ground, where the app's white
/// text cannot be read: every part of the menu has its template here.
/// </summary>
public static class MenuStyle
{
    private const string Xaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <SolidColorBrush x:Key="MBg" Color="#1a1a21"/>
          <SolidColorBrush x:Key="MEdge" Color="#30303b"/>
          <SolidColorBrush x:Key="MHot" Color="#282833"/>
          <SolidColorBrush x:Key="MText" Color="#f2f2f5"/>
          <SolidColorBrush x:Key="MMuted" Color="#8b8d96"/>
          <SolidColorBrush x:Key="MAccent" Color="#5b9cff"/>
          <SolidColorBrush x:Key="MTrack" Color="#2e2e38"/>

          <ControlTemplate x:Key="MPanel" TargetType="ContentControl">
            <Border Margin="0,0,12,12" Padding="6" CornerRadius="10" Background="{StaticResource MBg}" BorderBrush="{StaticResource MEdge}" BorderThickness="1">
              <Border.Effect><DropShadowEffect BlurRadius="16" ShadowDepth="4" Direction="290" Opacity="0.5" Color="#000000"/></Border.Effect>
              <ContentPresenter/>
            </Border>
          </ControlTemplate>

          <Style TargetType="ContextMenu">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="SnapsToDevicePixels" Value="True"/>
            <Setter Property="HasDropShadow" Value="False"/>
            <Setter Property="Foreground" Value="{StaticResource MText}"/>
            <Setter Property="FontSize" Value="13"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ContextMenu">
                  <ContentControl Template="{StaticResource MPanel}" MinWidth="264">
                    <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
                  </ContentControl>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style x:Key="{x:Static MenuItem.SeparatorStyleKey}" TargetType="Separator">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Focusable" Value="False"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Separator">
                  <Border Height="1" Margin="10,5,10,5" Background="#272730"/>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="MenuItem">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Foreground" Value="{StaticResource MText}"/>
            <Setter Property="FontSize" Value="13"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="MenuItem">
                  <Grid SnapsToDevicePixels="True">
                    <Border x:Name="Bd" CornerRadius="6" Background="Transparent" Padding="10,0,10,0" MinHeight="32">
                      <Grid>
                        <Grid.ColumnDefinitions>
                          <ColumnDefinition Width="28"/>
                          <ColumnDefinition Width="*"/>
                          <ColumnDefinition Width="Auto"/>
                        </Grid.ColumnDefinitions>
                        <ContentPresenter x:Name="Ic" ContentSource="Icon" Width="16" Height="16" HorizontalAlignment="Left" VerticalAlignment="Center"/>
                        <Path x:Name="Chk" Visibility="Collapsed" Data="M2 8.5 L6.2 12.5 L14 3.5" Stroke="{StaticResource MAccent}" StrokeThickness="2"
                              StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="14" Height="14" Stretch="Uniform"
                              HorizontalAlignment="Left" VerticalAlignment="Center" Margin="1,0,0,0"/>
                        <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="False" VerticalAlignment="Center" Margin="0,7,0,7"/>
                        <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center" Margin="18,0,0,0">
                          <TextBlock x:Name="Gesture" Text="{TemplateBinding InputGestureText}" Foreground="{StaticResource MMuted}" FontSize="12" VerticalAlignment="Center"/>
                          <Border x:Name="Switch" Visibility="Collapsed" Width="30" Height="18" CornerRadius="9" Background="{StaticResource MTrack}" VerticalAlignment="Center">
                            <Ellipse x:Name="Knob" Width="12" Height="12" Fill="{StaticResource MMuted}" HorizontalAlignment="Left" Margin="3,0,3,0"/>
                          </Border>
                          <Path x:Name="Arrow" Visibility="Collapsed" Data="M0 0 L4 4 L0 8" Stroke="{StaticResource MMuted}" StrokeThickness="1.6"
                                StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" Width="5" Height="9" Stretch="Uniform"
                                VerticalAlignment="Center" Margin="10,0,0,0"/>
                        </StackPanel>
                      </Grid>
                    </Border>
                    <Popup x:Name="PART_Popup" Placement="Right" HorizontalOffset="4" VerticalOffset="-7" AllowsTransparency="True" Focusable="False"
                           PopupAnimation="Fade" IsOpen="{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}">
                      <ContentControl Template="{StaticResource MPanel}" MinWidth="220">
                        <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
                      </ContentControl>
                    </Popup>
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property="Role" Value="SubmenuHeader">
                      <Setter TargetName="Arrow" Property="Visibility" Value="Visible"/>
                    </Trigger>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Chk" Property="Visibility" Value="Visible"/>
                      <Setter TargetName="Ic" Property="Visibility" Value="Hidden"/>
                    </Trigger>
                    <Trigger Property="Tag" Value="switch">
                      <Setter TargetName="Chk" Property="Visibility" Value="Collapsed"/>
                      <Setter TargetName="Ic" Property="Visibility" Value="Visible"/>
                      <Setter TargetName="Switch" Property="Visibility" Value="Visible"/>
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="switch"/>
                        <Condition Property="IsChecked" Value="True"/>
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Switch" Property="Background" Value="{StaticResource MAccent}"/>
                      <Setter TargetName="Knob" Property="Fill" Value="#ffffff"/>
                      <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                    </MultiTrigger>
                    <Trigger Property="IsHighlighted" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{StaticResource MHot}"/>
                      <Setter TargetName="Arrow" Property="Stroke" Value="{StaticResource MText}"/>
                    </Trigger>
                    <Trigger Property="IsSubmenuOpen" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{StaticResource MHot}"/>
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="danger"/>
                        <Condition Property="IsHighlighted" Value="True"/>
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="#3a1d26"/>
                      <Setter Property="Foreground" Value="#ff8aa0"/>
                    </MultiTrigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter TargetName="Bd" Property="Opacity" Value="0.42"/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    private static ResourceDictionary? _dict;
    public static ResourceDictionary Dict => _dict ??= (ResourceDictionary)XamlReader.Parse(Xaml);

    /// <summary>A menu in this style (its items and submenus take it from the menu's resources).</summary>
    public static ContextMenu Menu()
    {
        var m = new ContextMenu { FontFamily = Palette.Sans };
        m.Resources.MergedDictionaries.Add(Dict);
        m.Style = (Style)Dict[typeof(ContextMenu)];
        return m;
    }

    /// <summary>The panel the menus are drawn on, for other popups (the placement picker).</summary>
    public static Border Panel(UIElement child) => new()
    {
        Margin = new Thickness(0, 0, 12, 12), Padding = new Thickness(14), CornerRadius = new CornerRadius(12),
        Background = Palette.Brush(Palette.Hex("#1a1a21")), BorderBrush = Palette.Brush(Palette.Hex("#30303b")), BorderThickness = new Thickness(1),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Direction = 290, Opacity = 0.5, Color = Colors.Black },
        Child = child,
    };

    // the menu's icons, 16 × 16, drawn as strokes like the app's
    public static readonly Geometry Expand = Geometry.Parse("M2 6 V2 H6 M10 2 H14 V6 M14 10 V14 H10 M6 14 H2 V10");
    public static readonly Geometry Chart = Geometry.Parse("M2 14 H14 M4 11 V8 M8 11 V3 M12 11 V6");
    public static readonly Geometry Help = Geometry.Parse("M8 1.5 A6.5 6.5 0 1 1 7.99 1.5 Z M5.9 6.1 A2.1 2.1 0 1 1 8.7 8.1 C8.1 8.4 8 8.9 8 9.6 M8 11.9 V12");
    public static readonly Geometry Minimize = Geometry.Parse("M1.5 3 H14.5 V13 H1.5 Z M5 10 H11");
    public static readonly Geometry Place = Geometry.Parse("M1.5 3 H14.5 V13 H1.5 Z M8 3 V13 M8 8 H14.5");
    public static readonly Geometry Opacity = Geometry.Parse("M8 1.8 A6.2 6.2 0 1 1 7.99 1.8 Z M8 1.8 V14.2 M8 5 H12.6 M8 8 H14 M8 11 H12.6");
    public static readonly Geometry Layers = Geometry.Parse("M8 2 L14.5 5.5 L8 9 L1.5 5.5 Z M1.5 9 L8 12.5 L14.5 9");
    public static readonly Geometry Lock = Geometry.Parse("M3.5 7.5 H12.5 V14 H3.5 Z M5.5 7.5 V5 A2.5 2.5 0 0 1 10.5 5 V7.5");
    public static readonly Geometry Reset = Geometry.Parse("M2.6 8 A5.4 5.4 0 1 0 4.2 4.2 M2.5 1.8 V4.8 H5.5");
    public static readonly Geometry Bell = Geometry.Parse("M4 11 V7 A4 4 0 0 1 12 7 V11 L13.2 12.2 H2.8 Z M6.5 14.3 H9.5");
    public static readonly Geometry Fan = Geometry.Parse("M8 6.6 C6.2 2.4 8.9 1 10.6 2.4 C11.8 3.5 10.4 5.7 8 6.6 M9.3 8.9 C13.9 9.4 13.8 12.5 11.7 13.2 C10.2 13.7 9 11.4 9.3 8.9 M6.7 8.6 C3.9 12.3 1.3 10.6 1.6 8.4 C1.9 6.9 4.5 6.8 6.7 8.6");
    public static readonly Geometry Flag = Geometry.Parse("M3.5 14.5 V2 M3.5 2.5 H12.5 L10.5 5.8 L12.5 9 H3.5");

    public static Path Icon(Geometry g) => Icons.Stroke(g, Palette.Soft, 15);
}
