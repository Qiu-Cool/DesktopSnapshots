using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

static class RecoveryCheck
{
    internal sealed class Slides
    {
        public int Count => 32;
        public dynamic FindBySlideID(int id) => id == 567 ? new { SlideIndex = 17 } : throw new ArgumentException();
    }

    internal sealed class View
    {
        public dynamic Slide => new { SlideID = 567, SlideIndex = Page > 0 ? Page : 23 };
        public int Page;
        public void GotoSlide(int page) => Page = page;
    }

    public static void Run(string dir, Action<bool, string> check)
    {
        var wx = new Item { Type = "应用", Path = "Weixin" };
        check(wx.Same(new Item { Type = "应用", Path = "WeChat" }), "跨微信版本匹配");
        foreach (int when in new[] { 0, 1, 2 })
        {
            int checks = 0, lookup = 0, wake = 0, start = 0;
            WeChat.OpenOrWake(() => checks++ >= when, () => { lookup++; return "测试"; },
                () => { wake++; return Array.Empty<bool>(); }, path => start++);
            check(lookup == (when == 0 ? 0 : 1) && start == (when == 2 ? 1 : 0) && start + wake == 1,
                "后台微信、并发启动或完全退出");
        }

        var calls = new List<uint>();
        using var image = Previews.Best(wx, false, flag =>
        {
            calls.Add(flag);
            var b = new Bitmap(1200, 700);
            using var g = Graphics.FromImage(b);
            g.Clear(Color.Gainsboro);
            if (flag == 2) g.FillRectangle(Brushes.Green, 100, 100, 200, 320);
            return b;
        });
        check(image != null && calls.SequenceEqual(new uint[] { 0, 2 }), "微信常规绘制空白后重试");
        using var surface = Previews.Best(wx, false, flag => flag == uint.MaxValue ? new Bitmap(image) : null);
        check(surface != null, "绘制接口失败时读取窗口表面");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var ppt = new Item { Type = "PPT", Path = @"D:\样本.pptx", Number = 1, Desktop = a, Normal = new Rectangle(0, 0, 800, 600) };
        var view = new View();
        var w = new { View = view, Presentation = new { Slides = new Slides() } };
        OfficeWindows.ReadSlide(ppt, w);
        Previews.Remember(ppt, image);
        var store = new Store(Path.Combine(dir, "定位"));
        store.Save(new Snapshot { Name = "定位测试", Items = new List<Item> { ppt } });
        var copy = store.List().Single().Items.Single();
        check(copy.SlideId == 567 && copy.SlideNumber == 23 && copy.Thumbnail == ppt.Thumbnail, "页信息与单图读写");
        using (var thumb = new Bitmap(new MemoryStream(Convert.FromBase64String(copy.Thumbnail))))
            check(thumb.Width == 960 && thumb.Height <= 640, "缩略图尺寸");
        check(OfficeWindows.GoToSlide(copy, w) && view.Page == 17, "按幻灯片 ID 而非旧页序定位");
        view.Page = 0;
        copy.SlideId = 888;
        OfficeWindows.GoToSlide(copy, w);
        check(view.Page == 0, "删除原页后不跳错页");
        check(OfficeWindows.SlideTarget(0, 0, 32, null) == 0 && OfficeWindows.SlideTarget(0, 33, 32, null) == 0, "旧记录和越界页");

        Item Codex(int z, string mode, string token = null) =>
            new() { Type = "Codex", Path = "Codex", Desktop = a, Mode = mode, Z = z, WindowToken = token };
        var first = Codex(1, "普通");
        var second = Codex(2, "最大化");
        var small = Codex(3, "普通", "小");
        var large = Codex(0, "最大化", "大");
        var saved = new[] { first, second };
        var live = new[] { large, small };
        var pairs = Plan.CodexWindows(saved, live);
        check(pairs[first] == small && pairs[second] == large, "旧快照双 Codex 不重复分配");
        check(Plan.CodexWindows(saved, new[] { large }).Single().Key == second, "缺一扇只匹配可用窗");
        first.WindowToken = large.WindowToken;
        pairs = Plan.CodexWindows(saved, live);
        check(pairs[first] == large && pairs[second] == small, "原窗口优先于尺寸");
        check(Plan.CodexWindows(new[] { second }, new[] { large, Codex(4, "最大化") }).Count == 0, "多余候选拒绝猜测");
        check(Plan.CodexWindows(new[] { second }, new[] { small })[second] == small, "唯一 Codex 已打开时复用");
        var skipped = new Outcome();
        skipped.SkipCodex(first, true);
        skipped.SkipCodex(second, false);
        check(skipped.Notices[first].Contains("多个窗口") && skipped.Notices[second].Contains("已分配") &&
            skipped.Failed.Count == 0 && !skipped.Issues().Any(), "Codex 已开跳过只提示");
        CheckOfficeWait(check);
        CheckWordRecovery(a, b, check);
        var cockpit = new Item { Type = "应用", Path = "cockpit-tools" };
        check(cockpit.CanOpen && Path.GetFileName(Adapters.Installed(cockpit)) == "cockpit-tools.exe", "固定入口");
        CheckFolders(a, b, check);
        CheckInstances(dir, a, b, check);
        CheckApps(check);
        CheckSchedule(a, b, check);
        var missing = new Item { Type = "Excel", SheetName = "隐藏" };
        var sheets = new Dictionary<string, object> { ["隐藏"] = new { Visible = 0, Name = "隐藏" } };
        var excel = new { ActiveSheet = new { Name = "当前", Parent = new { Sheets = sheets } } };
        check(!OfficeWindows.Navigate(missing, excel), "隐藏工作表不强行显示");
        check(new Item { Type = "Word" }.Position == null && new Item { Type = "Excel" }.Position == null,
            "旧记录不定位页表");
    }

