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
        var snapshot = new Snapshot { Name = "隔离验证" };
        var desktop = Guid.NewGuid();
        foreach (var kind in new[] { "Word", "Excel" })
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
        if (restored.Items.Count != 2 || snapshot.Items.Any(i => Plan.Match(i, restored.Items) == null))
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
        return "通过　隔离 Word 第 3 页、Excel 核对 明细，完整路径、加密回读、切回首页和首表后恢复并核验，缺页和缺表未误跳";
    }
}
