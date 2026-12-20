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
        Guid current = a;
        var visits = new List<Guid>();
        DesktopVisit Begin() => new(() => current, id => { current = id; visits.Add(id); });
        using (var session = Begin())
        {
            session.Enter(b);
            session.Enter(b);
            check(current == b, "启动前确认已切换");
        }
        check(visits.SequenceEqual(new[] { b, a }), "同桌面只切一次并返回");
        bool skipped = false;
        using (var session = Begin())
        {
            session.Enter(b);
            current = Guid.NewGuid();
            try { session.Enter(a); }
            catch { skipped = true; }
        }
        check(skipped && visits.Count == 3 && current != a, "中途切走不夺回");
        using (var blocked = new DesktopVisit(() => current, id => { }))
        {
            bool failed = false;
            try { blocked.Enter(b); } catch { failed = true; }
            check(failed, "切换未完成禁止启动");
        }

        var ppt = new Item { Type = "PPT", Path = @"D:\样本.pptx", Number = 1, Desktop = a, Normal = new Rectangle(0, 0, 800, 600) };
        var view = new View();
        var w = new { View = view, Presentation = new { Slides = new Slides() } };
        OfficeWindows.ReadSlide(ppt, w);
        Previews.Remember(ppt, image);
        var store = new Store(Path.Combine(dir, "定位"));
        store.Save(new Snapshot { Name = "定位测试", Items = new List<Item> { ppt } });
        var copy = store.List().Single().Items.Single();
        check(copy.SlideId == 567 && copy.SlideNumber == 23 && copy.Thumbnail == ppt.Thumbnail, "页信息与单图加密读写");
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
        var cockpit = new Item { Type = "应用", Path = "cockpit-tools" };
        check(cockpit.CanOpen && Path.GetFileName(Adapters.Installed(cockpit)) == "cockpit-tools.exe", "固定入口");
        CheckFolders(a, b, check);
        CheckApps(check);
        CheckSchedule(a, b, check);
        var missing = new Item { Type = "Excel", SheetName = "隐藏" };
        var sheets = new Dictionary<string, object> { ["隐藏"] = new { Visible = 0, Name = "隐藏" } };
        var excel = new { ActiveSheet = new { Name = "当前", Parent = new { Sheets = sheets } } };
        check(!OfficeWindows.Navigate(missing, excel), "隐藏工作表不强行显示");
        check(new Item { Type = "Word" }.Position == null && new Item { Type = "Excel" }.Position == null,
            "旧记录不定位页表");
    }

    static void CheckSchedule(Guid a, Guid b, Action<bool, string> check)
    {
        Item New(string kind, string path, Guid id) => new() { Type = kind, Path = path, Desktop = id };
        var list = new List<Item> {
            New("Word", "文档一", a), New("Word", "文档二", a), New("Excel", "表格", a),
            New("文件夹", "资料", a), New("文件夹", "资料", b), New("PPT", "演示", b)
        };
        foreach (bool onTarget in new[] { false, true })
        {
            int tick = 0, peak = 0, completed = 0, errors = 0;
            var running = new List<Item>();
            bool conflict = false;
            IEnumerable<bool> Work(Item i)
            {
                if (running.Any(x => x.Type == i.Type || (onTarget && x.Desktop != i.Desktop))) conflict = true;
                running.Add(i);
                peak = Math.Max(peak, running.Count);
                yield return true;
                yield return true;
                if (i.Type == "Excel") throw new Exception("单项失败");
            }
            Restore.Schedule(list, onTarget, default, Work, (i, error) =>
            {
                if (error != null) errors++;
                running.Remove(i);
                completed++;
            }, waiting => { if (waiting) tick++; });
            check(peak == 3 && !conflict && completed == 6 && errors == 1 && tick < 12, "三路重叠、同类互斥、指定桌面隔离和单项失败");
        }
        using var stop = new System.Threading.CancellationTokenSource();
        int started = 0, cancelled = 0;
        IEnumerable<bool> Pending(Item i) { started++; yield return true; }
        Restore.Schedule(list, false, stop.Token, Pending, (i, error) => { if (error != null) cancelled++; }, _ => stop.Cancel());
        check(started == 3 && cancelled == list.Count, "停止后不启动新项目且保留所有待重试项");
        var tabs = new List<Item> { New("应用", "msedge", a), New("应用", "chrome", b), New("应用", "CHROME", a) };
        var order = new List<Item>();
        Restore.Schedule(tabs, true, default, Pending, (item, err) => order.Add(item), _ => { });
        check(order.SequenceEqual(tabs), "跨桌面同浏览器网址优先于仅布局");
        var independent = new List<Item> {
            New("文件夹", "甲", a), New("文件夹", "乙", a), New("Word", "报告", a),
            New("Excel", "数据", b), New("PPT", "汇报", b), New("应用", "Weixin", b)
        };
        int rounds = 0;
        Restore.Schedule(independent, false, default, Pending, (i, error) => { }, waiting => { if (waiting) rounds++; });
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
        check(note.IsYoudao && note.CanOpen && Adapters.StartArguments(note) == "" &&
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
        for (int stage = 0; stage < 3; stage++)
        {
            var events = new List<int>();
            var delays = WeChat.RevealHidden(() => { events.Add(1); return true; }, () => events.Count <= stage, events.Add).ToArray();
            check(events.SequenceEqual(new[] { 1, 0x203, 0x400 }.Take(stage + 1)), "微信唤起逐级回退，已显示即停止");
            check(delays.SequenceEqual(new[] { 900, 800 }.Take(stage + 1)), "微信等待期间可调度其他任务");
        }
        bool cancelled = false;
        int notices = 0;
        var fallback = WeChat.RevealHidden(() => false, () => !cancelled, _ => { notices++; cancelled = true; }).ToArray();
        check(notices == 1 && fallback.SequenceEqual(new[] { 800 }), "微信无系统按钮时回退，取消后不再通知");
        check(!WeChat.RevealHidden(() => throw new Exception(), () => false, _ => throw new Exception()).Any(),
            "微信已显示或已取消时不触发托盘");
    }
}
