using System;
using System.IO;
using System.Linq;
using System.Threading;

static class OfficeCheck
{
    // 只接受隔离脚本传入的临时目录及新进程。日志不包含文档名、窗口标题或路径。
    public static string Run(string root)
    {
        string test = Environment.GetEnvironmentVariable("SNAP_OFFICE_TEST");
        if (!Guid.TryParseExact(test, "N", out _)) throw new Exception("缺少隔离测试编号");
        string folder = Path.Combine(root, test);
        if (int.TryParse(Environment.GetEnvironmentVariable("SNAP_PPT"), out int ppt))
            return Presentations(folder, ppt);
        var snapshot = new Snapshot { Name = "隔离验证" };
        var desktop = Guid.NewGuid();
        var kinds = Environment.GetEnvironmentVariable("SNAP_EXCEL_ONLY") == "1"
            ? new[] { "Excel" } : new[] { "Word", "Excel" };
        foreach (var kind in kinds)
        {
            int pid = int.Parse(Environment.GetEnvironmentVariable("SNAP_" + kind));
            string file = Path.Combine(folder, kind + (kind == "Word" ? ".docx" : ".xlsx"));
            bool found = false;
            for (int n = 0; n < 32 && !found; n++)
            {
                Thread.Sleep(400);
                foreach (var h in Native.Order().Where(h => Native.Pid(h) == pid &&
                    Native.Class(h) == (kind == "Word" ? "OpusApp" : "XLMAIN")))
                {
                    var i = new Item { H = h, Pid = pid, Desktop = desktop, Number = 1 };
                    if (!Adapters.Resolve(i, kind == "Word" ? "winword" : "excel", Native.Class(h)) ||
                        !Plan.Selectable(i) || i.Type != kind || !file.Equals(i.Path, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Native.Read(i);
                    var target = new Item { Type = kind, Path = file, WordPage = 3, SheetName = "核对 明细" };
                    OfficeWindows.RestorePosition(target, i);
                    OfficeWindows.Resolve(h, kind, w => OfficeWindows.ReadPosition(i, w));
                    if (i.Position != target.Position) throw new Exception(kind + " 采集位置错误 " + i.Position);
                    snapshot.Items.Add(i);
                    found = true;
                    break;
                }
            }
            if (!found) throw new Exception(kind + " 隔离文件未能关联");
        }
        var store = new Store(Path.Combine(folder, "验证快照"));
        store.Save(snapshot);
        var restored = store.List().Single();
        if (restored.Items.Count != kinds.Length || snapshot.Items.Any(i => Plan.Match(i, restored.Items) == null))
            throw new Exception("隔离快照回读失败");
        foreach (var i in snapshot.Items)
        {
            var saved = Plan.Match(i, restored.Items);
            OfficeWindows.RestorePosition(new Item { Type = i.Type, Path = i.Path, WordPage = 1, SheetName = "Sheet" }, i);
            OfficeWindows.Resolve(i.H, i.Type, w => OfficeWindows.ReadPosition(i, w));
            if (i.Position == saved.Position) throw new Exception(i.Type + " 未切回初始位置");
            OfficeWindows.RestorePosition(saved, i);
            OfficeWindows.Resolve(i.H, i.Type, w => OfficeWindows.ReadPosition(i, w));
            if (i.Position != saved.Position) throw new Exception(i.Type + " 恢复位置错误");
            var absent = new Item { Type = i.Type, Path = i.Path, WordPage = 99, SheetName = "已删除" };
            bool refused = false;
            try { OfficeWindows.RestorePosition(absent, i); }
            catch (Exception) { refused = true; }
            OfficeWindows.Resolve(i.H, i.Type, w => OfficeWindows.ReadPosition(i, w));
            if (!refused || i.Position != saved.Position) throw new Exception(i.Type + " 缺页或缺表误跳");
        }
        if (kinds.Length == 1) return "通过　隔离 Excel 完整路径、工作表、回读、恢复及缺表保护";
        return "通过　隔离 Word 第 3 页、Excel 核对 明细，完整路径、回读、切回首页和首表后恢复并核验，缺页和缺表未误跳";
    }

    static string Presentations(string folder, int pid)
    {
        var paths = new[] { "甲", "乙" }.Select(n => Path.Combine(folder, n, "汇报.pptx")).ToArray();
        var desks = new[] { Guid.NewGuid(), Guid.NewGuid() };
        Item[] Scan() => Native.Order().Where(h => Native.Pid(h) == pid && Native.Class(h) == "PPTFrameClass")
            .Select(h =>
            {
                var i = new Item { H = h, Pid = pid };
                Adapters.Resolve(i, "powerpnt", Native.Class(h));
                int index = Array.FindIndex(paths, p => p.Equals(i.Path, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || i.Type != "PPT" || i.SlideId <= 0) return null;
                Native.Read(i);
                i.Desktop = desks[index];
                i.Number = index + 1;
                return i;
            }).Where(i => i != null).OrderBy(i => i.Number).ToArray();
        var live = Scan();
        for (int n = 0; n < 34 && live.Length < 2; n++)
        {
            Thread.Sleep(400);
            live = Scan();
        }
        if (live.Length != 2 || live[0].Same(live[1]))
            throw new Exception("同名双 PPT 未能分辨，取得有效文件数 " + live.Length +
                "，框架数 " + Native.Order().Count(h => Native.Pid(h) == pid && Native.Class(h) == "PPTFrameClass"));
        void Go(Item window, int page) => OfficeWindows.RestorePosition(
            new Item { Type = "PPT", Path = window.Path, SlideNumber = page }, window);
        foreach (var window in live) Go(window, window.Number + 1);
        var store = new Store(Path.Combine(folder, "验证快照"));
        store.Save(new Snapshot { Name = "双演示文稿", Items = Scan().ToList() });
        var saved = store.List().Single().Items;
        if (!saved.Select(i => i.SlideNumber).SequenceEqual(new[] { 2, 3 })) throw new Exception("初始页不符");
        foreach (var window in live) Go(window, 1);
        live = Scan();
        if (!live.Select(i => i.SlideNumber).SequenceEqual(new[] { 1, 1 })) throw new Exception("未能切回首页");
        (live[0].Desktop, live[1].Desktop) = (live[1].Desktop, live[0].Desktop);
        foreach (var item in saved)
        {
            var match = Plan.Instance(item, saved, live.Reverse());
            if (match == null || match.Desktop == item.Desktop || !item.Same(match))
                throw new Exception("同名 PPT 串窗");
            OfficeWindows.RestorePosition(item, match);
        }
        var final = Scan();
        if (!final.Select(i => i.SlideNumber).SequenceEqual(new[] { 2, 3 }) ||
            !final.Select(i => i.SlideId).SequenceEqual(saved.Select(i => i.SlideId)))
            throw new Exception("恢复后页码或幻灯片标识不符");
        return "通过　隔离 PowerPoint 同进程双窗口，不同目录同名文件，回读、切回首页、交换模拟桌面及逆序匹配，分别恢复第 2、3 页，幻灯片标识核对一致";
    }
}
