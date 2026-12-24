using System;
using System.IO;
using System.Linq;
using System.Windows;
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
    readonly StackPanel nav = new(), body = new();
    readonly TextBlock progress = Text("", 16, "#095E57", true);
    readonly Grid working = new() { Background = Ink("#550D262A"), Visibility = Visibility.Collapsed };
    readonly DockPanel layout = new();
    readonly Button add = SideButton("新建快照", "＋", true);
    readonly Button cancel = Btn("停止后续操作");
    Snapshot current;
    TextBlock selectedName, selectedInfo;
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

    static Button SideButton(string label, string symbol, bool primary)
    {
        var button = Btn(label, primary);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var glyph = Text(symbol, 16);
        glyph.Foreground = button.Foreground;
        glyph.Width = 18;
        glyph.TextAlignment = TextAlignment.Center;
        button.Content = Bar(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, glyph);
        System.Windows.Automation.AutomationProperties.SetName(button, label);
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
        Title = "桌面快照 v0.29";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = Math.Min(1100, SystemParameters.WorkArea.Width);
        Height = Math.Min(770, SystemParameters.WorkArea.Height);
        MinWidth = 780;
        MinHeight = 525;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        Background = Brushes.White;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        cancel.Visibility = Visibility.Collapsed;
        cancel.Click += (_, _) =>
        {
            pending?.Cancel();
            cancel.IsEnabled = false;
            progress.Text = "正在停止…";
        };
        var card = Box(new StackPanel { Children = { progress, cancel } }, "#FFFFFF", 24, 12);
        card.Width = 380;
        card.VerticalAlignment = VerticalAlignment.Center;
        cancel.Margin = new Thickness(0, 16, 0, 0);
        working.Children.Add(card);
        var layers = new Grid { Children = { layout, working, StartupPrompt() } };
        Frame(this, layers, "桌面快照");
        var side = new DockPanel();
        add.Click += async (s, e) => await Edit(null);
        Dock(side, Space(add, 0, 8), System.Windows.Controls.Dock.Top);
        var open = SideButton("连接浏览器", "▾", false);
        open.ToolTip = "选择浏览器，查看安装步骤并检测扩展连接";
        open.Click += (a, e) =>
        {
            var menu = new ContextMenu { PlacementTarget = open, Placement = PlacementMode.Bottom };
            foreach (var id in Browsers.Ids.Where(id => File.Exists(Browsers.Installed(id))))
            {
                var item = new Item { Type = "应用", Path = id };
                var option = new MenuItem { Header = AppLine(item, menu: true) };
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
            if (savingRows)
            {
                e.Cancel = closeAfterSave = true;
                return;
            }
            if (busy)
            {
                pending?.Cancel();
                if (countdown.Visibility == Visibility.Visible) return;
                e.Cancel = true;
                progress.Text = "正在结束当前操作，请稍后关闭。";
            }
        };
        Closed += (_, _) => closed = true;
        Refresh(store.Settings.Startup);
    }

    public FrameworkElement Surface => (FrameworkElement)Content;

    public void Refresh(Guid select) => DisplaySnapshots(store.List().ToList(), select);

    void DisplaySnapshots(List<Snapshot> snapshots, Guid select)
    {
        var all = snapshots.OrderByDescending(s => s.Saved).ToList();
        current = all.FirstOrDefault(s => s.Id == select) ?? all.FirstOrDefault();
        beforeEdit = null;
        BindStartup(all);
        nav.Children.Clear();
        selectedName = null;
        foreach (var s in all)
        {
            var label = new StackPanel();
            var name = Text(s.Name, 15, "#164B48", true);
            var info = Text(s.Error == null ? s.Info : "读取失败", 12, "#60767C");
            if (s == current) { selectedName = name; selectedInfo = info; }
            label.Children.Add(name);
            label.Children.Add(Space(info, 4));
            var b = Btn("");
            b.Content = label;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(12);
            b.Background = Ink(s == current ? "#DCF0EB" : "#F5F8F9");
            b.BorderBrush = Ink(s == current ? "#C1E5DB" : "#F5F8F9");
            b.Click += (a, e) =>
            {
                Refresh(s.Id);
            };
            nav.Children.Add(Space(b, 2, 2));
        }

        Draw();
        EditBackupLoaded = current?.EditRevision > 0 ? LoadEditBackup(current) : Task.CompletedTask;
    }

    // 同一份快照反复编辑时复用已解码的截图和图标。切换快照后随原始数据回收。
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], BitmapImage> pictures = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, BitmapImage> thumbnails = new();
    static BitmapImage Decode(byte[] bytes) => pictures.GetValue(bytes, DecodeImage);
    static BitmapImage Thumbnail(Item item) =>
        thumbnails.GetValue(item, i => DecodeImage(Convert.FromBase64String(i.Thumbnail)));

    static BitmapImage DecodeImage(byte[] bytes)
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

    static Border WindowTag(string value)
    {
        var text = Text(value, 12, "#096B61");
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return new Border
        {
            Background = Ink("#EFF1F2"), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center, Child = text, ToolTip = value
        };
    }

    static DockPanel AppLine(Item i, bool editing = false, bool showFolder = false, bool menu = false,
        bool missingShot = false)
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
        var parts = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Text(editing && i.Type != "应用" ? i.Path : i.Label, editing ? 13 : 14);
        if (!editing)
        {
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        name.Margin = new Thickness(0, 0, 8, 0);
        parts.Children.Add(name);
        void Tag(string value)
        {
            if (!string.IsNullOrEmpty(value)) parts.Children.Add(WindowTag(value));
        }
        if (!menu)
        {
            if (editing && !string.IsNullOrWhiteSpace(i.PickerTitle) && i.PickerTitle != i.Label)
            {
                var caption = Text(i.PickerTitle, 12, "#526B70");
                caption.MaxWidth = 260;
                caption.TextWrapping = TextWrapping.NoWrap;
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                caption.Margin = new Thickness(0, 0, 8, 0);
                caption.ToolTip = i.PickerTitle;
                parts.Children.Add(caption);
            }
            Tag(i.Position);
            if (i.Type == "应用" && (editing || !i.IsWeChat)) Tag(i.Hint);
            if (i.HasUrls)
                Tag(string.Join("、", i.Urls.Select(u => new Uri(u).Host).Distinct().Take(3)));
            if (showFolder) Tag(Path.GetDirectoryName(i.Path));
            if (i.Mode == "最小化") Tag("最小化");
            else if (missingShot) Tag("无单窗图");
        }
        line.ToolTip = i.HasFiles ? string.Join("\n", i.Files.Select(f =>
            (DesignFiles.Equal(f, i.ActiveFile) ? "当前 · " : "") + f)) : i.HasUrls ? string.Join("\n", i.Urls) : i.Path;
        line.Children.Add(parts);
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
        bool sameName = (item.Type == "PDF" || item.Type == "PPT" || item.Type == "Word" || item.Type == "Excel") &&
            current.Items.Any(x => x.Type == item.Type && !x.Same(item) &&
                string.Equals(x.Label, item.Label, StringComparison.OrdinalIgnoreCase));
        Image thumb = null;
        if (hasShots && !string.IsNullOrEmpty(item.Thumbnail))
        {
            try
            {
                var src = Thumbnail(item);
                thumb = new Image { Source = src, Width = 57, Height = 34, Stretch = Stretch.Uniform,
                    ToolTip = "查看单窗截图", Cursor = System.Windows.Input.Cursors.Hand };
                thumb.MouseLeftButtonUp += (a, b) => Enlarge(src, item.Label);
            }
            catch { /* 损坏的缩略图不阻止使用布局。 */ }
        }
        var line = AppLine(item, showFolder: sameName, missingShot: hasShots && thumb == null);
        if (thumb == null) return line;
        var row = new DockPanel();
        thumb.Margin = new Thickness(6, 0, 0, 0);
        Dock(row, thumb, System.Windows.Controls.Dock.Right);
        row.Children.Add(line);
        return row;
    }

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
        title.Children.Add(EditableTitle(current));
        title.Children.Add(Space(Text("保存于 " + current.Saved.ToString("yyyy-MM-dd  HH:mm"), 13, "#60767C"), 5));
        undo = Btn("还原上一版");
        undo.Visibility = beforeEdit == null ? Visibility.Collapsed : Visibility.Visible;
        undo.ToolTip = current.AddedCount > 0 ? $"撤销最近添加的 {current.AddedCount} 个窗口，当前窗口保持不变" :
            "撤销最近一次移除，当前窗口保持不变";
        undo.Click += (_, _) =>
        {
            if (!busy && beforeEdit != null) ChangeRows(current, null);
        };
        var delete = Btn("删除");
        delete.Foreground = Ink("#AB342D");
        delete.ToolTip = "删除这份快照";
        delete.Click += (_, _) => DeleteSnapshot(current);
        var overwrite = Btn("覆盖");
        overwrite.Click += async (s, e) => await Edit(current);
        var restore = Btn("恢复", true);
        restore.IsEnabled = overwrite.IsEnabled = Desktops.Supported();
        restore.Click += async (s, e) => await Execute(null);
        snapshotCommands = Bar(delete, overwrite, restore);
        snapshotCommands.HorizontalAlignment = HorizontalAlignment.Right;
        snapshotCommands.IsEnabled = !savingRows;
        body.Children.Add(Space(Bar(title, undo, snapshotCommands), 0, 20));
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
            int number = group.First().Number;
            var heading = Text("桌面 " + number, 15, "#1C3B40", true);
            var append = Btn("＋ 添加窗口");
            append.FontSize = 13;
            append.Padding = new Thickness(10, 4, 10, 4);
            append.Foreground = Ink("#096B61");
            append.IsEnabled = Desktops.Supported();
            append.ToolTip = $"从已打开的窗口中选择，恢复到桌面 {number}，也可改选其他桌面";
            append.Click += async (_, _) => await Edit(current, targetNumber: number);
            col.Children.Add(Space(Bar(heading, append), 0, 8));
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
                    Background = Brushes.Transparent, ContextMenu = WindowMenu(current, i),
                    BorderBrush = Ink("#E5ECED"), BorderThickness = new Thickness(0, 0, 0, 1)
                });
            grid.Children.Add(col);
        }

        body.Children.Add(grid);
    }

    void BeginWork(string message)
    {
        busy = true;
        layout.IsEnabled = false;
        progress.Text = message;
        working.Visibility = Visibility.Visible;
    }

    void EndWork()
    {
        working.Visibility = Visibility.Collapsed;
        layout.IsEnabled = true;
        busy = false;
    }

    void ShowNotice() => Warn(this, "桌面快照", store.TakeNotice());

    // 最小化更新或用户暂时离开时，等回到工具窗口再提示。
    internal void Warn(Window owner, string title, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!owner.IsLoaded || owner.WindowState == WindowState.Minimized)
        {
            void OnReady(object sender, EventArgs args)
            {
                if (!owner.IsLoaded || owner.WindowState == WindowState.Minimized) return;
                owner.ContentRendered -= OnReady;
                owner.StateChanged -= OnReady;
                Warn(owner, title, message);
            }
            owner.ContentRendered += OnReady;
            owner.StateChanged += OnReady;
            return;
        }
        var popup = new Window
        {
            Owner = owner, Title = title, Width = 440, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, FontFamily = owner.FontFamily
        };
        var ok = Btn("知道了", true);
        ok.IsDefault = true;
        popup.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) popup.Close(); };
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Click += (_, _) => popup.Close();
        var content = Scroll(Text(message, 15));
        content.MaxHeight = Math.Min(320, SystemParameters.WorkArea.Height * 0.5);
        Frame(popup, new StackPanel { Margin = new Thickness(24, 14, 24, 22),
            Children = { content, Space(ok, 22) } }, title);
        popup.ShowDialog();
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
            count.Text = $"已选 {n} / {total}" + (total == boxes.Count ? "" : $"　另有 {boxes.Count - total} 项无法存快照");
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
        box.ToolTip = item.HasUrls ? string.Join("\n", item.Urls) : item.WebNotice;
    }

    internal static string[] CaptureModes(bool local) =>
        new[] { local ? "当前桌面" : "完整桌面", "只截勾选窗口", "不保存截图" };

    internal static (List<Item> items, bool local, int count) ScanWorkspace(Snapshot original)
    {
        var d = new Desktops();
        if (original != null) d.Guard(original.Items.Select(i => i.Desktop));
        var items = Native.Scan(d);
        DesignFiles.Capture(items);
        foreach (var i in items)
        {
            i.Icon = AppIcons.Read(i);
            if (i.IsBrowser) i.WebNotice = "正在读取网址…";
        }
        return (items, d.LocalOnly, d.LocalOnly ? 0 : d.Ids.Length);
    }

    internal static Dictionary<Item, CheckBox> RefreshChoices(IEnumerable<Item> items, Dictionary<Item, CheckBox> previous,
        Snapshot appendTo = null)
    {
        var selected = new Dictionary<Item, CheckBox>();
        foreach (var item in items)
        {
            var box = Choice(item);
            var prior = previous.FirstOrDefault(p => p.Value.IsEnabled && p.Key.H == item.H &&
                p.Key.Pid == item.Pid && p.Key.WindowToken == item.WindowToken && p.Key.Same(item)).Value;
            if (appendTo?.Recorded(item) != null) box.IsEnabled = false;
            box.IsChecked = box.IsEnabled && (prior?.IsChecked ?? (appendTo == null));
            selected.Add(item, box);
        }
        return selected;
    }

    internal async Task Edit(Snapshot original,
        Func<Snapshot, (List<Item> items, bool local, int count)> scan = null,
        Action<IEnumerable<Item>, CancellationToken> readTabs = null, int? targetNumber = null,
        Func<(List<Item> items, Guid[] ids)> rescan = null)
    {
        if (busy || savingRows)
            return;
        bool adding = targetNumber.HasValue;
        BeginWork("正在读取各桌面的窗口…");
        try
        {
            var selected = new Dictionary<Item, CheckBox>();
            var dialog = new Window
            {
                Owner = this,
                Title = adding ? "添加窗口到「" + original.Name + "」" : original == null ? "新建快照" : "覆盖快照",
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
            // 旧版只有开关。原来开启截图的记录采用整屏，仍显示采集范围并允许更改。
            var capture = new ComboBox
            {
                ItemsSource = CaptureModes(false),
                ToolTip = "完整桌面可能包含未勾选的内容。开启截图还会保存勾选窗口的单窗图。",
                SelectedIndex = original == null ? 0 : original.Images.Count == 0 ? 2 :
                    original.Images.Any(p => p.Full || p.Note?.StartsWith("窗口截图") == true) ? 0 : 1,
                FontSize = 13, Padding = new Thickness(6)
            };
            var target = new ComboBox { FontSize = 14, Padding = new Thickness(8, 5, 8, 5),
                SelectedValuePath = "Tag", MinWidth = 140 };
            if (adding)
            {
                Dock(panel, Space(Bar(Text("恢复到哪个虚拟桌面", 15, "#244549", true), target), 0, 6), System.Windows.Controls.Dock.Top);
                Dock(panel, Space(Text("勾选下方已打开的窗口。添加时不移动窗口，也不更新原截图。", 13, "#526B70"), 0, 10), System.Windows.Controls.Dock.Top);
            }
            else
            {
                Dock(panel, Space(Text("快照名称", 14, "#244549", true), 0, 6), System.Windows.Controls.Dock.Top);
                Dock(panel, Space(name, 0, 10), System.Windows.Controls.Dock.Top);
                Dock(panel, Space(capture, 3, 4), System.Windows.Controls.Dock.Top);
            }
            var setup = new WrapPanel();
            var retry = Btn("重新检测");
            Dock(panel, setup, System.Windows.Controls.Dock.Top);
            var selection = new ContentControl();
            selection.VerticalAlignment = VerticalAlignment.Center;
            Dock(panel, Space(Bar(selection, retry), 4, 4), System.Windows.Controls.Dock.Top);
            var rows = new StackPanel();
            var notice = Text("", 12, "#6A5952");
            var save = Btn(adding ? "确认添加" : original == null ? "保存快照" : "核对并覆盖", true);
            save.IsDefault = true;
            var back = Btn("取消");
            back.Click += (a, b) => dialog.Close();
            Dock(panel, Space(Bar(notice, back, save), 14), System.Windows.Controls.Dock.Bottom);
            panel.Children.Add(Scroll(rows));
            var snap = new Snapshot
            {
                Id = original?.Id ?? Guid.NewGuid(),
                Revision = original?.Revision ?? 0
            };
            var reading = new CancellationTokenSource();
            var token = reading.Token;
            dialog.Closed += (sender, args) =>
            {
                reading.Cancel();
                if (retry.IsEnabled) reading.Dispose();
            };
            save.IsEnabled = false;
            dialog.Loaded += async (sender, args) => await Detect();
            retry.Click += async (sender, args) => await Detect();

            // 初次打开、手动重测和连接向导返回都重新枚举。每轮使用独立条目和全选控件。
            async Task Detect()
            {
                if (token.IsCancellationRequested || !retry.IsEnabled) return;
                retry.IsEnabled = save.IsEnabled = false;
                setup.Children.Clear();
                selection.Content = null;
                rows.Children.Clear();
                notice.Text = "正在检测各桌面…";
                try
                {
                    var (choices, localOnly, desktopCount) = await Worker.Run(() =>
                    {
                        var result = (scan ?? ScanWorkspace)(original);
                        if (adding && scan == null)
                            foreach (var i in result.items.Where(i => i.Type == "应用" || i.Type == "Codex"))
                                i.PickerTitle = Native.Title(i.H);
                        return result;
                    });
                    if (token.IsCancellationRequested) return;
                    snap.DesktopCount = desktopCount;
                    int mode = capture.SelectedIndex;
                    capture.ItemsSource = CaptureModes(localOnly);
                    capture.SelectedIndex = mode;
                    if (adding)
                    {
                        int desired = target.SelectedValue as int? ?? targetNumber.Value;
                        target.Items.Clear();
                        int bound = Math.Max(desktopCount, Math.Min(64, Restore.Required(original)));
                        var numbers = original.Items.Select(i => i.Number);
                        if (!localOnly) numbers = numbers.Concat(Enumerable.Range(1, bound));
                        foreach (int n in numbers.Distinct().OrderBy(n => n))
                            target.Items.Add(new ComboBoxItem { Tag = n, Content = "桌面 " + n });
                        target.SelectedValue = desired;
                    }
                    selected = RefreshChoices(choices, selected, adding ? original : null);
                    foreach (var g in choices.GroupBy(i => i.Number).OrderBy(g => g.Key))
                    {
                        rows.Children.Add(Space(Text(localOnly ? "兼容模式 · 仅当前桌面" :
                            (adding ? "来自桌面 " : "桌面 ") + g.Key, 15, "#096B61", true), 10, 4));
                        foreach (var i in g)
                        {
                            var old = adding ? original.Recorded(i) : null;
                            if (old == null) rows.Children.Add(selected[i]);
                            else rows.Children.Add(Bar(selected[i], WindowTag("已在快照 · 桌面 " + old.Number)));
                        }
                    }
                    if (choices.Count == 0) rows.Children.Add(Text("未找到可保存的窗口。"));
                    var all = new CheckBox { Content = "全选", VerticalAlignment = VerticalAlignment.Center };
                    var count = Text("", 12, "#59737B");
                    count.Margin = new Thickness(12, 0, 10, 0);
                    selection.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { all, count } };
                    BindSelection(adding ? selected.Values.Where(b => b.IsEnabled).ToList() : selected.Values, all, count);

                    var browsers = choices.Where(i => i.IsBrowser).ToArray();
                    if (browsers.Length > 0)
                    {
                        notice.Text = "正在核对浏览器标签页…";
                        var probe = browsers.Select(i => new Item { Type = i.Type, Path = i.Path, H = i.H, Rect = i.Rect, Mode = i.Mode }).ToArray();
                        await Worker.Run(() => { (readTabs ?? BrowserTabs.Read)(probe, token); return true; });
                        if (token.IsCancellationRequested) return;
                        for (int n = 0; n < browsers.Length; n++)
                            UpdateBrowserChoice(selected[browsers[n]], browsers[n], probe[n]);
                    }
                    foreach (var group in browsers.Where(i => i.WebNotice?.StartsWith("未连接") == true)
                        .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
                    {
                        var item = group.First();
                        var configure = Btn("连接 " + item.Label);
                        configure.Click += async (a, e) =>
                        {
                            await SetupBrowser(dialog, item);
                            await Detect();
                        };
                        setup.Children.Add(configure);
                    }
                    notice.Text = "";
                    if (adding)
                    {
                        void UpdateSave() => save.IsEnabled = selected.Values.Any(b => b.IsChecked == true);
                        foreach (var box in selected.Values)
                        {
                            box.Checked += (_, _) => UpdateSave();
                            box.Unchecked += (_, _) => UpdateSave();
                        }
                        UpdateSave();
                        if (!selected.Values.Any(b => b.IsEnabled)) notice.Text = "没有可添加的新窗口。";
                    }
                    else save.IsEnabled = selected.Values.Any(b => b.IsEnabled);
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        notice.Text = "";
                        Warn(dialog, "检测失败，请重试", ex.Message);
                    }
                }
                finally
                {
                    if (token.IsCancellationRequested) reading.Dispose();
                    retry.IsEnabled = true;
                }
            }

            save.Click += (a, b) =>
            {
                snap.Name = name.Text.Trim();
                snap.Items = selected.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList();
                if (snap.Name == "" || snap.Items.Count == 0)
                {
                    Warn(dialog, "无法保存", "请填写名称并至少选择一项。");
                    return;
                }

                if (adding && !(target.SelectedValue is int))
                {
                    Warn(dialog, "请选择目标桌面", "桌面列表已变化，请重新选择。");
                    return;
                }
                if (!adding && store.List().Any(x => x.Id != snap.Id && string.Equals(x.Name, snap.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Warn(dialog, "无法保存", "名称已经存在，请使用其他名称。");
                    return;
                }

                var missing = snap.Items.Where(i => i.IsBrowser && !i.HasUrls).Select(i => $"桌面 {i.Number} · {i.Label}　{i.WebNotice}").ToArray();
                if (missing.Length > 0 && MessageBox.Show(dialog, string.Join("\n", missing) +
                    "\n\n这些窗口只保存布局。继续保存吗？", "部分窗口没有网址", MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                    return;
                if (!adding && original != null && MessageBox.Show(dialog, Plan.Diff(original, snap.Items) + "\n\n移出仅影响记录。上一版连同原有截图仍会保留。", "确认覆盖「" + original.Name + "」", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                    return;
                dialog.DialogResult = true;
            };
            if (dialog.ShowDialog() != true)
                return;

            var ownerHandle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int destination = adding ? (int)target.SelectedValue : 0;
            var images = !adding && capture.SelectedIndex != 2;
            var full = !adding && capture.SelectedIndex == 0;
            progress.Text = images ? "正在保存桌面截图…" : "正在保存…";
            await Worker.Run(() =>
            {
                Guid active = Guid.Empty;
                (List<Item> items, Guid[] ids) ReadLive()
                {
                    var desktops = new Desktops();
                    if (original != null) desktops.Guard(original.Items.Select(i => i.Desktop));
                    desktops.Guard(snap.Items.Select(i => i.Desktop));
                    if (adding && desktops.LocalOnly && destination != desktops.LocalNumber)
                        throw new Exception("兼容模式只能添加到当前桌面。");
                    if (images) active = desktops.Active;
                    if (full && desktops.Of(ownerHandle) != active)
                        throw new Exception("当前桌面已切换，请重新保存");
                    var windows = Native.Scan(desktops);
                    DesignFiles.Capture(windows);
                    return (windows, desktops.Ids);
                }
                var (live, ids) = (rescan ?? ReadLive)();
                if (snap.Items.Any(x => x.HasUrls))
                    (readTabs ?? BrowserTabs.Read)(live.Where(v => snap.Items.Any(i => i.HasUrls && i.Same(v))), CancellationToken.None);
                foreach (var i in snap.Items)
                {
                    var match = live.FirstOrDefault(x => x.H == i.H && x.Pid == i.Pid && x.Same(i));
                    if (match == null || match.Desktop != i.Desktop || i.WindowToken != null && match.WindowToken != i.WindowToken)
                        throw new Exception("窗口已发生变化，请重新采集。");
                    if (i.IsDesign && !DesignFiles.Unchanged(i, match))
                        throw new Exception(i.Label + " 文件或活动文档已变化，请重新检测。");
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
                    }));
                if (adding)
                    store.AddWindows(original, snap.Items, destination, ids.ElementAtOrDefault(destination - 1));
                else store.Save(snap);
                return true;
            });
            Refresh(snap.Id);
            ShowNotice();
        }
        catch (Exception e)
        {
            Warn(this, "保存失败", e.Message);
        }
        finally
        {
            EndWork();
        }
    }

    internal void ShowIssues(string heading, IEnumerable<string> issues, Outcome result = null)
    {
        if (result?.Stopped == true) return;
        if (result?.Notices.Count > 0)
        {
            var notes = new StackPanel();
            foreach (var note in result.Notices)
                notes.Children.Add(Text($"桌面 {note.Key.Number}　{note.Value}", 13, "#355A60"));
            body.Children.Insert(1, Space(Box(notes, "#EDF5F5"), 0, 12));
            ((FrameworkElement)body.Children[0]).BringIntoView();
        }
        var lines = issues.ToArray();
        if (lines.Length == 0) return;
        var detail = new StackPanel();
        detail.Children.Add(Text(heading, 14, "#845423", true));
        foreach (var line in lines)
            detail.Children.Add(Space(Text(line, 13, "#825623"), 6));
        if (result?.Failed.Count > 0)
        {
            var retry = Btn("只重试未完成项");
            retry.HorizontalAlignment = HorizontalAlignment.Left;
            retry.Click += async (a, b) => await Execute(result);
            detail.Children.Add(Space(retry, 10));
        }
        body.Children.Insert(1, Space(Box(detail, "#FFF5E4"), 0, 12));
        ((FrameworkElement)body.Children[0]).BringIntoView();
    }

    async Task Execute(Outcome prior)
    {
        if (busy)
            return;
        Draw();
        BeginWork("正在核对窗口…");
        cancel.IsEnabled = true;
        pending = new CancellationTokenSource();
        cancel.Visibility = Visibility.Visible;
        try
        {
            var result = await Worker.Run(() => Restore.Run(current, prior, pending.Token, m => Dispatcher.Invoke(() =>
            {
                if (!pending.IsCancellationRequested) progress.Text = m;
            })));
            ShowIssues(result.Failed.Count > 0 ? "未完成的项目" : "恢复提示", result.Issues(), result);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            ShowIssues("恢复中断", new[] { e.Message });
        }
        finally
        {
            pending.Dispose();
            pending = null;
            cancel.Visibility = Visibility.Collapsed;
            EndWork();
        }
    }
}