    static void CheckWordRecovery(Guid a, Guid b, Action<bool, string> check)
    {
        var saved = new Item { Type = "Word", Path = @"D:\项目\原稿.docx", Desktop = b, Mode = "最大化" };
        Item Window(int h, Guid desktop) => new() { Type = "Word", Path = saved.Path, Desktop = desktop,
            Mode = "普通", H = (IntPtr)h, Pid = 5, WindowToken = "窗口" + h };
        var original = Window(1, a);
        var copy = Window(2, b);
        var both = new List<Item> { copy, original };
        var wait = new OfficeWait(saved);
        Item Match() => wait.Match(new[] { saved }, both, new HashSet<IntPtr>());
        var targets = new List<Item> { saved };
        var anchor = Match();
        check(anchor == original && !wait.Confirmed(anchor, both, true, 0) && !wait.ShouldLaunch &&
            wait.Confirmed(Match(), both, true, 320) && !wait.WaitingForWord, "同路径双窗确认后一起归位，不等待选择");
        both.Reverse();
        check(Match() == anchor && !WordRecovery.CanNavigate(saved, anchor, both) &&
            WordRecovery.Companions(saved, anchor, both, targets).Single() == copy, "双窗逆序仍沿用同一主窗，歧义不跳页");
        check(!WordRecovery.Companions(saved, anchor, both, new List<Item> { saved, saved }).Any(), "多目标不合并");
        saved.WindowToken = copy.WindowToken;
        check(Match() == copy && WordRecovery.CanNavigate(saved, copy, both), "原窗摘要优先");
        saved.WindowToken = null;
        copy.WordRecoveryName = WordRecovery.RecoveryName(saved.Path, "原稿.docx [已恢复] - Word");
        check(Match() == original && WordRecovery.CanNavigate(saved, original, both) &&
            !WordRecovery.CanNavigate(saved, copy, both), "同路径带恢复标记的窗口不跳页");
        copy.WordRecoveryName = null;
        both.Reverse();
        var modal = new Item { Type = "未识别", Path = "Word（被阻塞）", WordBlocked = true, Number = 1 };
        var blocked = new OfficeWait(saved);
        bool warned = false;
        for (int n = 0; n < 3; n++)
        {
            try { blocked.Confirmed(null, new[] { modal }, false, n * 320); }
            catch (Exception e) { warned = e.Message.Contains("桌面 1") && e.Message.Contains("重试"); }
        }
        check(warned && !blocked.ShouldLaunch, "模态框及时提示实际桌面和重试入口");
        var temp = new Item { Type = "未识别", Path = "Word（临时文件）", H = (IntPtr)4, Pid = original.Pid };
        var pair = new List<Item> { original, temp };
        foreach (var name in new[] { @"D:\临时\原稿.asd", @"D:\临时\AutoRecovery save of 原稿.docx.asd",
            @"D:\临时\自动恢复保存的 原稿.asd" })
        {
            temp.WordRecoveryName = WordRecovery.RecoveryName(name, null);
            check(WordRecovery.Companions(saved, original, pair, targets).Single() == temp, "自动恢复临时窗口 " + name);
        }
        var waitWithCopy = new OfficeWait(saved);
        check(!waitWithCopy.Confirmed(null, new[] { temp }, false) && waitWithCopy.ShouldLaunch,
            "只有已识别的自动恢复临时文件时仍可打开原件");
        temp.Pid++;
        check(!WordRecovery.Companions(saved, original, pair, targets).Any(), "不同进程的临时窗不动");
        temp.Pid--;
        temp.WordRecoveryName = WordRecovery.RecoveryName(null, "原稿二 [Recovered] - Word");
        check(!WordRecovery.Companions(saved, original, pair, targets).Any(), "恢复标记也不模糊匹配");
        temp.WordRecoveryName = WordRecovery.RecoveryName(null, "原稿 [Recovered] - Word");
        temp.Type = "Word";
        temp.Path = Path.Combine(Path.GetTempPath(), "自动恢复", "原稿.docx");
        check(WordRecovery.Companions(saved, original, pair, targets).Single() == temp,
            "临时目录内带明确恢复标记的 docx");
        check(!WordRecovery.Companions(saved, original, pair, new List<Item> { saved, temp }).Any(),
            "另有目标位置的临时文件不合并");
        temp.Path = @"D:\资料\原稿.docx";
        check(!WordRecovery.Companions(saved, original, pair, targets).Any(), "普通目录同名文档不靠标题合并");
        temp.Type = "未识别";
        temp.Path = "Word（临时文件）";
        pair.Add(new Item { Type = "Word", Path = @"D:\其他\原稿.docx" });
        check(!WordRecovery.Companions(saved, original, pair, targets).Any(), "同名异路径存在时不猜临时窗口归属");
        wait = new OfficeWait(saved);
        copy.Path = @"D:\备份\原稿.docx";
        check(!WordRecovery.Companions(saved, original, both, targets).Any(), "不移动同名的普通文件");
        check(Match() == original && !wait.Confirmed(original, both, false, 300) && !wait.ShouldLaunch &&
            wait.WaitingForWord && !wait.Confirmed(Match(), both, true, 600) && !wait.WaitingForWord,
            "异路径备份不参与，弹窗阻塞期间不确认");
        both[1] = Window(3, a);
        check(!wait.Confirmed(Match(), both, true, 900) && wait.Confirmed(Match(), both, true, 1200) &&
            !wait.ShouldLaunch, "原件换窗后重新连续确认");
        check(Restore.VerifiedWindow(saved, original, both) == null &&
            Restore.Drifted(saved, both[1], both[1]), "旧句柄不可纠偏，识别启动后落错桌面");
        both[1].Desktop = b;
        check(Restore.Drifted(saved, both[1], both[1]), "桌面正确但窗口状态回弹");
        both[1].Mode = saved.Mode;
        check(!Restore.Drifted(saved, both[1], both[1]), "已归位不重复调整");
        both[1].Path = copy.Path;
        check(Restore.VerifiedWindow(saved, both[1], both) == null, "同句柄文件变化不调整");
    }

