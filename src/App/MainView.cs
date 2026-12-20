using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

sealed partial class MainView : Window
{
    readonly Store store;
    readonly StackPanel nav = new(), body = new(), foot = new();
    readonly TextBlock status = Text("", 13, "#385B60");
    readonly DockPanel layout = new();
    readonly Button add = Btn("＋  新建快照", true);
    readonly Button cancel = Btn("停止后续操作");
    Snapshot current;
    CancellationTokenSource pending;
    bool busy;
    static Brush Ink(string s) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
    static TextBlock Text(string s, double size = 14, string color = "#1B333A", bool bold = false) => new TextBlock
    {
        Text = s,
        FontSize = size,
        Foreground = Ink(color),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    static Button Btn(string name, bool primary = false)
    {
        var button = new Button
        {
            Content = name,
            Background = Ink(primary ? "#096B61" : "#FFFFFF"),
            Foreground = Ink(primary ? "#FFFFFF" : "#264448"),
            BorderBrush = Ink(primary ? "#096B61" : "#D3DFE0"),
            Padding = new Thickness(16, 9, 16, 9),
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            FontSize = 14,
            FontWeight = FontWeights.Medium
        };
        button.Template = (ControlTemplate)XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
  <Border Name='Box' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}' CornerRadius='7'>
  <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/></Border>
  <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#50AB9B'/></Trigger>
  <Trigger Property='IsPressed' Value='True'><Setter TargetName='Box' Property='Opacity' Value='0.68'/></Trigger>
  <Trigger Property='IsEnabled' Value='False'><Setter TargetName='Box' Property='Opacity' Value='0.46'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
        return button;
    }

    static Border Box(UIElement child, string bg, int padding = 12, int radius = 9) => new()
    {
        Child = child,
        Background = Ink(bg),
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(radius)
    };
    static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    static DockPanel Bar(UIElement left, params UIElement[] right)
    {
        var p = new DockPanel();
        foreach (var b in right.Reverse())
        {
            DockPanel.SetDock(b, System.Windows.Controls.Dock.Right);
            p.Children.Add(b);
        }

        p.Children.Add(left);
        return p;
    }

    static T Space<T>(T e, double top = 0, double bottom = 0)
        where T : FrameworkElement
    {
        e.Margin = new Thickness(0, top, 0, bottom);
        return e;
    }

    static void Dock(DockPanel p, UIElement e, Dock d)
    {
        DockPanel.SetDock(e, d);
        p.Children.Add(e);
    }

