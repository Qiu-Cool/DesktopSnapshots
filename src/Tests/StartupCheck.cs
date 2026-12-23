using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// 隔离桌面上的实际 WPF 消息循环。仅将最终的窗口恢复替换为计数，不打开任何目标。
static class StartupCheck
{
    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var node in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return node;
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static void Capture(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        png.Save(stream);
    }

    // 在隔离桌面驱动实际对话框，用虚构的窗口清单模拟两次扫描之间发生的变化。
    static async Task CheckEdit(MainView view, Snapshot original, string path)
    {
        int round = 0, tabs = 0;
        // 等主线程核对扫描期间的按钮，再允许模拟扫描返回，避免快机器上任务先结束。
        using var allowResult = new System.Threading.ManualResetEventSlim(true);
        (List<Item>, bool, int) Scan(Snapshot source)
        {
            Check(source == original, "新建与覆盖来源");
            if (!allowResult.Wait(4000)) throw new TimeoutException("模拟扫描未释放");
            round++;
            if (round == 3) throw new Exception("模拟暂时失败");
            var items = new List<Item> {
                new Item { Type = "PPT", Path = @"D:\季度报告.pptx", Number = round, SlideNumber = round, H = (IntPtr)1 },
                new Item { Type = "Word", Path = @"D:\笔记.docx", Number = 1, WordPage = round + 6 },
                new Item { Type = "Excel", Path = @"D:\明细.xlsx", Number = 1, SheetName = "表" + round }
            };
            if (round == 1) items.Add(new Item { Type = "应用", Path = "示例程序", Number = 1 });
            if (round > 1) items.Add(new Item { Type = "应用", Path = "chrome", Number = 1 });
            return (items, false, round);
        }
        async Task Exercise()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var dialog = view.OwnedWindows.Cast<Window>().Single();
            try
            {
                Button ButtonOf(string name) => Find<Button>(dialog).Single(b => b.Content as string == name);
                var retry = ButtonOf("重新检测");
                var save = ButtonOf(original == null ? "保存快照" : "核对并覆盖");
                async Task Ready()
                {
                    for (int i = 0; !retry.IsEnabled && i < 150; i++) await Task.Delay(20);
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    Check(retry.IsVisible && retry.IsEnabled, "刷新按钮不可用");
                }
                await Ready();
                var name = Find<TextBox>(dialog).Single();
                if (original == null) name.Text = "刷新验证";
                var capture = Find<ComboBox>(dialog).Single();
                capture.SelectedIndex = 1;
                var first = Find<CheckBox>(dialog).First(b => b.Content is DockPanel);
                first.IsChecked = false;
                for (int n = 2; n <= 4; n++)
                {
                    allowResult.Reset();
                    try
                    {
                        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(!save.IsEnabled && !retry.IsEnabled, "扫描期间可保存或重入");
                    }
                    finally { allowResult.Set(); }
                    if (n == 3)
                    {
                        for (int i = 0; dialog.OwnedWindows.Count == 0 && i < 150; i++) await Task.Delay(20);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        var popup = dialog.OwnedWindows.Cast<Window>().Single();
                        Check(popup.IsVisible && Find<TextBlock>(popup).Any(t => t.Text == "模拟暂时失败"), "未弹出检测错误");
                        Capture((FrameworkElement)popup.Content, Path.Combine(path, "检测失败.png"));
                        Find<Button>(popup).Single(b => b.Content as string == "知道了").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Ready();
                        Check(!save.IsEnabled, "失败后允许保存");
                        continue;
                    }
                    await Ready();
                    var labels = Find<TextBlock>(dialog).Select(t => t.Text).ToArray();
                    Check(save.IsEnabled && capture.SelectedIndex == 1 && name.Text == (original?.Name ?? "刷新验证") &&
                        labels.Contains("桌面 " + n) && labels.Contains("第 " + n + " 页") &&
                        labels.Contains("第 " + (n + 6) + " 页") && labels.Contains("表" + n) && !labels.Any(t => t.StartsWith("工作表")) &&
                        labels.All(t => !t.Contains("示例程序") && !t.Contains("开启截图")) &&
                        Find<CheckBox>(dialog).Single(b => b.ToolTip != null).ToolTip as string == "https://example.org/" + n &&
                        Find<CheckBox>(dialog).Last().IsChecked == false, "重测结果或手选状态不符");
                    if (n == 2) Capture((FrameworkElement)dialog.Content, Path.Combine(path, dialog.Title + ".png"));
                }
                Check(round == 4 && tabs == 2, "扫描次数不符");
            }
            finally { dialog.Close(); }
        }
        var test = Exercise();
        await view.Edit(original, Scan, (items, token) =>
        {
            tabs++;
            items.Single().Urls = new[] { "https://example.org/" + round };
        });
        await test;
    }

    // 独立回环端口模拟真实占用。资源管理器调用只记次数，绝不打开桌面窗口。
    static async Task CheckBusyPort(MainView view, string path)
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        blocker.Start();
        int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        int attempts = 0, reveals = 0, starts = 0;
        using var opened = new ManualResetEventSlim();
        bool Probe(CancellationToken token)
        {
            Interlocked.Increment(ref attempts);
            if (!opened.Wait(2500, token)) throw new TimeoutException();
            return BrowserTabs.Receive(token, new[] { "msedge" }, continuous: true,
                onListening: () => Interlocked.Increment(ref starts), port: port) is { Length: > 0 };
        }
        async Task Exercise()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var guide = view.OwnedWindows.Cast<Window>().Single();
            try
            {
                void Locate() => Find<Button>(guide).Single(b => b.Content as string == "打开并选中文件夹")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Locate();
                for (int i = 0; i < 100 && !Find<TextBlock>(guide).Any(t => t.Text.Contains("自动重试")); i++)
                    await Task.Delay(20);
                Check(guide.IsVisible && guide.OwnedWindows.Count == 0 && reveals == 1 &&
                    Find<TextBlock>(guide).Any(t => t.Text.Contains("自动重试")), "端口占用时未在向导内提示");
                Capture((FrameworkElement)guide.Content, Path.Combine(path, "端口占用.png"));
                Locate();
                Check(reveals == 2, "端口忙时无法再次选中目录");
                blocker.Stop();
                for (int i = 0; i < 150 && starts == 0; i++) await Task.Delay(20);
                Check(starts == 1 && attempts >= 2, "释放端口后未自动重试");
                int retryCount = attempts;
                await Task.Delay(4800);
                Check(starts == 1 && attempts == retryCount && guide.IsVisible && guide.OwnedWindows.Count == 0,
                    "跨周期重复绑定或向导关闭");
            }
            finally
            {
                foreach (var popup in guide.OwnedWindows.Cast<Window>().ToArray()) popup.Close();
                if (guide.IsVisible) guide.Close();
            }
        }
        try
        {
            var exercise = Exercise();
            await view.SetupBrowser(view, new Item { Type = "应用", Path = "msedge" },
                info => { reveals++; opened.Set(); }, Probe);
            await exercise;
            var next = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try { next.Start(); }
            finally { next.Stop(); }
        }
        finally { blocker.Stop(); }
    }

    static async Task CheckActions(MainView view, string path)
    {
        Button ButtonOf(Window w, string name) => Find<Button>(w).Single(b => b.Content as string == name);
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void KeyPress(TextBox box, Key key) => box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(box), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        async Task<TextBox> StartRename()
        {
            var label = Find<Label>(view).Single(t => t.ToolTip as string == "双击修改快照名称");
            label.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var box = Find<TextBox>(view).Single(t => t.IsVisible);
            Check(box.SelectedText == box.Text && box.Text == view.StartupSelector.Text, "双击未全选");
            return box;
        }
        MenuItem[] Menus() => Find<Border>(view).Where(b => b.ContextMenu != null)
            .SelectMany(b => b.ContextMenu.Items.OfType<MenuItem>())
            .Where(m => m.Header as string == "从快照中移除" || m.Header as string == "至少保留一个窗口").ToArray();
        var feedback = Find<Button>(view).Single(b => b.ToolTip as string == "到GitHub上反馈问题");
        Check(System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(feedback) &&
            feedback.ActualWidth < 180 && feedback.Cursor == Cursors.Hand &&
            MainView.FeedbackUrl == "https://github.com/Qiu-Cool/DesktopSnapshots/issues/new", "标题链接或拖动区异常");
        foreach (FrameworkElement element in new FrameworkElement[] { Find<Image>(feedback).Single(),
            Find<TextBlock>(feedback).Single(t => t.Text == "桌面快照") })
        {
            var center = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), view.Surface);
            var hit = view.Surface.InputHitTest(center) as DependencyObject;
            Check(hit != null && (hit == feedback || feedback.IsAncestorOf(hit)), "反馈入口命中失败");
        }
        Button Undo() => ButtonOf(view, "还原上一版");
        async Task Settled()
        {
            for (int n = 0; n < 300 && !view.StartupSelector.IsEnabled; n++) await Task.Delay(15);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(view.StartupSelector.IsEnabled, "后台保存超时");
        }
        void RemoveLast() => Menus().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(Menus().Length == 2 && !Undo().IsVisible, "初始菜单或还原按钮异常");
        RemoveLast();
        view.UpdateLayout();
        var undo = Undo();
        var delete = ButtonOf(view, "删除");
        var a = undo.TranslatePoint(new Point(undo.ActualWidth, 0), view);
        var b = delete.TranslatePoint(new Point(), view);
        Check(!view.StartupSelector.IsEnabled && Menus().Length == 1 && undo.IsVisible && undo.IsEnabled &&
            Math.Abs(a.Y - b.Y) < 2 && b.X >= a.X && b.X - a.X < 10, "移除未立即显示或按钮错位");
        Capture(view.Surface, Path.Combine(path, "移除后.png"));
        Click(undo);
        view.UpdateLayout();
        Check(Menus().Length == 2 && !Undo().IsVisible && !view.StartupSelector.IsEnabled, "保存中立即还原");
        await Settled();
        Check(new Store(path).List().Single().Items.Count == 2, "连续操作落盘顺序错误");
        using (File.Open(Path.Combine(path, Store.Local, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            async Task Dismiss()
            {
                for (int n = 0; n < 250 && view.OwnedWindows.Count == 0; n++) await Task.Delay(20);
                var popup = view.OwnedWindows.Cast<Window>().Single();
                var reason = popup.Title;
                popup.Close();
                Check(reason == "快照保存失败", "缺少失败提示");
            }
            var dismiss = Dismiss();
            RemoveLast();
            await dismiss;
            await Settled();
            Check(Menus().Length == 2 && !Undo().IsVisible, "写失败未回读");
        }
        RemoveLast();
        await Settled();
        view.Refresh(view.SelectedId.Value);
        for (int n = 0; n < 200 && Undo().Visibility != Visibility.Visible; n++) await Task.Delay(15);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Check(new Store(path).List().Single().Items.Single().Path == "演示" && !Menus().Single().IsEnabled &&
            Undo().IsVisible, "重新读取移除记录和末行保护");
        var editor = await StartRename();
        editor.Text = "不要保存";
        KeyPress(editor, Key.Escape);
        Check(new Store(path).List().Single().Name == "季度汇报", "取消改名失败");
        editor = await StartRename();
        editor.Text = "年度汇报";
        KeyPress(editor, Key.Enter);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        Check(File.Exists(Path.Combine(path, Store.Folder, "年度汇报.snap")) &&
            !File.Exists(Path.Combine(path, Store.Folder, "季度汇报.snap")) &&
            new Store(path).List().Single().Name == "年度汇报" && view.StartupSelector.Text == "年度汇报" &&
            Find<TextBlock>(view).Count(t => t.Text == "年度汇报" && t.IsVisible) >= 2, "改名未同步");
        Click(Undo());
        await Settled();
        Check(Menus().Length == 2 && !Undo().IsVisible && new Store(path).List().Single().Name == "年度汇报",
            "重开后还原或保留改名失败");
        int attempts = 0;
        bool locked = false;
        string copied = null;
        bool Simulate(IntPtr owner, string value)
        {
            attempts++;
            if (locked || attempts < 4 || owner == IntPtr.Zero) return false;
            copied = value;
            return true;
        }
        async Task Guide()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var window = view.OwnedWindows.Cast<Window>().Single();
            try
            {
                Check(Find<TextBox>(window).Single(t => t.IsVisible).Text == "edge://extensions/", "安装页地址");
                var address = ButtonOf(window, "复制地址");
                var folder = ButtonOf(window, "复制路径");
                Click(address);
                for (int i = 0; i < 60 && !address.IsEnabled; i++) await Task.Delay(20);
                Check(copied == "edge://extensions/" && attempts == 4 && address.Content as string == "已复制", "地址复制重试");
                locked = true;
                Click(folder);
                for (int i = 0; i < 180 && !folder.IsEnabled; i++) await Task.Delay(20);
                Check(folder.Content as string == "重新复制" && window.OwnedWindows.Count == 0 &&
                    Find<TextBox>(window).Any(t => t.IsVisible && t.Text == Browsers.Folder &&
                    t.SelectedText == Browsers.Folder), "复制持续占用降级");
                locked = false;
                Click(folder);
                Check(copied == Browsers.Folder && folder.Content as string == "已复制", "路径复制重试");
                Click(ButtonOf(window, "打开并选中文件夹"));
                for (int i = 0; i < 60 && !Find<TextBlock>(window).Any(t => t.Text.StartsWith("已连接")); i++)
                    await Task.Delay(20);
                Check(Find<TextBlock>(window).Any(t => t.Text.Contains("开发者模式")) &&
                    Find<TextBlock>(window).Any(t => t.Text.StartsWith("已连接 Microsoft Edge")), "安装步骤或连接反馈");
                Capture((FrameworkElement)window.Content, Path.Combine(path, "浏览器引导.png"));
                locked = true;
                Click(address);
            }
            finally { window.Close(); }
        }
        ProcessStartInfo reveal = null;
        var guide = Guide();
        await view.SetupBrowser(view, new Item { Type = "应用", Path = "msedge" }, info => reveal = info, _ => true, Simulate);
        await guide;
        int stopped = attempts;
        await Task.Delay(250);
        Check(stopped == attempts, "关闭后仍在复制");
        Check(reveal?.Arguments == "/select,\"" + Browsers.Folder + "\"", "未选中完整扩展目录");
        foreach (bool yes in new[] { false, true })
        {
            async Task Handle()
            {
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var window = view.OwnedWindows.Cast<Window>().Single();
                try
                {
                    Check(Find<TextBlock>(window).Any(t => t.Text.Contains("同时关闭启动")) &&
                        Find<TextBlock>(window).Any(t => t.Text.Contains("年度汇报")), "删除确认缺少内容");
                    Capture((FrameworkElement)window.Content, Path.Combine(path, "删除确认.png"));
                    if (yes) Click(ButtonOf(window, "确认删除"));
                    else window.DialogResult = false;
                }
                finally { if (window.IsVisible) window.Close(); }
            }
            var handled = Handle();
            Click(ButtonOf(view, "删除"));
            await handled;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var disk = new Store(path);
            Check(yes == (view.SelectedId == null) && yes == !disk.List().Any() &&
                yes == (disk.Settings.Startup == Guid.Empty) &&
                yes == Find<TextBlock>(view).Any(t => t.Text == "保存你的第一个工作区"), "删除或取消结果不符");
        }
        var fresh = new Store(path);
        var sample = new Snapshot { Name = "写入中关闭" };
        var desktop = Guid.NewGuid();
        for (int i = 0; i < 15; i++)
            sample.Items.Add(new Item { Desktop = desktop, Number = 1, Type = "示例", Path = "窗口" + i, Z = i,
                Normal = new System.Drawing.Rectangle(0, 0, 400, 300) });
        var screenshot = Path.Combine(Path.GetDirectoryName(path), "客户端-1100.png");
        if (File.Exists(screenshot))
        {
            sample.Images.Add(new Preview { Desktop = desktop, Full = true, Composite = true, Image = File.ReadAllBytes(screenshot) });
            sample.Images.Single().Individual = true;
            sample.Items.Last().Thumbnail = Convert.ToBase64String(sample.Images.Single().Image);
        }
        fresh.Save(sample);
        fresh.RemoveWindow(sample, sample.Items.Last());
        view.Refresh(sample.Id);
        for (int n = 0; n < 200 && Undo().Visibility != Visibility.Visible; n++) await Task.Delay(15);
        Click(Undo());
        await Settled();
        Check(Menus().Length == 15 && (sample.Images.Count == 0 ||
            Find<Image>(view).Any(i => i.ToolTip as string == "查看单窗截图")), "预加载还原失败");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var watch = Stopwatch.StartNew();
        RemoveLast();
        view.UpdateLayout();
        long removeMs = watch.ElapsedMilliseconds;
        watch.Restart();
        Click(Undo());
        view.UpdateLayout();
        long undoMs = watch.ElapsedMilliseconds;
        Check(!Find<TextBlock>(view).Any(t => t.Text == "合成预览" || t.Text == "移除前截图"), "仍有截图角标");
        RemoveLast();
        view.Close();
        for (int n = 0; n < 300 && view.IsVisible; n++) await Task.Delay(20);
        var final = new Store(path).List().Single();
        Check(!view.IsVisible && final.Items.Count == 14 && final.Revision == sample.Revision + 5, "关闭时未写完");
        File.WriteAllText(Path.Combine(path, "编辑响应.txt"),
            $"15 行，截图 {sample.Images.Count} 张，点击到布局完成：移除 {removeMs} 毫秒，还原 {undoMs} 毫秒，关闭前 3 次写入完成。");
    }

    public static string Run(string root)
    {
        var path = Path.Combine(root, "启动" + Guid.NewGuid().ToString("N"));
        var store = new Store(path);
        var snap = new Snapshot { Name = "季度汇报", Items = { new Item { Desktop = Guid.NewGuid(),
            Number = 1, Type = "示例", Path = "演示", Normal = new System.Drawing.Rectangle(0, 0, 400, 300) } } };
        snap.Items.Add(new Item { Desktop = snap.Items.First().Desktop, Number = 1, Z = 1, Type = "应用",
            Path = "Photoshop", Normal = snap.Items.First().Normal, Files = new[] { @"D:\甲.psd" } });
        store.Save(snap);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var setup = new MainView(store);
        setup.StartupSelector.SelectedIndex = 1;
        setup.Close();
        var result = "";
        Exception failure = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                foreach (string mode in new[] { "取消", "到时", "最小化", "关闭", "更新" })
                {
                    var view = new MainView(new Store(path)) { ShowActivated = false, ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000,
                        Width = 800, Height = 550 };
                    int calls = 0;
                    long when = 0;
                    var watch = new Stopwatch();
                    Check(view.StartupSelector.Text == snap.Name, "重启目标");
                    view.PrepareStartup(mode == "更新", () =>
                    {
                        calls++;
                        when = watch.ElapsedMilliseconds;
                        return Task.CompletedTask;
                    });
                    view.Show();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    var button = Find<Button>(view.Surface).Single(b => b.Content as string == "取消本次恢复");
                    if (mode == "更新")
                    {
                        Check(!button.IsVisible && calls == 0, "更新不恢复");
                        var handle = new System.Windows.Interop.WindowInteropHelper(view).Handle;
                        var border = (Border)view.Surface;
                        var maximize = Find<Button>(border).Single(b => b.ToolTip as string == "最大化");
                        Check(border.BorderThickness == new Thickness(1), "正常窗口缺少细边");
                        bool rendered = Native.DwmGetWindowAttribute(handle, 1, out int enabled, 4) == 0 && enabled != 0;
                        result += $"，系统非客户区绘制 {rendered}，系统阴影设置 {SystemParameters.DropShadow}";
                        if (Environment.GetEnvironmentVariable("SNAP_ISOLATED_FRAME") != "1")
                        {
                            view.Close();
                            continue;
                        }
                        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        Check(view.WindowState == WindowState.Maximized && border.BorderThickness == new Thickness(0),
                            "最大化未隐藏细边");
                        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        Check(view.WindowState == WindowState.Normal && border.BorderThickness == new Thickness(1),
                            "还原后未显示细边");
                        result += "，最大化及还原细边通过";
                        Check(!Find<CheckBox>(view).Any() && !Find<Border>(view).Any(b =>
                            b.Background?.ToString() == "#FFF1F6F6"), "主窗仍有切换开关或底栏");
                        var codex = new Item { Number = 2, Type = "Codex", Path = "Codex" };
                        var notice = new Outcome();
                        notice.SkipCodex(codex, true);
                        view.ShowIssues("恢复提示", notice.Issues(), notice);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        Check(Find<TextBlock>(view).Any(t => t.Text.Contains("Codex 已打开多个窗口")) &&
                            !Find<Button>(view).Any(b => b.Content as string == "只重试未完成项") &&
                            !Find<TextBlock>(view).Any(t => t.Text == "未完成的项目"), "已打开提示误报失败");
                        Capture(view.Surface, Path.Combine(path, "已打开.png"));
                        view.Refresh(snap.Id);
                        var failed = new Outcome { WeChatUnverified = true };
                        failed.SkipCodex(codex, false);
                        failed.Failed[snap.Items.First()] = "未确认位置";
                        view.ShowIssues("未完成的项目", failed.Issues(), failed);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        Check(view.OwnedWindows.Count == 0 &&
                            Find<Button>(view).Count(b => b.Content as string == "只重试未完成项") == 1 &&
                            Find<TextBlock>(view).Any(t => t.Text.Contains("已分配给快照")) &&
                            Find<TextBlock>(view).Any(t => t.Text.Contains("未确认位置")) &&
                            Find<TextBlock>(view).Any(t => t.Text.Contains("未能核验画面")), "恢复黄框、重试入口或无弹窗检查失败");
                        Capture(view.Surface, Path.Combine(path, "恢复黄框.png"));
                        view.Refresh(snap.Id);
                        result += "，Codex 已打开单独提示，黄框只重试失败项";
                        await CheckEdit(view, null, path);
                        await CheckEdit(view, snap, path);
                        await CheckBusyPort(view, path);
                        result += "，选中目录后端口冲突无弹窗、二次定位、自动重试、跨周期单次监听与关闭释放通过";
                        await CheckActions(view, path);
                        result += "，反馈图标和标题命中、移除即时更新、删除左侧还原、连续写入、锁冲突回读、重开和末行保护、标题全选和改名、Esc 取消、永久删除确认和空态、模拟剪贴板占用与重试及关闭取消、安装向导及模拟选中目录和回传通过";
                        result += "，新建与覆盖各四轮模拟检测、无底栏和切换开关、失败弹窗及重试、文档位置及网址刷新通过";
                        if (view.IsVisible) view.Close();
                        continue;
                    }
                    watch.Start();
                    var ticks = new List<string>();
                    while (watch.ElapsedMilliseconds < 7500 && calls == 0)
                    {
                        var label = Find<TextBlock>(view.Surface).Single(t => t.IsVisible && t.Text.EndsWith(" 秒后自动恢复"));
                        string tick = label.Text.Substring(0, 1);
                        if (ticks.LastOrDefault() != tick) ticks.Add(tick);
                        var point = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), view.Surface);
                        var hit = view.Surface.InputHitTest(point) as DependencyObject;
                        Check(button.IsEnabled && button.IsVisible && button.ActualHeight >= 30 && hit != null &&
                            (hit == button || button.IsAncestorOf(hit)), "取消按钮不可点击");
                        if (mode == "取消" && watch.ElapsedMilliseconds >= 1250)
                        {
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Task.Delay(4300);
                            Check(!button.IsVisible && view.StartupSelector.IsEnabled && calls == 0, "取消后仍执行");
                            break;
                        }
                        if (mode == "关闭" || mode == "最小化")
                        {
                            if (mode == "关闭") view.Close(); else view.WindowState = WindowState.Minimized;
                            await Task.Delay(200);
                            Check(!button.IsVisible && calls == 0 && view.StartupSelector.IsEnabled, mode + "未取消");
                            break;
                        }
                        if (mode == "到时" && !File.Exists(Path.Combine(path, "倒计时.png")))
                            Capture(view.Surface, Path.Combine(path, "倒计时.png"));
                        await Task.Delay(40);
                    }
                    if (mode == "到时")
                    {
                        await Task.Delay(150);
                        Check(string.Concat(ticks) == "54321" && calls == 1 && when >= 5000 && !button.IsVisible,
                            "计时或次数异常 " + string.Concat(ticks) + " " + when + "ms " + calls);
                        result = $"倒计时 5、4、3、2、1，{when} 毫秒执行一次";
                    }
                    else Check(calls == 0, mode + "后仍执行");
                    if (view.IsVisible) view.Close();
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (failure != null) throw new Exception("启动实测失败", failure);
        return "通过　" + result + "，按钮命中、取消后等待超时、最小化、关闭、更新均未执行。截图目录 " + path;
    }
}