    static void CheckOfficeWait(Action<bool, string> check)
    {
        var empty = Array.Empty<Item>();
        foreach (var kind in new[] { "PPT", "Excel", "Word" })
        {
            var saved = new Item { Type = kind, Path = @"D:\甲\示例" };
            var other = new Item { Type = kind, Path = @"D:\乙\示例" };
            var unknown = new Item { Type = "未识别", Path = kind + "（未取得本地路径）" };
            var live = new Item { Type = kind, Path = saved.Path, H = (IntPtr)1, Pid = 2 };
            var changed = new Item { Type = kind, Path = saved.Path, H = (IntPtr)1, Pid = 3 };
            var wait = new OfficeWait(saved);
            check(!wait.Confirmed(null, empty, false, 0) && wait.ShouldLaunch, "缺窗时可启动");
            wait.Launched();
            check(!wait.Confirmed(null, new[] { unknown }, false, 16500) && !wait.ShouldLaunch &&
                !wait.Confirmed(live, new[] { live }, true, 17000) &&
                !wait.Confirmed(null, empty, false, 18000) && !wait.ShouldLaunch &&
                !wait.Confirmed(live, new[] { live }, true, 19000) &&
                !wait.Confirmed(changed, new[] { changed }, true, 20000) &&
                wait.Confirmed(changed, new[] { changed }, true, 21000), "冷启动、失联及同句柄换进程后连续确认");
            wait = new OfficeWait(saved);
            check(!wait.Confirmed(null, new[] { unknown }, false, 0) && !wait.ShouldLaunch, "先等已有窗口识别");
            string Timeout(params Item[] candidates)
            {
                try { wait.Confirmed(null, candidates, false, 45000); }
                catch (Exception e) { return e.Message; }
                return "";
            }
            check(Timeout(unknown).Contains("读不到文件路径") && Timeout(other).Contains("路径一致") &&
                Timeout().Contains("未检测到"), "冷启动失败分清未就绪、其他文件和未见窗口");
        }
    }

