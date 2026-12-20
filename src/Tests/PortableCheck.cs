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
    // 构造 v0.9 至 v0.11 的测试数据，生产代码不再生成这种格式。
    static byte[] OldRecord(byte[] plain, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key.Take(32).ToArray();
        using var encrypt = aes.CreateEncryptor();
        var cipher = encrypt.TransformFinalBlock(plain, 0, plain.Length);
        var payload = new byte[] { 1 }.Concat(aes.IV).Concat(cipher).ToArray();
        using var mac = new HMACSHA256(key.Skip(32).ToArray());
        return payload.Concat(mac.ComputeHash(payload)).ToArray();
    }

    static void CheckUpgrade(string temp, Snapshot sample, byte[] plain, Action<bool, string> check)
    {
        var home = Directory.CreateDirectory(Path.Combine(temp, "便携旧版")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(home, Store.Folder)).FullName;
        var name = sample.Id.ToString("N") + ".snap";
        var file = Path.Combine(root, name);
        var key = Portable.Random(64);
        var keyPath = Path.Combine(root, Portable.LegacyKey);
        var pair = Portable.Random(32);
        var original = OldRecord(plain, key);
        File.WriteAllBytes(file, original);
        File.WriteAllBytes(file + ".bak", original);
        File.WriteAllBytes(Path.Combine(root, "浏览器配对.dat"), OldRecord(pair, key));
        using (var stream = File.Create(Path.Combine(root, "settings.json")))
            new DataContractJsonSerializer(typeof(Preferences)).WriteObject(stream, new Preferences {
                Startup = sample.Id, Visit = true, Approval = Portable.Approve(sample.Id, true, key)
            });

        foreach (var missing in new[] { true, false })
        {
            if (!missing) File.WriteAllBytes(keyPath, Portable.Random(64));
            var broken = new Store(root);
            check(broken.Settings.Startup == Guid.Empty && broken.List().Single(x => x.Id == sample.Id).Error != null &&
                File.ReadAllBytes(file).SequenceEqual(original), "旧资料不全隔离原件");
            broken.Save(new Snapshot { Name = "仍可新建" + missing, Items = sample.Items });
            check(File.Exists(keyPath) != missing, "不创建或重置旧密钥");
        }
        File.WriteAllBytes(keyPath, key);
        var upgraded = Store.OpenFolder(home, "");
        check(!File.Exists(keyPath) && Directory.GetFiles(root, "升级前备份-*.zip").Length == 1 &&
            upgraded.Settings.Startup == sample.Id && upgraded.Settings.Visit, "旧版备份和授权迁移");
        var ext = Directory.CreateDirectory(Path.Combine(home, Browsers.Extension)).FullName;
        upgraded.PairBrowser(home);
        check(File.ReadAllText(Path.Combine(ext, "pair.js")).Contains(Convert.ToBase64String(pair)), "旧版配对转换");
        var clean = new Store(root);
        check(clean.List().Count(x => x.Error == null) == 3 && clean.Settings.Startup == sample.Id, "无密钥重启");
        clean.Undo(clean.List().Single(x => x.Id == sample.Id));
        check(new Store(root).Settings.Startup == sample.Id, "撤销同步更新授权");
        var single = Directory.CreateDirectory(Path.Combine(temp, "单独带走")).FullName;
        File.Copy(file, Path.Combine(single, name));
        var moved = new Store(single);
        check(moved.List().Single().Name == sample.Name && Directory.GetFiles(single).Length == 1, "单文件直接回读");
        File.Copy(file + ".bak", file, true);
        check(new Store(root).Settings.Startup == Guid.Empty, "目标替换暂停自动执行");
    }

    public static void Run(string temp, Snapshot sample, Action<bool, string> check)
    {
        var legacy = Directory.CreateDirectory(Path.Combine(temp, "旧版本")).FullName;
        var home = Path.Combine(temp, "程序");
        var dest = Path.Combine(temp, "新路径", Store.Folder);
        var filename = sample.Id.ToString("N") + ".snap";
        var path = Path.Combine(legacy, filename);
        using var m = new MemoryStream();
        new DataContractJsonSerializer(typeof(Snapshot)).WriteObject(m, sample);
        CheckUpgrade(temp, sample, m.ToArray(), check);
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
        var ext = Directory.CreateDirectory(Path.Combine(home, Browsers.Extension)).FullName;
        var oldExt = Directory.CreateDirectory(Path.Combine(home, "360网址采集")).FullName;
        string script = "const pairKey = '" + Convert.ToBase64String(Portable.Random(32)) + "';";
        File.WriteAllText(Path.Combine(oldExt, "pair.js"), script);
        first.PairBrowser(home);
        check(File.ReadAllText(Path.Combine(ext, "pair.js")) == script, "旧扩展配对");
        var upgrade = Path.Combine(temp, "升级");
        var data = Directory.CreateDirectory(Path.Combine(upgrade, "Data")).FullName;
        foreach (var f in Directory.EnumerateFiles(Path.Combine(home, Store.Folder)))
            File.Copy(f, Path.Combine(data, Path.GetFileName(f)));
        Directory.CreateDirectory(Path.Combine(upgrade, Store.Folder));
        var migrated = Store.OpenFolder(upgrade, legacy);
        check(migrated.List().Count(x => x.Error == null) == 2 && migrated.Settings.Visit &&
            File.Exists(Path.Combine(data, filename)), "绿色包空目录兼容 Data 升级并保留原件");
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(home, Store.Folder)))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        var moved = Store.OpenFolder(Path.GetDirectoryName(dest), legacy);
        check(moved.Settings.Startup == sample.Id && moved.Settings.Visit && moved.List().Count() == 2, "便携设置和快照");
        var newExt = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(dest), Browsers.Extension)).FullName;
        moved.PairBrowser(Path.GetDirectoryName(dest));
        check(File.ReadAllText(Path.Combine(newExt, "pair.js")) == script, "换目录保留扩展配对");
        var record = moved.List().Single(s => s.Id == sample.Id);
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        bool refused = false;
        try { global::Restore.Remap(record, ids.Take(1).ToArray()); } catch { refused = true; }
        global::Restore.Remap(record, ids);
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
