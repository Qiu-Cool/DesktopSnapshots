using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;

sealed partial class MainView
{
    readonly ComboBox startup = new ComboBox { Height = 36, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13, Padding = new Thickness(7, 6, 6, 6),
        ToolTip = "正常启动软件时，倒计时 5 秒后恢复指定快照。更新重启会跳过。" };
    internal ComboBox StartupSelector => startup;
    internal Guid? SelectedId => current?.Id;
    bool binding, attempted;

    void BindStartup(List<Snapshot> all)
    {
        binding = true;
        startup.Items.Clear();
        void Add(Guid id, string name)
        {
            var row = new ComboBoxItem { Content = name, Tag = id, ToolTip = name };
            startup.Items.Add(row);
            if (store.Settings.Startup == id) startup.SelectedItem = row;
        }
        Add(Guid.Empty, "关闭");
        foreach (var s in all.Where(x => x.Error == null)) Add(s.Id, s.Name);
        if (startup.SelectedIndex < 0) Add(store.Settings.Startup, "目标不可用");
        binding = false;
    }

    void StartupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (binding || startup.SelectedItem is not ComboBoxItem row) return;
        Guid id = (Guid)row.Tag;
        try { store.Configure(id); }
        catch (Exception ex) { BindStartup(store.List().ToList()); Warn(this, "设置保存失败", ex.Message); }
    }

    readonly Grid countdown = new() { Background = Ink("#880D262A"), Visibility = Visibility.Collapsed };
    readonly TextBlock seconds = Text("", 26, "#095E57", true);
    readonly TextBlock targetName = Text("", 18, "#1B333A", true);
    readonly Button skip = Btn("取消本次恢复", true);

    Grid StartupPrompt()
    {
        var stack = new StackPanel();
        stack.Children.Add(seconds);
        targetName.TextWrapping = TextWrapping.NoWrap;
        targetName.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(Space(targetName, 12, 8));
        stack.Children.Add(Text("取消只对本次生效，下次启动仍会提醒。", 14, "#526B70"));
        stack.Children.Add(Space(skip, 23));
        skip.Click += (_, _) => pending?.Cancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || !countdown.IsVisible) return;
            e.Handled = true;
            pending?.Cancel();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && countdown.Visibility == Visibility.Visible)
                pending?.Cancel();
        };
        var card = Box(stack, "#FFFFFF", 28, 14);
        card.Width = 430;
        card.VerticalAlignment = VerticalAlignment.Center;
        countdown.Children.Add(card);
        return countdown;
    }

    static async Task WaitSecond(int milliseconds, CancellationToken stop)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
            await Task.Delay(Math.Max(1, milliseconds - (int)clock.ElapsedMilliseconds), stop);
        // 到期边界仍优先响应已经排队的取消输入。
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
    }

    internal void PrepareStartup(bool updating, Func<Task> restore = null)
    {
        if (!Desktops.Supported())
        {
            Warn(this, "系统不支持", "采集和恢复需要 Windows 10 或 11 x64。" + store.TakeNotice());
            add.IsEnabled = startup.IsEnabled = false;
            return;
        }
        ShowNotice();
        if (updating || store.Settings.Startup == Guid.Empty) return;
        ContentRendered += async (_, _) => await RunStartup(false, WaitSecond, restore ?? (() => Execute(null)));
    }

    internal async Task RunStartup(bool updating, Func<int, CancellationToken, Task> delay, Func<Task> restore)
    {
        if (attempted || busy || updating || store.Settings.Startup == Guid.Empty) return;
        attempted = true;
        var id = store.Settings.Startup;
        if (current?.Id != id) Refresh(id);
        if (current?.Id != id || current.Error != null)
        {
            Warn(this, "已跳过启动恢复", "启动快照缺失或损坏，请在左侧重新选择。");
            return;
        }
        busy = true;
        layout.IsEnabled = false;
        pending = new CancellationTokenSource();
        targetName.Text = "「" + current.Name + "」";
        targetName.ToolTip = current.Name;
        countdown.Visibility = Visibility.Visible;
        try
        {
            for (int n = 5; n > 0; n--)
            {
                seconds.Text = $"{n} 秒后自动恢复";
                if (IsLoaded)
                {
                    // 让布局、绘制和已排队的输入先完成，首帧耗时不计入用户的五秒。
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                    if (WindowState == WindowState.Minimized || !skip.IsVisible || skip.ActualHeight <= 0)
                        pending.Cancel();
                }
                pending.Token.ThrowIfCancellationRequested();
                await delay(1000, pending.Token);
                pending.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) { return; }
        finally
        {
            pending.Dispose();
            pending = null;
            countdown.Visibility = Visibility.Collapsed;
            layout.IsEnabled = true;
            busy = false;
        }
        await restore();
    }

}
