using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

sealed partial class MainView
{
    static void Frame(Window window, UIElement content, string name)
    {
        window.WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 47, ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(MainView).Assembly.Location);
        window.Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var surface = new DockPanel { Background = Brushes.White };
        window.Content = surface;
        var brand = new DockPanel { Margin = new Thickness(17, 0, 0, 0) };
        Dock(brand, new Image { Source = window.Icon, Width = 30, Height = 30,
             Margin = new Thickness(0, 0, 10, 0) }, System.Windows.Controls.Dock.Left);
        var title = Text(name, window is MainView ? 18 : 15, "#095E57", true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        brand.Children.Add(title);

        Button Key(string glyph, string label, Action click, bool danger = false)
        {
            var b = new Button
            {
                Content = glyph, Width = 47, Height = 39, ToolTip = label, Background = Brushes.Transparent,
                Foreground = Ink("#254744"), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11,
                BorderThickness = new Thickness(0)
            };
            AutomationProperties.SetName(b, label);
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            template.VisualTree = border;
            b.Template = template;
            b.MouseEnter += (_, _) => { b.Background = Ink(danger ? "#C73747" : "#E4F2EF"); if (danger) b.Foreground = Brushes.White; };
            b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; b.Foreground = Ink("#254744"); };
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.Click += (_, _) => click();
            return b;
        }
        var minimize = Key("\uE921", "最小化", () => window.WindowState = WindowState.Minimized);
        var maximize = Key("\uE922", "最大化", () => window.WindowState =
            window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        var close = Key("\uE8BB", "关闭", window.Close, true);
        var head = Box(Bar(brand, minimize, maximize, close), "#FFFFFF", 0, 0);
        head.Height = 54;
        head.Padding = new Thickness(0, 0, 6, 0);
        head.BorderThickness = new Thickness(0, 0, 0, 1);
        head.BorderBrush = Ink("#DCE5E7");
        Dock(surface, head, System.Windows.Controls.Dock.Top);
        surface.Children.Add(content);
        window.StateChanged += (_, _) =>
        {
            bool large = window.WindowState == WindowState.Maximized;
            maximize.Content = large ? "\uE923" : "\uE922";
            maximize.ToolTip = large ? "还原" : "最大化";
            AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
            surface.Margin = large ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        };
    }
}
