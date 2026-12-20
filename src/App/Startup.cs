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
        try
        {
            store.Configure(id, launchOnTarget);
            status.Text = id == Guid.Empty ? "已关闭启动恢复。" : "下次打开软件时，5 秒后恢复「" + row.ToolTip + "」。";
        }
        catch (Exception ex) { BindStartup(store.List().ToList()); status.Text = "设置保存失败　" + ex.Message; }
    }

    internal void PrepareStartup(bool updating)
    {
        status.Text = store.Notice ?? "";
        if (!Desktops.Supported())
        {
            status.Text = "采集和恢复需要 Windows 10 或 11 x64。" + store.Notice;
            add.IsEnabled = startup.IsEnabled = false;
            return;
        }
        if (updating || store.Settings.Startup == Guid.Empty) return;
        ContentRendered += async (_, _) => await RunStartup(false, Task.Delay, () => Execute(null));
    }

    internal async Task RunStartup(bool updating, Func<int, CancellationToken, Task> delay, Func<Task> restore)
    {
        if (attempted || busy || updating || store.Settings.Startup == Guid.Empty) return;
        attempted = true;
        var id = store.Settings.Startup;
        if (current?.Id != id) Refresh(id);
        if (current?.Id != id || current.Error != null)
        {
            status.Text = "启动快照缺失或损坏，已跳过恢复。请在左侧重新选择。";
            return;
        }
        Lock(true, "正在准备启动恢复…");
        pending = new CancellationTokenSource();
        cancel.Content = "跳过本次恢复";
        cancel.Visibility = Visibility.Visible;
        try
        {
            for (int n = 5; n > 0; n--)
            {
                status.Text = $"{n} 秒后恢复「{current.Name}」" + (launchOnTarget ? "，可能切换桌面。" : "。");
                await delay(1000, pending.Token);
                pending.Token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) { status.Text = "已跳过本次启动恢复。"; return; }
        finally
        {
            pending.Dispose();
            pending = null;
            cancel.Content = "停止后续操作";
            cancel.Visibility = Visibility.Collapsed;
            layout.IsEnabled = true;
            busy = false;
        }
        await restore();
    }

    internal static void Remap(Snapshot snap, Guid[] ids)
    {
        var groups = snap.Groups.ToList();
        if (groups.Any(g => g.Any(i => i.Number < 1 || i.Number > ids.Length || i.Number != g.First().Number)) ||
            groups.Select(g => g.First().Number).Distinct().Count() != groups.Count)
            throw new Exception("桌面数量不足或编号冲突，请先准备相应编号的桌面。");
        var map = groups.ToDictionary(g => g.Key, g => ids[g.First().Number - 1]);
        foreach (var image in snap.Images)
            if (map.TryGetValue(image.Desktop, out var target)) image.Desktop = target;
        foreach (var item in snap.Items) item.Desktop = map[item.Desktop];
    }

    async Task Rebind()
    {
        if (busy || MessageBox.Show(this,
            "将这份快照的所有桌面按保存时的编号关联到本机桌面。保留上版记录，不移动窗口。请确认桌面顺序正确，完成后再点恢复。",
            "迁移快照", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Lock(true, "正在关联桌面…");
        var id = current.Id;
        try
        {
            var copy = store.List().Single(s => s.Id == id);
            if (copy.Error != null || copy.Revision != current.Revision) throw new Exception("快照已变化，请重新打开。");
            Remap(copy, await Worker.Run(() =>
            {
                var d = new Desktops();
                if (d.LocalOnly) throw new Exception("兼容模式无法按编号重新关联桌面。");
                return d.Ids;
            }));
            store.Save(copy);
            if (current?.Id != id) Refresh(id);
            status.Text = "已按编号重新关联，请核对文件路径后点恢复。";
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { busy = false; layout.IsEnabled = true; }
    }
}