    static void CheckInstances(string dir, Guid a, Guid b, Action<bool, string> check)
    {
        Item Window(int n, int h, string path, string url = null) => new()
        {
            Number = n, Desktop = n == 1 ? a : b, H = new IntPtr(h), WindowToken = "原窗" + h,
            Normal = new Rectangle(0, 0, 900, 600), Mode = "最大化", Pid = 80,
            Type = path.EndsWith(".pptx") ? "PPT" : "应用", Path = path,
            Urls = url == null ? null : new[] { "https://example.org/shared", url }
        };
        var x = Window(1, 1, @"D:\甲\汇报.pptx");
        var y = Window(2, 2, @"D:\乙\汇报.pptx");
        x.SlideId = 311;
        y.SlideId = 312;
        var first = Window(1, 3, "360ChromeX", "https://example.org/a");
        var second = Window(2, 4, first.Path, "https://example.org/b");
        var store = new Store(Path.Combine(dir, "跨桌面实例"));
        store.Save(new Snapshot { Name = "双桌面", Items = { x, y, first, second } });
        var saved = store.List().Single().Items;
        var live = new[] { second, y, first, x };
        foreach (var window in live)
        {
            window.Desktop = window.Desktop == a ? b : a;
            window.WindowToken = null;
            if (window.HasUrls) Array.Reverse(window.Urls);
        }
        for (int round = 0; round < 2; round++)
        {
            var unused = live.ToList();
            foreach (var i in saved.AsEnumerable().Reverse())
            {
                var match = Plan.Instance(i, saved, unused);
                check(match != null && i.WindowToken == "原窗" + match.H && match.SlideId == i.SlideId &&
                    unused.Remove(match), "同进程双 360 和同名双 PPT 互换桌面后按内容复用");
                match.Desktop = i.Desktop;
            }
            check(unused.Count == 0, "重复恢复无新增");
        }
        check(Plan.Instance(saved[0], saved, new[] { y }) == null &&
            Plan.Instance(saved[2], saved, new[] { second }) == null, "同名 PPT 和不同网址不顶替缺窗");
        foreach (var url in new[] { "https://example.org/a", null })
        {
            var left = Window(1, 5, first.Path, url);
            var right = Window(2, 6, first.Path, url);
            var targets = new[] { left, right };
            var one = Window(2, 5, first.Path, url);
            var two = Window(1, 6, first.Path, url);
            var both = new[] { two, one };
            check(!Plan.Diff(new Snapshot { Items = targets.ToList() }, targets.Reverse().ToList())
                .Contains("360"), "同内容窗口换序不应报告布局变化");
            check(Plan.Instance(left, targets, both) == one && Plan.Instance(right, targets, both) == two &&
                Plan.Instance(left, targets, new[] { two }) == null, "同内容跨桌面保留其他原窗");
            left.WindowToken = right.WindowToken = null;
            check(Plan.Instance(left, targets, both) == two && Plan.Instance(right, targets, both) == one &&
                Plan.Instance(left, targets, new[] { one }) == null, "旧多窗记录保留同桌面唯一窗");
            check(Plan.Instance(right, new[] { right }, both.Where(w => w.H != two.H)) == one,
                "重试排除已用句柄");
            bool ambiguous = false;
            try { Plan.Instance(left, targets, new[] { two, Window(1, 7, first.Path, url) }); }
            catch (Exception) { ambiguous = true; }
            check(ambiguous, "同桌面多候选不猜");
            if (url == null)
            {
                bool refused = false;
                try { Plan.Instance(left, new[] { left }, new[] { one }, multipleLayouts: true); }
                catch (Exception) { refused = true; }
                check(refused, "重试仅布局窗不借用其他桌面的未知窗口");
            }
        }
    }