    public MainView(Store data)
    {
        store = data;
        Title = "桌面快照 v0.10";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(1100, SystemParameters.WorkArea.Width);
        Height = Math.Min(770, SystemParameters.WorkArea.Height);
        MinWidth = 780;
        MinHeight = 525;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Background = Brushes.White;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        var root = new DockPanel
        {
            Background = Brushes.White
        };
        Frame(this, root, "桌面快照");
        launchOnTarget = store.Settings.Visit;
        cancel.Visibility = Visibility.Collapsed;
        cancel.Click += (s, e) => pending?.Cancel();
        foot.Children.Add(Bar(status, cancel));
        var footer = Box(foot, "#F1F6F6", 13, 0);
        footer.Visibility = Visibility.Collapsed;
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .AddValueChanged(status, (a, e) => footer.Visibility = string.IsNullOrEmpty(status.Text) ? Visibility.Collapsed : Visibility.Visible);
        Dock(root, footer, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(layout);
        var side = new DockPanel();
        add.Click += async (s, e) => await Edit(null);
        Dock(side, Space(add, 0, 8), System.Windows.Controls.Dock.Top);
        var open = Btn("连接浏览器   ▾");
        open.ToolTip = "选择已安装的浏览器，自动检测并尝试连接标签页";
        open.Click += (a, e) =>
        {
            var menu = new ContextMenu { PlacementTarget = open, Placement = PlacementMode.Bottom };
            foreach (var id in Browsers.Ids.Where(id => File.Exists(Browsers.Installed(id))))
            {
                var item = new Item { Type = "应用", Path = id };
                var option = new MenuItem { Header = AppLine(item) };
                option.Click += async (sender, args) => await StartBrowser(item);
                menu.Items.Add(option);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuItem { Header = "未找到支持的浏览器", IsEnabled = false });
            menu.IsOpen = true;
        };
        Dock(side, Space(open, 0, 22), System.Windows.Controls.Dock.Top);
        Dock(side, Space(Text("  我的快照", 13, "#59737B", true), 0, 8), System.Windows.Controls.Dock.Top);
        startup.SelectionChanged += StartupChanged;
        Dock(side, Space(startup, 7), System.Windows.Controls.Dock.Bottom);
        Dock(side, Space(Text("  启动时自动恢复", 13, "#385B60", true), 14), System.Windows.Controls.Dock.Bottom);
        side.Children.Add(Scroll(nav));
        var sideBox = Box(side, "#F5F8F9", 16, 0);
        sideBox.Width = 225;
        Dock(layout, sideBox, System.Windows.Controls.Dock.Left);
        body.Margin = new Thickness(25, 22, 25, 25);
        layout.Children.Add(Scroll(body));
        Closing += (s, e) =>
        {
            if (busy)
            {
                pending?.Cancel();
                e.Cancel = true;
                status.Text = "正在结束当前操作，请稍后关闭。";
            }
        };
        Refresh(store.Settings.Startup);
    }

    public FrameworkElement Surface => (FrameworkElement)Content;

    public void Refresh(Guid select)
    {
        var all = store.List().OrderByDescending(s => s.Saved).ToList();
        current = all.FirstOrDefault(s => s.Id == select) ?? all.FirstOrDefault();
        BindStartup(all);
        nav.Children.Clear();
        foreach (var s in all)
        {
            var label = new StackPanel();
            label.Children.Add(Text(s.Name, 15, "#164B48", true));
            label.Children.Add(Space(Text(s.Error == null ? s.Info : "读取失败", 12, "#60767C"), 4));
            var b = Btn("");
            b.Content = label;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(12);
            b.Background = Ink(s == current ? "#DCF0EB" : "#F5F8F9");
            b.BorderBrush = Ink(s == current ? "#C1E5DB" : "#F5F8F9");
            b.Click += (a, e) =>
            {
                if (Desktops.Supported()) status.Text = "";
                Refresh(s.Id);
            };
            nav.Children.Add(Space(b, 2, 2));
        }

        Draw();
    }

    static void SetupBrowser(Window owner, Item item, Func<Task> recheck)
    {
        string url = item.Path.Equals("msedge", StringComparison.OrdinalIgnoreCase) ? "edge://extensions/" : "chrome://extensions/";
        string text = "是否复制 " + url + " 并定位本地扩展？这会替换剪贴板内容。\n\n" +
            "1. 在 " + item.Label + " 地址栏粘贴并回车。\n" +
            "2. 开启「开发者模式」，将选中的「360网址采集」文件夹拖入页面，或点「加载已解压的扩展程序」选择它。\n" +
            "3. 关闭管理页，回到快照会自动检测。每个浏览器配置只需设置一次。";
        if (MessageBox.Show(owner, text, "连接 " + item.Label, MessageBoxButton.OKCancel,
            MessageBoxImage.Information) != MessageBoxResult.OK) return;
        try
        {
            if (!new[] { "manifest.json", "tabs.js", "pair.js" }.All(file => File.Exists(Path.Combine(Browsers.Folder, file))))
                throw new Exception("找不到配对组件，请检查程序旁的「360网址采集」目录。");
            Clipboard.SetText(url);
            Process.Start("explorer.exe", "/select,\"" + Browsers.Folder + "\"");
            // 确认框关闭后才订阅，避免把确认框归还焦点当成设置完成。
            async void Returned(object sender, EventArgs args)
            {
                owner.Activated -= Returned;
                await recheck();
            }
            owner.Activated += Returned;
        }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "无法准备扩展"); }
    }

    async Task StartBrowser(Item item, bool checkOnly = false)
    {
        if (busy) return;
        Lock(true, "正在连接 " + item.Label + "…");
        try
        {
            bool connected = await Worker.Run(() =>
            {
                bool running = Native.Order().Any(h => Native.Visible(h) &&
                    Native.Class(h) == "Chrome_WidgetWin_1" && IsBrowserWindow(h, item.Path));
                if (!running && !checkOnly) Adapters.Launch(item);
                for (int n = 0; n < (running || checkOnly ? 1 : 2); n++)
                    if (BrowserTabs.Receive(requested: new[] { item.Path }) is { Length: > 0 }) return true;
                return false;
            });
            status.Text = item.Label + (connected ? " 已连接，可以保存标签页。" : " 未连接。完成设置后，新建或覆盖时会自动检测。");
            if (!connected && !checkOnly) SetupBrowser(this, item, () => StartBrowser(item, true));
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { busy = false; layout.IsEnabled = true; }
    }

    static bool IsBrowserWindow(IntPtr h, string id)
    {
        try
        {
            using var process = Process.GetProcessById(Native.Pid(h));
            return id.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    static BitmapImage Decode(byte[] bytes)
    {
        var src = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.StreamSource = ms;
        src.EndInit();
        src.Freeze();
        return src;
    }

    static DockPanel AppLine(Item i, bool editing = false)
    {
        var line = new DockPanel { LastChildFill = true };
        i.Icon ??= AppIcons.Read(i);
        FrameworkElement icon = null;
        try
        {
            if (i.Icon != null)
                icon = new Image { Source = Decode(i.Icon), Width = 20, Height = 20 };
        }
        catch { }
        icon ??= Box(Text(i.Label.Substring(0, 1), 12, "#096B61", true), "#DCF0EB", 3, 4);
        icon.Margin = new Thickness(0, 0, 10, 0);
        Dock(line, icon, System.Windows.Controls.Dock.Left);
        string label = editing ? (i.IsBrowser || i.IsWeChat ? i.Caption : i.Path + (i.CanOpen || i.Type == "未识别" ? "" : "   · 仅复用"))
                               : (i.IsBrowser && !i.HasUrls ? i.Label + "  ·  仅窗口" : i.Label);
        if (!string.IsNullOrEmpty(i.Position))
        {
            var pos = Text(i.Type == "Excel" ? "工作表 · " + i.Position : i.Position, 12, "#096B61");
            pos.TextWrapping = TextWrapping.NoWrap;
            pos.TextTrimming = TextTrimming.CharacterEllipsis;
            pos.ToolTip = i.Position;
            // 窄列中长表名独占第二行，避免把工作簿文件名挤掉。
            Dock(line, pos, i.Type == "Excel" ? System.Windows.Controls.Dock.Bottom : System.Windows.Controls.Dock.Right);
        }
        var name = Text(label, editing ? 13 : 14);
        if (!editing)
        {
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.TextWrapping = TextWrapping.NoWrap;
        }
        line.ToolTip = i.HasUrls ? string.Join("\n", i.Urls) : i.Path;
        line.Children.Add(name);
        return line;
    }

    void Enlarge(BitmapImage src, string title)
    {
        var large = new Window
        {
            Owner = this, Title = title,
            Width = Math.Min(1160, SystemParameters.WorkArea.Width),
            Height = Math.Min(760, SystemParameters.WorkArea.Height),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Ink("#ECF3F4")
        };
        Frame(large, new Image { Source = src, Stretch = Stretch.Uniform }, title);
        large.KeyDown += (x, k) =>
        {
            if (k.Key == System.Windows.Input.Key.Escape) large.Close();
        };
        large.ShowDialog();
    }

    DockPanel PreviewLine(Item item, bool hasShots)
    {
        var line = AppLine(item);
        if (!hasShots) return line;
        FrameworkElement side = Text(item.Mode == "最小化" ? "最小化" : "无单窗图", 11, "#60767C");
        if (!string.IsNullOrEmpty(item.Thumbnail))
        {
            try
            {
                var src = Decode(Convert.FromBase64String(item.Thumbnail));
                var thumb = new Image { Source = src, Width = 57, Height = 34, Stretch = Stretch.Uniform,
                    ToolTip = "查看单窗截图", Cursor = System.Windows.Input.Cursors.Hand };
                thumb.MouseLeftButtonUp += (a, b) => Enlarge(src, item.Label);
                side = thumb;
            }
            catch { /* 损坏的缩略图不阻止使用布局。 */ }
        }
        var row = new DockPanel();
        side.Margin = new Thickness(6, 0, 0, 0);
        Dock(row, side, System.Windows.Controls.Dock.Right);
        row.Children.Add(line);
        return row;
    }

    bool launchOnTarget;
    void Draw()
    {
        body.Children.Clear();
        if (current == null)
        {
            body.Children.Add(Space(Text("保存你的第一个工作区", 24, "#1B333A", true), 30, 10));
            body.Children.Add(Text("布置好窗口后，点击左侧「新建快照」，从各个虚拟桌面勾选要保留的窗口。", 15, "#576D73"));
            return;
        }

        if (current.Error != null)
        {
            body.Children.Add(Text(current.Error));
            return;
        }

        var title = new StackPanel();
        title.Children.Add(Text(current.Name, 23, "#1B333A", true));
        title.Children.Add(Space(Text("保存于 " + current.Saved.ToString("yyyy-MM-dd  HH:mm"), 13, "#60767C"), 5));
        var overwrite = Btn("覆盖");
        overwrite.Click += async (s, e) => await Edit(current);
        var restore = Btn("恢复", true);
        restore.IsEnabled = overwrite.IsEnabled = Desktops.Supported();
        restore.Click += async (s, e) => await Execute(null);
        body.Children.Add(Space(Bar(title, overwrite, restore), 0, 20));
        var direct = new CheckBox
        {
            Content = "在原桌面打开缺失项（会切换桌面，完成后返回）",
            IsChecked = launchOnTarget, Foreground = Ink("#385B60"), FontSize = 13
        };
        direct.Click += (sender, args) =>
        {
            try
            {
                store.Configure(store.Settings.Startup, direct.IsChecked == true);
                launchOnTarget = store.Settings.Visit;
                status.Text = launchOnTarget ? "已保存。手动恢复和启动恢复都可能短暂切换桌面。" : "已关闭自动切换桌面。";
            }
            catch (Exception ex) { direct.IsChecked = launchOnTarget; status.Text = "设置保存失败　" + ex.Message; }
        };
        body.Children.Add(Space(direct, 0, 12));
        var grid = new UniformGrid
        {
            Columns = current.Groups.Count() == 1 ? 1 : 2
        };
        foreach (var group in current.Groups)
        {
            var col = new StackPanel
            {
                Margin = new Thickness(5, 4, 5, 12)
            };
            var p = current.Images.FirstOrDefault(x => x.Desktop == group.Key);
            var heading = Text("桌面 " + group.First().Number, 15, "#1C3B40", true);
            col.Children.Add(Space(Bar(heading, Text(p?.Composite == true ? "合成预览" : "", 12, "#60767C")), 0, 8));
            UIElement image = Text(p == null ? "未保存截图" : "无可用画面", 13, "#59737B");
            if (p?.Image != null)
            {
                var src = Decode(p.Image);
                image = new Image
                {
                    Source = src,
                    Stretch = Stretch.Uniform,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "点击查看大图"
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.MouseLeftButtonUp += (a, b) => Enlarge(src, current.Name + "  ·  桌面 " + group.First().Number);
            }

            var frame = Box(image, "#E8EFF1", 2, 5);
            if (image is Image)
                frame.MaxHeight = grid.Columns == 1 ? 415 : 265;
            else
                frame.Height = 94;
            frame.HorizontalAlignment = HorizontalAlignment.Stretch;
            col.Children.Add(frame);
            if (p?.Note == "部分窗口未能截图" || p?.Note?.StartsWith("缺少 ") == true)
                col.Children.Add(Space(Text(p.Note, 12, "#845423"), 4));
            bool hasShots = p?.Individual == true;
            foreach (var i in group.OrderBy(i => i.Z))
                col.Children.Add(new Border
                {
                    Child = PreviewLine(i, hasShots), Padding = new Thickness(5, 7, 4, 7),
                    BorderBrush = Ink("#E5ECED"), BorderThickness = new Thickness(0, 0, 0, 1)
                });
            grid.Children.Add(col);
        }

        body.Children.Add(grid);
        if (store.HasBackup(current.Id))
        {
            var undo = Btn("还原上一版记录");
            undo.HorizontalAlignment = HorizontalAlignment.Right;
            undo.Click += (a, e) =>
            {
                if (MessageBox.Show(this, "仅还原这条记录，当前窗口保持不变。", "还原上一版", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
                    return;
                try
                {
                    store.Undo(current);
                    Refresh(current.Id);
                    status.Text = "已还原上一版。";
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                }
            };
            body.Children.Add(Space(undo, 18));
        }
    }

    void Lock(bool value, string message)
    {
        busy = value;
        layout.IsEnabled = !value;
        status.Text = message;
    }

    internal static CheckBox Choice(Item item)
    {
        bool ok = Plan.Selectable(item);
        return new CheckBox
        {
            Content = AppLine(item, true),
            VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = ok,
            IsChecked = ok,
            Padding = new Thickness(6, 0, 8, 0),
            Margin = new Thickness(2, 6, 2, 6)
        };
    }

    internal static void BindSelection(ICollection<CheckBox> boxes, CheckBox all, TextBlock count)
    {
        bool updating = false;
        void UpdateCount()
        {
            if (updating) return;
            int total = boxes.Count(b => b.IsEnabled);
            int n = boxes.Count(b => b.IsChecked == true);
            all.IsEnabled = total > 0;
            all.IsChecked = n == 0 ? false : n == total ? true : (bool?)null;
            count.Text = $"已选 {n} / {total}" + (total == boxes.Count ? "" : $"　另有 {boxes.Count - total} 项无法识别");
        }
        all.Click += (a, e) =>
        {
            updating = true;
            // 半选时再点一次应补齐选择。WPF 两态复选框默认会把半选切换成未选。
            bool select = boxes.Any(b => b.IsEnabled && b.IsChecked != true);
            foreach (var box in boxes.Where(b => b.IsEnabled))
                box.IsChecked = select;
            updating = false;
            UpdateCount();
        };
        foreach (var box in boxes)
        {
            box.Checked += (a, e) => UpdateCount();
            box.Unchecked += (a, e) => UpdateCount();
        }
        UpdateCount();
    }

    internal static void UpdateBrowserChoice(CheckBox box, Item item, Item probe)
    {
        item.Urls = probe.Urls;
        item.WebNotice = probe.WebNotice;
        box.Content = AppLine(item, true);
        box.ToolTip = item.HasUrls ? string.Join("\n", item.Urls) : null;
    }

    async Task Edit(Snapshot original)
    {
        if (busy)
            return;
        Lock(true, "正在读取各桌面的窗口…");
        try
        {
            var (choices, localOnly) = await Worker.Run(() =>
            {
                var d = new Desktops();
                if (original != null) d.Guard(original.Items.Select(i => i.Desktop));
                var items = Native.Scan(d);
                foreach (var i in items)
                    i.Icon = AppIcons.Read(i);
                return (items, d.LocalOnly);
            });
            var browsers = choices.Where(i => i.IsBrowser).ToArray();
            foreach (var i in browsers)
                i.WebNotice = "正在读取网址…";
            var selected = new Dictionary<Item, CheckBox>();
            var dialog = new Window
            {
                Owner = this,
                Title = original == null ? "新建快照" : "覆盖快照",
                Width = 630,
                Height = Math.Min(670, SystemParameters.WorkArea.Height),
                MinHeight = 390,
                MinWidth = 490,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = FontFamily
            };
            var panel = new DockPanel
            {
                Margin = new Thickness(22)
            };
            Frame(dialog, panel, dialog.Title);
            var name = new TextBox
            {
                Text = original?.Name ?? Plan.NewName(DateTime.Now, store.List().Select(s => s.Name)),
                IsReadOnly = original != null,
                FontSize = 16,
                MaxLength = 50,
                Padding = new Thickness(8)
            };
            if (original == null)
                dialog.ContentRendered += (sender, args) =>
                {
                    name.Focus();
                    name.SelectAll();
                };
            Dock(panel, Space(Text("快照名称", 14, "#244549", true), 0, 6), System.Windows.Controls.Dock.Top);
            Dock(panel, Space(name, 0, 10), System.Windows.Controls.Dock.Top);
            // 旧版只有开关。原来开启截图的记录采用整屏，仍显示采集范围并允许更改。
            var capture = new ComboBox
            {
                ItemsSource = localOnly ? new[] { "当前桌面（兼容模式，含任务栏和未勾选内容）", "只截勾选窗口", "不保存截图" } : new[] { "完整桌面（含任务栏和未勾选的可见内容）", "只截勾选窗口", "不保存截图", "逐桌面实拍（会切换并返回，含未勾选的可见内容）" },
                SelectedIndex = original == null ? 0 : original.Images.Count == 0 ? 2 :
                    original.Images.Any(p => p.Full || p.Note?.StartsWith("窗口截图") == true) ? 0 : 1,
                FontSize = 13, Padding = new Thickness(6)
            };
            Dock(panel, Space(capture, 3, 4), System.Windows.Controls.Dock.Top);
            var privacy = Text("开启截图会另存勾选窗口的单窗图，包含被遮挡的内容。", 12, "#6A5952");
            Dock(panel, Space(privacy, 0, 8), System.Windows.Controls.Dock.Top);
            var setup = Space(new WrapPanel(), 0, 6);
            setup.Visibility = Visibility.Collapsed;
            Dock(panel, setup, System.Windows.Controls.Dock.Top);
            var all = new CheckBox { Content = "全选", VerticalAlignment = VerticalAlignment.Center };
            var count = Text("", 12, "#59737B");
            Dock(panel, Space(Bar(all, count), 4, 4), System.Windows.Controls.Dock.Top);
            var rows = new StackPanel();
            var notice = Text("", 12, "#6A5952");
            var save = Btn(original == null ? "保存快照" : "核对并覆盖", true);
            save.IsDefault = true;
            var back = Btn("取消");
            back.Click += (a, b) => dialog.Close();
            Dock(panel, Space(Bar(notice, back, save), 14), System.Windows.Controls.Dock.Bottom);
            panel.Children.Add(Scroll(rows));
            foreach (var g in choices.GroupBy(i => i.Number).OrderBy(g => g.Key))
            {
                rows.Children.Add(Space(Text(localOnly ? "兼容模式 · 仅当前桌面" : "桌面 " + g.Key, 15, "#096B61", true), 10, 4));
                foreach (var i in g)
                {
                    var cb = Choice(i);
                    selected.Add(i, cb);
                    rows.Children.Add(cb);
                }
            }

            BindSelection(selected.Values, all, count);
            if (browsers.Length > 0)
            {
                var reading = new CancellationTokenSource();
                dialog.Closed += (sender, args) => reading.Cancel();
                save.IsEnabled = false;
                dialog.Loaded += async (sender, args) => await ReadTabs();
                async Task ReadTabs()
                {
                    if (!dialog.IsVisible || reading.IsCancellationRequested) return;
                    setup.Visibility = Visibility.Collapsed;
                    save.IsEnabled = false;
                    notice.Text = "正在核对浏览器标签页…";
                    // 先让名称框获得焦点。异步完成后保留用户已经调整的勾选。
                    var probe = browsers.Select(i => new Item { Type = i.Type, Path = i.Path, H = i.H }).ToArray();
                    await Worker.Run(() => { BrowserTabs.Read(probe, reading.Token); return true; });
                    if (!dialog.IsVisible)
                        return;
                    for (int n = 0; n < browsers.Length; n++)
                    {
                        var i = browsers[n];
                        UpdateBrowserChoice(selected[i], i, probe[n]);
                    }
                    setup.Children.Clear();
                    foreach (var group in browsers.Where(i => i.WebNotice?.StartsWith("未连接") == true)
                        .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
                    {
                        var item = group.First();
                        var configure = Btn("连接 " + item.Label);
                        configure.Click += (a, e) => SetupBrowser(dialog, item, ReadTabs);
                        setup.Children.Add(configure);
                    }
                    if (browsers.Any(i => !i.HasUrls))
                    {
                        var retry = Btn("重新检测");
                        retry.Click += async (a, e) => await ReadTabs();
                        setup.Children.Add(retry);
                        setup.Visibility = Visibility.Visible;
                    }
                    notice.Text = "";
                    save.IsEnabled = true;
                }
            }
            if (choices.Count == 0)
                rows.Children.Add(Text("未找到可保存的窗口。"));
            var snap = new Snapshot
            {
                Id = original?.Id ?? Guid.NewGuid(),
                Revision = original?.Revision ?? 0
            };
            save.Click += (a, b) =>
            {
                snap.Name = name.Text.Trim();
                snap.Items = selected.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList();
                if (snap.Name == "" || snap.Items.Count == 0)
                {
                    notice.Text = "请填写名称并至少选择一项。";
                    return;
                }

                if (store.List().Any(x => x.Id != snap.Id && string.Equals(x.Name, snap.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    notice.Text = "名称已经存在。";
                    return;
                }

                var missing = snap.Items.Where(i => i.IsBrowser && !i.HasUrls).Select(i => i.Label).Distinct().ToArray();
                if (missing.Length > 0 && MessageBox.Show(dialog, string.Join("、", missing) +
                    " 有窗口未读取到网址，只能保存布局。继续保存吗？", "仅保存窗口布局", MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                    return;
                if (original != null && MessageBox.Show(dialog, Plan.Diff(original, snap.Items) + "\n\n移出仅影响记录。上一版连同原有截图仍会保留。", "确认覆盖「" + original.Name + "」", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                    return;
                dialog.DialogResult = true;
            };
            if (dialog.ShowDialog() != true)
            {
                status.Text = "已取消，原记录不变。";
                return;
            }

            var ownerHandle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var images = capture.SelectedIndex != 2;
            var visitAll = capture.SelectedIndex == 3;
            var full = capture.SelectedIndex == 0 || visitAll;
            status.Text = images ? "正在保存桌面截图…" : "正在保存…";
            await Worker.Run(() =>
            {
                var desktops = new Desktops();
                if (original != null) desktops.Guard(original.Items.Select(i => i.Desktop));
                desktops.Guard(snap.Items.Select(i => i.Desktop));
                var active = desktops.Active;
                if (full && desktops.Of(ownerHandle) != active)
                    throw new Exception("当前桌面已切换，请重新保存");
                var live = Native.Scan(desktops);
                if (snap.Items.Any(x => x.HasUrls))
                    BrowserTabs.Read(live.Where(v => snap.Items.Any(i => i.HasUrls && i.Same(v))));
                foreach (var i in snap.Items)
                {
                    var match = live.FirstOrDefault(x => x.H == i.H && x.Pid == i.Pid && x.Same(i));
                    if (match == null || match.Desktop != i.Desktop)
                        throw new Exception("窗口已发生变化，请重新采集。");
                    if (i.HasUrls && (!match.HasUrls || !i.Urls.SequenceEqual(match.Urls)))
                        throw new Exception(i.Label + " 标签页已变化或连接已断开，请重新采集。");
                    i.Display = match.Display;
                    i.WorkArea = match.WorkArea;
                    i.Normal = match.Normal;
                    i.Rect = match.Rect;
                    i.Mode = match.Mode;
                    i.Z = match.Z;
                    i.WordPage = match.WordPage;
                    i.SheetName = match.SheetName;
                    i.SlideId = match.SlideId;
                    i.SlideNumber = match.SlideNumber;
                    i.WindowToken = match.WindowToken;
                }

                if (images)
                    Previews.Fill(snap, full, active, hide => Dispatcher.Invoke(() =>
                    {
                        if (hide)
                            Hide();
                        else
                        {
                            ShowActivated = false;
                            Show();
                        }
                    }), visitAll);
                store.Save(snap);
                return true;
            });
            Refresh(snap.Id);
            status.Text = "已保存";
        }
        catch (Exception e)
        {
            status.Text = "保存失败　" + e.Message;
        }
        finally
        {
            busy = false;
            layout.IsEnabled = true;
        }
    }

    async Task Execute(Outcome prior)
    {
        if (busy)
            return;
        Draw();
        Lock(true, "正在核对窗口…");
        pending = new CancellationTokenSource();
        cancel.Visibility = Visibility.Visible;
        try
        {
            var result = await Worker.Run(() => Restore.Run(current, prior, pending.Token, m => Dispatcher.Invoke(() =>
            {
                status.Text = m;
            }), launchOnTarget));
            status.Text = result.Summary;
            if (result.Failed.Count > 0)
            {
                var detail = new StackPanel();
                detail.Children.Add(Text("未完成的项目", 14, "#845423", true));
                foreach (var f in result.Failed)
                    detail.Children.Add(Space(Text($"桌面 {f.Key.Number}　{f.Key.Label}　{f.Value}", 13, "#825623"), 6));
                var retry = Btn("只重试未完成项");
                retry.HorizontalAlignment = HorizontalAlignment.Left;
                retry.Click += async (a, b) => await Execute(result);
                detail.Children.Add(Space(retry, 10));
                if (result.Failed.Values.Any(x => x.Contains("原虚拟桌面已不存在")))
                {
                    var rebind = Btn("按编号重新关联桌面");
                    rebind.HorizontalAlignment = HorizontalAlignment.Left;
                    rebind.Click += async (_, _) => await Rebind();
                    detail.Children.Add(Space(rebind, 8));
                }
                body.Children.Insert(1, Space(Box(detail, "#FFF5E4"), 0, 12));
            }
        }
        catch (Exception e)
        {
            status.Text = "恢复中断　" + e.Message;
        }
        finally
        {
            pending.Dispose();
            pending = null;
            cancel.Visibility = Visibility.Collapsed;
            busy = false;
            layout.IsEnabled = true;
        }
    }
}
