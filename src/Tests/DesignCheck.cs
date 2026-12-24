using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

static class DesignCheck
{
    // 模拟三种自动化对象。CAD 从 0 开始，Adobe 从 1 开始。
    internal sealed class Doc
    {
        public string FullName;
        public App Owner;
        public void Activate() => Owner.ActiveDocument = this;
    }

    internal sealed class Collection
    {
        public App Owner;
        public int Start;
        public List<Doc> List = new();
        public int Count => List.Count;
        public Doc Item(int index) => List[index - Start];
        public void Open(string path)
        {
            if (Start != 0) throw new Exception("应使用应用打开");
            Owner.Add(path);
        }
    }

    internal sealed class App
    {
        public Collection Documents;
        public Doc ActiveDocument;
        public App(int start) { Documents = new Collection { Owner = this, Start = start }; }
        public void Add(string path)
        {
            ActiveDocument = new Doc { Owner = this, FullName = path };
            Documents.List.Add(ActiveDocument);
        }
        public void Open(string path)
        {
            if (Documents.Start != 1) throw new Exception("应使用集合打开");
            Add(path);
        }
    }

    internal static void Run(string dir, Action<bool, string> check)
    {
        void Reject(Action fn, string reason)
        {
            try { fn(); }
            catch (Exception) { return; }
            throw new Exception(reason);
        }
        var desktop = Guid.NewGuid();
        Item New(string path) => new Item { Type = "应用", Path = path, Desktop = desktop,
            Number = 1, Normal = new Rectangle(0, 0, 480, 360) };
        foreach (var (name, ext, start) in new[] { ("Photoshop", ".psd", 1), ("acad", ".dwg", 0), ("Illustrator", ".ai", 1) })
        {
            string a = @"D:\甲\计划" + ext, b = @"D:\乙\计划" + ext;
            var source = new App(start);
            source.Add(a);
            source.Add("未保存");
            source.Add(@"D:\计划.exe");
            source.Add(b);
            source.Documents.Item(start).Activate();
            var original = New(name);
            DesignFiles.Read(original, source);
            var store = new Store(Path.Combine(dir, name));
            store.Save(new Snapshot { Name = name, Items = { original } });
            var saved = store.List().Single().Items.Single();
            check(saved.CanOpen && saved.Files.Length == 2 && saved.ActiveFile == a && saved.SkippedFiles == 2 &&
                DesignFiles.Unchanged(saved, original) && saved.Hint.Contains("跳过 2"), name + " 文件回读");
            var target = new App(start);
            target.Add(a);
            Reject(() => DesignFiles.Restore(saved, target, new CancellationToken(true), _ => true), "未取消");
            Reject(() => DesignFiles.Restore(saved, target, default, _ => false), "缺失未报错");
            check(target.Documents.Count == 1, "取消或丢失后误开");
            for (int n = 0; n < 2; n++) DesignFiles.Restore(saved, target, default, _ => true);
            check(target.Documents.Count == 2 && target.ActiveDocument.FullName == a, name + " 补开及活动文档");
            target.Add(a);
            Reject(() => DesignFiles.Verify(saved, target), "重复路径未拒绝");
            foreach (var invalid in new[] { @"\\共享\例" + ext, @"D:\..\例" + ext, a + ".exe", a + ":例" + ext, "计划" + ext })
                check(!DesignFiles.Allowed(name, invalid), "异常路径");
            saved.ActiveFile = @"D:\其它" + ext;
            check(!DesignFiles.Valid(saved) && !New(name).CanOpen, "活动文件越界或旧版补开");
        }
        var store2 = new Store(Path.Combine(dir, "移除"));
        var left = New("Photoshop");
        var right = New("Photoshop");
        right.Z = 1;
        var last = New("acad");
        last.Desktop = Guid.NewGuid();
        last.Number = 2;
        var snap = new Snapshot { Name = "移除", Items = { left, right, last },
            Images = { new Preview { Desktop = desktop, Image = new byte[] { 1 } }, new Preview { Desktop = last.Desktop } } };
        store2.Save(snap);
        store2.Configure(snap.Id);
        store2.RemoveWindow(snap, left);
        Reject(() => store2.RemoveWindow(snap, right), "过期写入");
        Snapshot Read() => new Store(Path.Combine(dir, "移除")).List().Single();
        var after = Read();
        check(after.Items.Count == 2 && after.Items.Single(i => i.Same(left)).Z == 1 && store2.EditBackup(after)?.Items.Count == 3 &&
            new Store(Path.Combine(dir, "移除")).Settings.Startup == snap.Id, "移除同应用单行及启动授权");
        store2.RemoveWindow(after, after.Items.Last());
        var one = Read();
        check(one.Groups.Count() == 1 && one.Images.Single().Desktop == desktop, "空分组及截图");
        Reject(() => store2.RemoveWindow(one, one.Items.Single()), "不允许移空");
        store2.Rename(one, "新名称");
        store2.UndoEdit(one);
        var undone = Read();
        check(undone.Items.Count == 2 && undone.Images.Count == 2 && undone.Saved == one.Saved &&
            undone.Name == "新名称" && store2.EditBackup(undone) == null, "还原后保留新名称及时间，撤销只限一次");
        Reject(() => store2.UndoEdit(undone), "禁止重复还原");
        store2.RemoveWindow(undone, undone.Items.Last());
        store2.Save(Read());
        check(store2.HasBackup(one.Id) && store2.EditBackup(Read()) == null, "普通覆盖不显示移除撤销");

        var before = Read();
        var word = New(@"D:\新报告.docx");
        word.Type = "Word";
        word.WordPage = 32;
        word.WindowToken = "文档";
        var web = New("chrome");
        web.Urls = new[] { "https://example.org/" };
        web.WindowToken = "浏览器";
        web.Z = 3;
        var additions = new List<Item> { web, word };
        store2.AddWindows(before, additions, 2, desktop);
        var added = Read();
        check(added.Items.Count == 3 && added.Groups.Count() == 2 && added.Items[0].Desktop == desktop &&
            added.Items[1].Number == 2 && added.Items[1].Desktop != desktop && added.Items[1].WordPage == 32 &&
            added.Items[2].Desktop == added.Items[1].Desktop && added.Items[2].Urls.SequenceEqual(web.Urls) &&
            added.Saved == before.Saved && added.Images.Single().Image.SequenceEqual(before.Images.Single().Image) &&
            word.Number == 1 && word.Desktop == desktop && added.AddedCount == 2 &&
            new Store(Path.Combine(dir, "移除")).Settings.Startup == before.Id, "批量追加至空组、桌面重排及启动目标");
        Reject(() => store2.AddWindows(before, additions, 2, desktop), "拒绝过期追加");
        Reject(() => store2.AddWindows(added, additions, 1, desktop), "拒绝同窗重复添加");
        Reject(() => store2.AddWindows(added, new() { New("WeChatAppEx") }, 1, desktop), "拒绝子窗口");
        Reject(() => store2.AddWindows(added, new() { New("测试") }, 3, Guid.Empty), "拒绝消失的目标桌面");
        var mapped = Read();
        var newFirst = Guid.NewGuid();
        Restore.Remap(mapped, new[] { newFirst, desktop });
        check(mapped.Items[0].Desktop == newFirst && mapped.Items.Skip(1).All(i => i.Desktop == desktop),
            "重排后按目标序号归组");
        store2.Rename(added, "已追加");
        store2.UndoEdit(added);
        var reverted = Read();
        check(reverted.Name == "已追加" && reverted.Items.Count == 1 && reverted.DesktopCount == before.DesktopCount &&
            reverted.AddedCount == 0 && store2.EditBackup(reverted) == null, "重开后撤销整批添加");
        store2.AddWindows(reverted, additions, 1, Guid.NewGuid());
        var combined = Read();
        check(combined.Groups.Count() == 1 && combined.Items.All(i => i.Desktop == desktop) &&
            combined.Items.Select(i => i.Z).SequenceEqual(new[] { 1, 2, 3 }), "加入已有组保持原层序");
        store2.RemoveWindow(combined, combined.Items[1]);
        check(store2.EditBackup(Read())?.Items.Count == 3 && Read().AddedCount == 0, "追加后单行移除只回退一步");

        var root = Path.Combine(dir, "浏览器");
        var profile = Directory.CreateDirectory(Path.Combine(root, "Default", "360UID示例_V8")).FullName;
        File.WriteAllText(Path.Combine(root, "Default", "Preferences"), "{}");
        foreach (var (location, state, path, enabled) in new[] {
            (4, 0, Browsers.Folder, false), (8, 1, Browsers.Folder, false),
            (4, 1, Browsers.Folder + "旧", false), (4, 1, Browsers.Folder, true) })
        {
            File.WriteAllText(Path.Combine(profile, "Preferences"),
                "{\"extensions\":{\"settings\":{\"示例\":{\"location\":" + location + ",\"state\":" + state +
                ",\"path\":\"" + path.Replace("\\", "\\\\") + "\"}}}}");
            check(BrowserProfile.Enabled360(root) == enabled, "360 账号目录启用状态");
        }
    }
}
