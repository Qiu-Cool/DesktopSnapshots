using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

sealed partial class MainView
{
    Grid EditableTitle(Snapshot snapshot)
    {
        var text = Text(snapshot.Name, 23, "#1B333A", true);
        var title = new Label
        {
            Content = text, ToolTip = "双击修改快照名称", Cursor = Cursors.IBeam,
            Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        var input = new TextBox
        {
            Visibility = Visibility.Collapsed, MaxLength = 50,
            FontSize = text.FontSize, FontWeight = text.FontWeight, Foreground = text.Foreground,
            BorderBrush = Ink("#096B61"), Padding = new Thickness(2, 0, 2, 0),
            ToolTip = "回车保存，Esc 取消"
        };
        title.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || busy || savingRows) return;
            e.Handled = true;
            title.Visibility = Visibility.Collapsed;
            input.Text = snapshot.Name;
            input.Visibility = Visibility.Visible;
            input.Focus();
            input.SelectAll();
        };
        void Finish(bool save)
        {
            if (input.Visibility != Visibility.Visible) return;
            input.Visibility = Visibility.Collapsed;
            title.Visibility = Visibility.Visible;
            if (!save || snapshot != current || input.Text.Trim() == snapshot.Name) return;
            try
            {
                store.Rename(snapshot, input.Text);
                text.Text = selectedName.Text = snapshot.Name;
                BindStartup(store.List().OrderByDescending(s => s.Saved).ToList());
                ShowNotice();
            }
            catch (Exception ex) { Warn(this, "改名失败", ex.Message); }
        }
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter && e.Key != Key.Escape) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter);
        };
        input.LostKeyboardFocus += (_, _) => Finish(true);
        return new Grid { Children = { title, input } };
    }

    ContextMenu WindowMenu(Snapshot snapshot, Item item)
    {
        bool last = snapshot.Items.Count == 1;
        var remove = new MenuItem
        {
            Header = last ? "至少保留一个窗口" : "从快照中移除",
            ToolTip = "只移除这一行，不关闭应用或删除文件。可还原上一版。",
            IsEnabled = !last, Foreground = Ink(last ? "#60767C" : "#AB342D")
        };
        remove.Click += (_, _) =>
        {
            if (!last && !busy && current == snapshot) ChangeRows(snapshot, item);
        };
        return new ContextMenu { Items = { remove } };
    }

    Button undo;
    DockPanel snapshotCommands;
    Snapshot beforeEdit;
    bool savingRows, closeAfterSave, closed;
    readonly Queue<Action> rowWrites = new();

    internal Task EditBackupLoaded { get; private set; } = Task.CompletedTask;

    async Task LoadEditBackup(Snapshot snapshot)
    {
        Snapshot previous;
        try
        {
            previous = await Task.Run(() =>
            {
                var old = store.EditBackup(snapshot);
                if (old == null) return null;
                // 重开后也在按钮出现前准备好截图，点击时无需解析大图。
                foreach (var p in old.Images)
                    if (p.Image != null) Decode(p.Image);
                foreach (var i in old.Items)
                {
                    if (string.IsNullOrEmpty(i.Thumbnail)) continue;
                    try { Thumbnail(i); }
                    catch { /* 损坏的缩略图不阻止还原。 */ }
                }
                return old;
            }).ConfigureAwait(false);
        }
        catch { return; } // 备份损坏不影响当前记录。
        if (previous == null) return;
        // 冷启动时构造主窗早于 Application.Run，不能依赖 await 自动回到界面线程。
        // 恢复会重绘按钮，在主窗线程上核对选中项并更新最新的按钮。
        try
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (closed || current != snapshot) return;
                beforeEdit = previous;
                undo.Visibility = Visibility.Visible;
            }).Task.ConfigureAwait(false);
        }
        catch (TaskCanceledException) { /* 主窗线程已退出。 */ }
    }

    // 每步生成新的列表，工作线程只读旧版本。即使上一步还在写，也可立即撤销或继续移除。
    void ChangeRows(Snapshot snapshot, Item remove)
    {
        if (closeAfterSave) return;
        if (remove != null)
        {
            current = snapshot.Without(remove);
            beforeEdit = snapshot;
            rowWrites.Enqueue(() => store.RemoveWindow(snapshot, remove));
        }
        else
        {
            current = snapshot.RestoreItems(beforeEdit);
            beforeEdit = null;
            rowWrites.Enqueue(() => store.UndoEdit(snapshot));
        }
        current.Revision++;
        selectedInfo.Text = current.Info;
        Draw();
        if (!savingRows) SaveRows();
    }

    async void SaveRows()
    {
        savingRows = true;
        snapshotCommands.IsEnabled = nav.IsEnabled = add.IsEnabled = startup.IsEnabled = false;
        try
        {
            while (rowWrites.Count > 0) await Task.Run(rowWrites.Dequeue());
            if (store.Notice != null)
            {
                binding = true;
                if (store.Settings.Startup == Guid.Empty) startup.SelectedIndex = 0;
                binding = false;
                ShowNotice();
            }
        }
        catch (Exception ex)
        {
            rowWrites.Clear();
            closeAfterSave = false;
            layout.IsEnabled = false;
            try
            {
                var saved = await Task.Run(() => store.List().ToList());
                DisplaySnapshots(saved, current.Id);
                Warn(this, "快照保存失败", "已重新读取磁盘上的快照。\n" + ex.Message);
            }
            catch (Exception readError)
            {
                Warn(this, "无法重新读取快照", ex.Message + "\n" + readError.Message);
            }
            finally { layout.IsEnabled = true; }
        }
        finally
        {
            savingRows = false;
            snapshotCommands.IsEnabled = nav.IsEnabled = true;
            add.IsEnabled = startup.IsEnabled = Desktops.Supported();
            if (closeAfterSave) Close();
        }
    }

    void DeleteSnapshot(Snapshot snapshot)
    {
        var dialog = new Window
        {
            Owner = this, Title = "删除快照", Width = 430, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, FontFamily = FontFamily
        };
        var cancelDelete = Btn("取消");
        cancelDelete.IsCancel = true;
        cancelDelete.IsDefault = true;
        var confirm = Btn("确认删除", true);
        confirm.Background = confirm.BorderBrush = Ink("#AB342D");
        confirm.Click += (_, _) => dialog.DialogResult = true;
        var message = "将永久删除这份快照及其上一版，无法撤销。当前窗口和原文件不受影响。";
        if (store.Settings.Startup == snapshot.Id) message += "\n同时关闭启动时自动恢复。";
        Frame(dialog, new StackPanel
        {
            Margin = new Thickness(24, 14, 24, 22),
            Children = {
                Text("删除「" + snapshot.Name + "」？", 17, "#1B333A", true),
                Space(Text(message, 14, "#526B70"), 10, 22),
                Bar(new Grid(), cancelDelete, confirm)
            }
        }, dialog.Title);
        if (dialog.ShowDialog() != true) return;
        try
        {
            store.Delete(snapshot);
            Refresh(Guid.Empty);
        }
        catch (Exception ex) { Warn(this, "删除失败", ex.Message); }
    }
}
