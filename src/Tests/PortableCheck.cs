using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Shell;

static class PortableCheck
{
    public static void Run(string temp, Snapshot sample, Action<bool, string> check)
    {
        var legacy = Directory.CreateDirectory(Path.Combine(temp, "旧版本")).FullName;
        var home = Path.Combine(temp, "程序");
        var dest = Path.Combine(temp, "新路径", "Data");
        var filename = sample.Id.ToString("N") + ".snap";
        var path = Path.Combine(legacy, filename);
        using var m = new MemoryStream();
        new DataContractJsonSerializer(typeof(Snapshot)).WriteObject(m, sample);
        var old = ProtectedData.Protect(m.ToArray(), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, old);
        File.WriteAllBytes(path + ".bak", old);
        var first = Store.OpenFolder(home, legacy);
        check(first.Settings.Startup == Guid.Empty && first.List().Single().Name == sample.Name &&
              first.HasBackup(sample.Id) && File.ReadAllBytes(path).SequenceEqual(old), "旧记录主副本迁移");
        first.Undo(first.List().Single());
        var other = new Snapshot { Name = "另一个目标", Items = sample.Items };
        first.Save(other);
        first.Configure(other.Id, false);
        first.Configure(sample.Id, true);
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(home, "Data")))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        var moved = Store.OpenFolder(Path.GetDirectoryName(dest), legacy);
        check(moved.Settings.Startup == sample.Id && moved.Settings.Visit && moved.List().Count() == 2, "便携设置和快照");
        var record = moved.List().Single(s => s.Id == sample.Id);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        bool refused = false;
        try { MainView.Remap(record, ids.Take(1).ToArray()); } catch { refused = true; }
        MainView.Remap(record, ids);
        check(refused && record.Items.All(i => i.Desktop == ids[i.Number - 1]) &&
            record.Images.All(i => ids.Contains(i.Desktop)), "迁移桌面和截图");
        int calls = 0, ticks = 0;
        Task Tick(int _, CancellationToken token) { ticks++; return Task.CompletedTask; }
        Task Restore() { calls++; return Task.CompletedTask; }
        var view = new MainView(moved);
        check(view.WindowStyle == WindowStyle.None && WindowChrome.GetWindowChrome(view) != null && view.Icon != null,
            "无系统标题栏和嵌入图标");
        view.RunStartup(true, Tick, Restore).GetAwaiter().GetResult();
        check(calls == 0 && ticks == 0, "更新静默");
        view.RunStartup(false, Tick, Restore).GetAwaiter().GetResult();
        view.RunStartup(false, Tick, Restore).GetAwaiter().GetResult();
        check(calls == 1 && ticks == 5 && view.SelectedId == sample.Id, "指定启动一次");
        view.Close();
        view = new MainView(moved);
        view.RunStartup(false, (_, _) => Task.FromCanceled(new CancellationToken(true)), Restore).GetAwaiter().GetResult();
        check(calls == 1, "取消倒计时");
        view.Close();
        var file = Path.Combine(dest, filename);
        var bytes = File.ReadAllBytes(file);
        bytes[24] ^= 1;
        File.WriteAllBytes(file, bytes);
        view = new MainView(moved);
        view.RunStartup(false, Tick, Restore).GetAwaiter().GetResult();
        check(calls == 1 && moved.List().Count(i => i.Error != null) == 1, "损坏不回退");
        view.Close();
        File.Delete(file);
        view = new MainView(moved);
        view.RunStartup(false, Tick, Restore).GetAwaiter().GetResult();
        check(calls == 1 && moved.List().Single().Id == other.Id, "缺失不回退、不重复迁移");
        view.Close();
        var settings = Path.Combine(dest, "settings.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace(sample.Id.ToString(), other.Id.ToString()));
        check(new Store(dest).Settings.Startup == Guid.Empty, "设置变化暂停自动执行");
        moved.Configure(Guid.Empty, false);
        check(new Store(dest).Settings.Startup == Guid.Empty, "关闭启动恢复");
    }
}