    static void CheckSchedule(Guid a, Guid b, Action<bool, string> check)
    {
        Item New(string kind, string path, Guid id) => new() { Type = kind, Path = path, Desktop = id };
        var list = new List<Item> {
            New("Word", "文档一", a), New("Word", "文档二", a), New("Excel", "表格", a),
            New("文件夹", "资料", a), New("文件夹", "资料", b), New("PPT", "演示", b)
        };
        {
            int tick = 0, peak = 0, completed = 0, errors = 0;
            var running = new List<Item>();
            bool conflict = false;
            IEnumerable<bool> Work(Item i)
            {
                if (running.Any(x => x.Type == i.Type)) conflict = true;
                running.Add(i);
                peak = Math.Max(peak, running.Count);
                yield return true;
                yield return true;
                if (i.Type == "Excel") throw new Exception("单项失败");
            }
            Restore.Schedule(list, default, Work, (i, error) =>
            {
                if (error != null) errors++;
                running.Remove(i);
                completed++;
            }, waiting => { if (waiting) tick++; });
            check(peak == 3 && !conflict && completed == 6 && errors == 1 && tick < 12, "三路重叠、同类互斥和单项失败");
        }
        using var stop = new System.Threading.CancellationTokenSource();
        int started = 0, cancelled = 0;
        IEnumerable<bool> Pending(Item i) { started++; yield return true; }
        Restore.Schedule(list, stop.Token, Pending, (i, error) => { if (error != null) cancelled++; }, _ => stop.Cancel());
        check(started == 3 && cancelled == list.Count, "停止后不启动新项目且保留所有待重试项");
        var tabs = new List<Item> { New("应用", "msedge", a), New("应用", "chrome", b), New("应用", "CHROME", a) };
        var order = new List<Item>();
        Restore.Schedule(tabs, default, Pending, (item, err) => order.Add(item), _ => { });
        check(order.SequenceEqual(tabs), "跨桌面同浏览器网址优先于仅布局");
        var independent = new List<Item> {
            New("文件夹", "甲", a), New("文件夹", "乙", a), New("Word", "报告", a),
            New("Excel", "数据", b), New("PPT", "汇报", b), New("应用", "Weixin", b)
        };
        int rounds = 0;
        Restore.Schedule(independent, default, Pending, (i, error) => { }, waiting => { if (waiting) rounds++; });
        check(rounds == 2, "六个独立目标分两轮等待，不同路径文件夹可同时加载");
    }

    static void CheckFolders(Guid a, Guid b, Action<bool, string> check)
    {
        Item Folder(Guid desktop, int h) => new()
        {
            Type = "文件夹", Path = @"X:\样本\资料", H = new IntPtr(h), Desktop = desktop,
            Mode = desktop == a ? "最小化" : "普通", Normal = new Rectangle(desktop == a ? 300 : 80, 30, 800, 500)
        };
        var left = Folder(a, 0);
        var right = Folder(b, 0);
        var targets = new[] { left, right };
        var one = Folder(a, 1);
        var two = Folder(b, 2);
        var other = Folder(b, 3);
        other.Path = @"X:\其他\资料";
        var both = new[] { two, one, other };
        foreach (var target in targets)
            check(Plan.FolderWindow(target, targets, new[] { other }) == null, "同名异路径不能复用");
        check(Plan.FolderWindow(left, targets, new[] { two }) == null &&
            Plan.FolderWindow(right, targets, new[] { two }) == two, "为另一桌面预留唯一窗口");
        check(Plan.FolderWindow(left, targets, both) == one && Plan.FolderWindow(right, targets, both) == two,
            "旧记录双窗重复恢复不新增");
        check(Plan.NewFolder(left, both, new HashSet<IntPtr> { two.H }) == one &&
            Plan.NewFolder(right, both, new HashSet<IntPtr> { one.H, two.H }) == null, "补开只认新句柄和完整路径");
        var used = new HashSet<IntPtr> { one.H };
        check(Plan.FolderWindow(right, new[] { right }, both.Where(x => !used.Contains(x.H))) == two &&
            Plan.FolderWindow(right, new[] { right }, new[] { one }.Where(x => !used.Contains(x.H))) == null,
            "重试不能挪用桌面一的成功窗口");
        bool refused = false;
        try { Plan.FolderWindow(right, new[] { right }, new[] { two, Folder(b, 4) }); }
        catch (Exception) { refused = true; }
        check(refused, "同布局多余候选拒绝误移");
        two.WindowToken = left.WindowToken = "原窗";
        check(Plan.FolderWindow(left, targets, both) == two && Plan.FolderWindow(right, targets, both) == one,
            "新记录原窗口优先");
    }

