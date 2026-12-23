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
    internal const string FeedbackUrl = "https://github.com/Qiu-Cool/DesktopSnapshots/issues/new";

    static void Frame(Window window, UIElement content, string name)
    {
        // 保留系统非客户区样式，由桌面窗口管理器绘制窗外阴影。标题和按钮仍由应用绘制。
        window.WindowStyle = WindowStyle.SingleBorderWindow;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 47, ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(MainView).Assembly.Location);
        window.Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var surface = new DockPanel { Background = Brushes.White };
        var frame = new Border
        {
            Child = surface, BorderBrush = Ink("#B9BEC0"), BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true, UseLayoutRounding = true
        };
        window.Content = frame;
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
        FrameworkElement caption = brand;
        if (window is MainView main)
        {
            // 只有图标和名称接收点击，标题栏其余区域仍可拖动。
            var link = Key("", "到GitHub上反馈问题", () =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FeedbackUrl) { UseShellExecute = true }); }
                catch { main.Warn(main, "无法打开浏览器", "请在浏览器中打开 " + FeedbackUrl); }
            });
            link.FontFamily = window.FontFamily;
            link.Width = double.NaN;
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.VerticalAlignment = VerticalAlignment.Center;
            link.Cursor = System.Windows.Input.Cursors.Hand;
            link.Margin = new Thickness(11, 0, 0, 0);
            brand.Margin = new Thickness(6, 0, 6, 0);
            link.Content = brand;
            caption = link;
        }
        var head = Box(Bar(caption, minimize, maximize, close), "#FFFFFF", 0, 0);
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
            frame.BorderThickness = new Thickness(large ? 0 : 1);
            frame.Margin = large ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        };
    }
}
