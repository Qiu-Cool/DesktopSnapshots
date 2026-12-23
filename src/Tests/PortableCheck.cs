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
            var broken = new Store(home);
            check(broken.Settings.Startup == Guid.Empty && broken.List().Single(x => x.Id == sample.Id).Error != null &&
                File.ReadAllBytes(file).SequenceEqual(original), "旧资料不全隔离原件");
            broken.Save(new Snapshot { Name = "仍可新建" + missing, Items = sample.Items });
            check(File.Exists(keyPath) != missing, "不创建或重置旧密钥");
        }
        File.WriteAllBytes(keyPath, key);
        var upgraded = Store.OpenFolder(home, "");
        check(!File.Exists(keyPath) && Directory.GetFiles(home, "*.zip", SearchOption.AllDirectories).Length == 0 &&
            Directory.GetFileSystemEntries(root).All(f => f.EndsWith(".snap")) &&
            File.ReadAllBytes(Path.Combine(home, Store.Local, "旧版原件", name)).SequenceEqual(original) &&
            upgraded.Settings.Startup == sample.Id && !upgraded.Settings.Visit, "旧版备份和授权迁移");
        var ext = Directory.CreateDirectory(Path.Combine(home, Browsers.Extension)).FullName;
        BrowserExtension.Prepare(home);
        check(File.ReadAllText(Path.Combine(ext, "pair.js")).Contains(Convert.ToBase64String(pair)), "旧版配对转换");
        var clean = new Store(home);
        check(clean.List().Count(x => x.Error == null) == 3 && clean.Settings.Startup == sample.Id, "无密钥重启");
        clean.Undo(clean.List().Single(x => x.Id == sample.Id));
        check(new Store(home).Settings.Startup == sample.Id, "撤销同步更新授权");
        var single = Directory.CreateDirectory(Path.Combine(temp, "单独带走", Store.Folder)).FullName;
        file = Path.Combine(root, sample.Name + ".snap");
        File.Copy(file, Path.Combine(single, name));
        var moved = new Store(Path.GetDirectoryName(single));
        check(moved.List().Single().Name == sample.Name && Directory.GetFiles(single).Length == 1, "单文件直接回读");
        File.Copy(clean.BackupOf(sample.Id), file, true);
        check(new Store(home).Settings.Startup == Guid.Empty, "目标替换暂停自动执行");
    }

    static void CheckNames(string temp, Snapshot sample, byte[] plain, Action<bool, string> check)
    {
        var home = Path.Combine(temp, "快照文件命名");
        var folder = Directory.CreateDirectory(Path.Combine(home, Store.Folder)).FullName;
        string At(string stem) => Path.Combine(folder, stem + ".snap");
        var original = Portable.Pack(plain);
        var legacy = At(sample.Id.ToString("N"));
        File.WriteAllBytes(legacy, original);
        using (File.Open(legacy, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var busy = new Store(home);
            check(busy.Notice != null && busy.List().Single().Id == sample.Id &&
                File.ReadAllBytes(legacy).SequenceEqual(original), "占用时保留原文件并可读");
        }
        var store = new Store(home);
        check(!File.Exists(legacy) && File.ReadAllBytes(At(sample.Name)).SequenceEqual(original), "旧编号仅改名");
        var s = store.List().Single();
        store.Configure(s.Id);
        store.Rename(s, "周报 12:30/复核");
        var first = At("周报 12：30／复核");
        using (File.Open(first, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool failed = false;
            try { store.Rename(s, "冲突改名"); }
            catch (IOException) { failed = true; }
            check(failed && !File.Exists(At("冲突改名")) && store.List().Single().Name == "周报 12:30/复核",
                "占用时拒绝改名且保留内容");
        }
        check(File.Exists(first) && !File.Exists(At(sample.Name)), "改名同步且特殊符号不产生子目录");
        var second = new Snapshot { Name = "周报 12：30／复核", Items = sample.Items };
        store.Save(second);
        var other = At("周报 12：30／复核 (2)");
        check(File.Exists(other) && new Store(home).Settings.Startup == s.Id, "文件名相撞加序号并保留启动授权");
        var before = File.ReadAllBytes(first);
        store.Rename(second, "CON.txt");
        check(File.Exists(At("_CON.txt")) && !File.Exists(other) && File.ReadAllBytes(first).SequenceEqual(before), "保留名和同名原件");
        File.WriteAllText(At("占位"), "损坏");
        store.Rename(second, "占位");
        check(File.ReadAllText(At("占位")) == "损坏" && File.Exists(At("占位 (2)")), "不覆盖损坏文件");
        store.Rename(second, "文档ABC");
        store.Rename(second, "文档abc");
        check(Directory.GetFiles(folder).Contains(At("文档abc")), "大小写改名");
        File.Copy(first, At("另一份"));
        var duplicate = new Store(home);
        check(duplicate.Settings.Startup == Guid.Empty && duplicate.List().Count(x => x.Id == s.Id && x.Error != null) == 2 &&
            File.ReadAllBytes(first).SequenceEqual(before), "重复编号不触发启动、不覆盖");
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
        CheckNames(temp, sample, m.ToArray(), check);
        CheckUpgrade(temp, sample, m.ToArray(), check);
        var old = ProtectedData.Protect(m.ToArray(), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, old);
        File.WriteAllBytes(path + ".bak", old);
        var first = Store.OpenFolder(home, legacy);
        check(first.Settings.Startup == Guid.Empty && first.List().Single().Name == sample.Name &&
              first.HasBackup(sample.Id) && File.ReadAllBytes(path).SequenceEqual(old), "旧记录主副本迁移");
        filename = sample.Name + ".snap";
        first.Undo(first.List().Single());
        var other = new Snapshot { Name = "另一个目标", Items = sample.Items };
        first.Save(other);
        first.Configure(other.Id);
        var prefs = Path.Combine(home, Store.Local, "settings.json");
        check(!File.ReadAllText(prefs).Contains("Visit"), "新设置不写旧开关");
        using (var sha = SHA256.Create())
        using (var stream = File.Create(prefs))
        {
            var context = sha.ComputeHash(File.ReadAllBytes(Path.Combine(home, Store.Folder, filename)));
            new DataContractJsonSerializer(typeof(Preferences)).WriteObject(stream, new Preferences {
                Startup = sample.Id, Visit = true, Approval = Portable.Approve(sample.Id, true, context)
            });
        }
        var ext = Directory.CreateDirectory(Path.Combine(home, Browsers.Extension)).FullName;
        var oldExt = Directory.CreateDirectory(Path.Combine(home, "360网址采集")).FullName;
        string script = "const pairKey = '" + Convert.ToBase64String(Portable.Random(32)) + "';";
        File.WriteAllText(Path.Combine(oldExt, "pair.js"), script);
        BrowserExtension.Prepare(home);
        check(File.ReadAllText(Path.Combine(ext, "pair.js")) == script, "旧扩展配对");
        var lost = Path.Combine(home, "模拟拖走");
        Directory.Move(ext, lost);
        BrowserExtension.Prepare(home);
        var files = new[] { "manifest.json", "tabs.js", "pair.js" };
        bool Intact() => files.All(f => File.ReadAllBytes(Path.Combine(lost, f)).SequenceEqual(File.ReadAllBytes(Path.Combine(ext, f))));
        check(Intact() && File.ReadAllText(Path.Combine(ext, "tabs.js")).Contains("importScripts") &&
            File.ReadAllText(Path.Combine(ext, "manifest.json")).Contains("manifest_version"), "整目录丢失自动恢复原配对");
        foreach (var part in files) File.WriteAllText(Path.Combine(ext, part), "损坏");
        BrowserExtension.Prepare(home);
        check(Intact(), "三个文件损坏自动修复");
        var blocked = Directory.CreateDirectory(Path.Combine(temp, "无法写入")).FullName;
        File.WriteAllText(Path.Combine(blocked, Browsers.Extension), "占位");
        bool explained = false;
        try { BrowserExtension.Prepare(blocked); }
        catch (IOException ex) { explained = ex.Message.Contains("写入权限"); }
        check(explained, "修复被阻止时提供处理办法");
        var upgrade = Path.Combine(temp, "升级");
        var data = Directory.CreateDirectory(Path.Combine(upgrade, "Data")).FullName;
        foreach (var f in Directory.EnumerateFiles(Path.Combine(home, Store.Folder)))
            File.Copy(f, Path.Combine(data, Path.GetFileName(f)));
        Directory.CreateDirectory(Path.Combine(upgrade, Store.Folder));
        var migrated = Store.OpenFolder(upgrade, legacy);
        check(migrated.List().Count(x => x.Error == null) == 2 && !migrated.Settings.Visit &&
            File.Exists(Path.Combine(data, filename)), "绿色包空目录兼容 Data 升级并保留原件");
        foreach (var entry in migrated.List().ToArray()) migrated.Delete(entry);
        check(!Store.OpenFolder(upgrade, legacy).List().Any() &&
            !Directory.EnumerateFileSystemEntries(Path.Combine(upgrade, Store.Folder)).Any(), "删空后不得重新导入旧目录");
        var source = Path.Combine(home, Store.Folder);
        check(Directory.GetFileSystemEntries(source).Length == 2 && Directory.GetFiles(source, "*.snap").Length == 2 &&
            Store.OpenFolder(home, legacy).Settings.Startup == sample.Id, "快照独立存放并沿用本机授权");
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.EnumerateFiles(Path.Combine(home, Store.Folder)))
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)));
        var moved = Store.OpenFolder(Path.GetDirectoryName(dest), legacy);
        check(moved.Settings.Startup == Guid.Empty && !moved.HasBackup(sample.Id) &&
            moved.List().Count(x => x.Error == null) == 2, "只复制快照不携带启动授权和撤销记录");
        var newExt = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(dest), Browsers.Extension)).FullName;
        BrowserExtension.Prepare(Path.GetDirectoryName(dest));
        check(File.ReadAllText(Path.Combine(newExt, "pair.js")) != script, "单独复制快照不携带配对");
        moved.Configure(sample.Id);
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
        var chrome = WindowChrome.GetWindowChrome(view);
        check(view.WindowStyle == WindowStyle.SingleBorderWindow && !view.AllowsTransparency &&
            chrome != null && !chrome.UseAeroCaptionButtons && chrome.GlassFrameThickness == new Thickness(1) &&
            view.Surface is System.Windows.Controls.Border edge && edge.BorderThickness == new Thickness(1) &&
            edge.BorderBrush != null && view.Icon != null, "系统阴影窗框、细边、自绘标题栏和嵌入图标");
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
        var settings = Path.Combine(Path.GetDirectoryName(dest), Store.Local, "settings.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace(sample.Id.ToString(), other.Id.ToString()));
        check(new Store(Path.GetDirectoryName(dest)).Settings.Startup == Guid.Empty, "设置变化暂停自动执行");
        moved.Configure(Guid.Empty);
        check(new Store(Path.GetDirectoryName(dest)).Settings.Startup == Guid.Empty && !File.Exists(settings), "关闭启动恢复");
        var zip = "升级前备份-" + Guid.NewGuid().ToString("N") + ".zip";
        File.WriteAllText(Path.Combine(dest, zip), "旧备份");
        Directory.CreateDirectory(Path.Combine(dest, "已删除"));
        File.WriteAllText(Path.Combine(dest, ".lock"), "");
        File.Copy(prefs, Path.Combine(dest, "settings.json"));
        File.Copy(Path.Combine(home, Store.Folder, filename), file);
        var reopened = new Store(Path.GetDirectoryName(dest));
        check(reopened.Settings.Startup == sample.Id && Directory.GetFileSystemEntries(dest).Length == 2 &&
            File.Exists(Path.Combine(Path.GetDirectoryName(dest), Store.Local, "旧版留存", zip)), "混合目录无损整理");
        var last = reopened.List().Single(x => x.Id == sample.Id);
        reopened.Save(last);
        check(reopened.HasBackup(last.Id) && Directory.GetFileSystemEntries(dest).All(f => f.EndsWith(".snap")), "覆盖备份独立");
        reopened.Delete(last);
        check(!File.Exists(file) && !reopened.HasBackup(last.Id) && !File.Exists(settings) &&
            Directory.GetFileSystemEntries(dest).Length == 1, "永久删除及关闭启动恢复");
    }
}