    static void CheckApps(Action<bool, string> check)
    {
        var note = new Item { Type = "应用", Path = "有道云笔记" };
        check(note.IsYoudao && note.CanOpen && Adapters.Arguments(note) == "" &&
            !new Item { Type = "应用", Path = @"X:\有道云笔记.exe" }.CanOpen, "有道旧标识与受限启动");
        check(Adapters.YoudaoPath(null) == null && Adapters.YoudaoPath(@"C:\Windows\explorer.exe,0") == null &&
            Adapters.YoudaoPath(@"X:\有道云笔记.exe --test") == null, "拒绝异常安装登记");
        var wx = new Item { Pid = 42, H = new IntPtr(77) };
        var icons = new[] { wx.Pid };
        check(WeChat.UniqueHidden(new[] { wx }, icons, _ => false) == wx &&
            WeChat.UniqueHidden(new[] { wx }, icons, _ => true) == null &&
            WeChat.UniqueHidden(Array.Empty<Item>(), icons, _ => false) == null, "只恢复隐藏微信主窗");
        foreach (var pids in new[] { new[] { 42, 43 }, new[] { 43 } })
        {
            bool refused = false;
            try { WeChat.UniqueHidden(new[] { wx }, pids, _ => false); } catch (Exception) { refused = true; }
            check(refused, "微信托盘歧义或进程不匹配拒绝操作");
        }
        var tray = new Rectangle(500, 0, 144, 60);
        var mirror = new WeChat.Button { Name = "微信", Index = 5, Pid = 2, Bounds = tray };
        var button = new WeChat.Button { Name = "微信", Index = 5, Pid = 2, Overflow = true,
            Bounds = new Rectangle(300, 76, 320, 240), Rect = new Rectangle(300, 156, 80, 80) };
        var entries = new List<WeChat.Button> { button, mirror };
        check(WeChat.MatchButton(entries, tray) == button && WeChat.MatchButton(entries, button.Rect) == button,
            "折叠托盘占位匹配与精确匹配");
        mirror.Index++;
        check(WeChat.MatchButton(entries, tray) == null, "占位序号不同不可双击");
        mirror.Index--;
        entries.Add(button);
        check(WeChat.MatchButton(entries, tray) == null, "拒绝多个可见托盘候选");
        for (int stage = 0; stage < 4; stage++)
        {
            var events = new List<int>();
            var delays = WeChat.RevealHidden(action => { events.Add((int)action); return true; }, () => events.Count <= stage, events.Add).ToArray();
            check(events.SequenceEqual(new[] { 2, 1, 0x203, 0x400 }.Take(stage + 1)), "微信唤起逐级回退，已显示即停止");
            check(delays.SequenceEqual(new[] { 1200, 900, 800 }.Take(stage + 1)), "微信等待期间可调度其他任务");
        }
        bool cancelled = false;
        int notices = 0;
        var fallback = WeChat.RevealHidden(_ => false, () => !cancelled, _ => { notices++; cancelled = true; }).ToArray();
        check(notices == 1 && fallback.SequenceEqual(new[] { 800 }), "微信无系统按钮时回退，取消后不再通知");
        check(!WeChat.RevealHidden(_ => throw new Exception(), () => false, _ => throw new Exception()).Any(),
            "微信已显示或已取消时不触发托盘");
    }
}
