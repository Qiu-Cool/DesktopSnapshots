using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

sealed partial class MainView
{
    async Task StartBrowser(Item item)
    {
        if (busy) return;
        BeginWork("正在连接 " + item.Label + "…");
        try { await SetupBrowser(this, item); }
        catch (Exception ex) { Warn(this, "连接浏览器失败", ex.Message); }
        finally { EndWork(); }
    }

    internal static ProcessStartInfo SelectExtension() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        "/select,\"" + Browsers.Folder + "\"") { UseShellExecute = false };

    internal static string ExtensionAddress(string id) => id switch
    {
        "msedge" => "edge://extensions/",
        "brave" => "brave://extensions/",
        "vivaldi" => "vivaldi://extensions/",
        _ => "chrome://extensions/"
    };

    internal async Task SetupBrowser(Window owner, Item item, Action<ProcessStartInfo> reveal = null,
        Func<CancellationToken, bool> probe = null, Func<IntPtr, string, bool> write = null)
    {
        try { BrowserExtension.Prepare(); }
        catch (Exception ex) { Warn(owner, "无法准备扩展", ex.Message); return; }
        var guide = new Window
        {
            Owner = owner, Title = "连接 " + item.Label, Width = 535, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, FontFamily = owner.FontFamily
        };
        var panel = new StackPanel { Margin = new Thickness(24, 16, 24, 24) };
        var content = Scroll(panel);
        content.MaxHeight = Math.Max(250, SystemParameters.WorkArea.Height - 90);
        Frame(guide, content, guide.Title);
        using var stop = new CancellationTokenSource();
        var token = stop.Token;
        var url = ExtensionAddress(item.Path);
        var copyUrl = Btn("复制地址");
        var copyPath = Btn("复制路径");
        var fallback = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(5) };
        var manual = new StackPanel { Visibility = Visibility.Collapsed, Children = {
            Text("剪贴板暂不可用。请稍后重试，或按 Ctrl+C 复制下方文字。", 13, "#914120"), fallback
        }};
        async Task Copy(Button button, string value)
        {
            if (!copyUrl.IsEnabled || token.IsCancellationRequested) return;
            copyUrl.IsEnabled = copyPath.IsEnabled = false;
            manual.Visibility = Visibility.Collapsed;
            copyUrl.Content = "复制地址";
            copyPath.Content = "复制路径";
            button.Content = "复制中…";
            bool ok = await ClipboardText.Copy(new System.Windows.Interop.WindowInteropHelper(guide).Handle, value, token, write);
            if (token.IsCancellationRequested) return;
            copyUrl.IsEnabled = copyPath.IsEnabled = true;
            button.Content = ok ? "已复制" : "重新复制";
            if (ok) return;
            fallback.Text = value;
            manual.Visibility = Visibility.Visible;
            fallback.Focus();
            fallback.SelectAll();
            fallback.BringIntoView();
        }
        copyUrl.Click += async (_, _) => await Copy(copyUrl, url);
        copyPath.Click += async (_, _) => await Copy(copyPath, Browsers.Folder);
        var recorded = item.Path.Equals("360ChromeX", StringComparison.OrdinalIgnoreCase)
            && await Worker.Run(() => BrowserProfile.Enabled360());
        if (!owner.IsVisible) return;
        panel.Children.Add(Space(Text(recorded
            ? "在 360 配置中找到已启用的本目录扩展。请使用对应账号，等待连接，无需重复安装。"
            : "已装过扩展？请确认当前账号已启用，等待连接。首次安装才需要以下步骤。", 14, "#095E57", true), 0, 14));
        panel.Children.Add(Text("1. 打开扩展管理页", 16, "#095E57", true));
        panel.Children.Add(Space(Text("在 " + item.Label + " 的菜单里打开「管理扩展」，也可以把下方地址粘贴到地址栏，按回车。"), 7, 10));
        var address = new TextBox { Text = url, IsReadOnly = true, FontSize = 16,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(10, 5, 10, 5), BorderBrush = Ink("#C1E5DB"), Background = Ink("#F1F8F7") };
        address.GotKeyboardFocus += (_, _) => address.SelectAll();
        panel.Children.Add(Bar(address, copyUrl));
        panel.Children.Add(Space(Text("2. 开启「开发者模式」", 16, "#095E57", true), 20, 6));
        panel.Children.Add(Text("打开开关后，保留扩展管理页，回到这里继续。"));
        panel.Children.Add(Space(Text("3. 拖入选中的文件夹", 16, "#095E57", true), 20, 6));
        panel.Children.Add(Text("点击下方按钮，把选中的「" + Browsers.Extension + "」文件夹拖到扩展管理页。安装后请勿移动或删除文件夹。"));
        var locate = Btn("打开并选中文件夹", true);
        locate.Click += (_, _) =>
        {
            try
            {
                BrowserExtension.Prepare();
                var info = SelectExtension();
                if (reveal != null) reveal(info);
                else Process.Start(info)?.Dispose();
            }
            catch (Exception ex) { Warn(guide, "无法打开文件夹", ex.Message); }
        };
        panel.Children.Add(Space(locate, 12, 15));
        panel.Children.Add(Bar(Text("无法拖入时，点「加载已解压的扩展程序」，在选择框按 Alt+D，粘贴路径并确认。", 13, "#526B70"),
            copyPath));
        panel.Children.Add(manual);
        const string checking = "正在等待浏览器扩展响应…";
        var state = Text(checking, 13, "#385B60");
        var close = Btn("关闭");
        var retry = Btn("重新检测");
        retry.Visibility = Visibility.Collapsed;
        close.Click += (_, _) => guide.Close();
        panel.Children.Add(Space(Bar(state, retry, close), 22));
        void Listening() => Dispatcher.Invoke(() =>
        {
            if (!token.IsCancellationRequested) state.Text = checking;
        });
        probe ??= ct => BrowserTabs.Receive(ct, new[] { item.Path }, continuous: true, onListening: Listening) is { Length: > 0 };
        async Task Detect()
        {
            retry.Visibility = Visibility.Collapsed;
            state.Text = checking;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool ok = await Worker.Run(() => probe(token));
                    if (token.IsCancellationRequested) return;
                    if (ok)
                    {
                        // 旧版临时加载也可能回传，保留安装步骤，避免误判为已长期安装。
                        state.Text = "已连接 " + item.Label + (recorded ? "。" : "。若之前仅临时加载，请按上方步骤安装。");
                        close.Content = "完成";
                        return;
                    }
                    state.Text = "未收到浏览器窗口信息，正在重试。";
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                    ex.SocketErrorCode == SocketError.AccessDenied)
                {
                    if (token.IsCancellationRequested) return;
                    state.Text = "检测端口暂不可用，正在自动重试。可继续安装扩展。";
                }
                catch (Exception)
                {
                    if (token.IsCancellationRequested) return;
                    state.Text = "连接检测暂停，可继续安装，完成后请重新检测。";
                    retry.Visibility = Visibility.Visible;
                    return;
                }
                try { await Task.Delay(1200, token); }
                catch (OperationCanceledException) { return; }
            }
        }
        Task detection = Task.CompletedTask;
        retry.Click += (_, _) => detection = Detect();
        guide.ContentRendered += OnRendered;
        void OnRendered(object sender, EventArgs e)
        {
            guide.ContentRendered -= OnRendered;
            detection = Detect();
        }
        guide.Closed += (_, _) => stop.Cancel();
        guide.ShowDialog();
        // 确保监听端口已释放，再让新建快照窗口复查各浏览器。
        await detection;
    }
}
