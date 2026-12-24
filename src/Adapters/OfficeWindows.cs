using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

// 冷启动时框架先出现，文档路径和编辑视图可能晚几轮才可读。
sealed class OfficeWait
{
    readonly Item saved;
    readonly System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
    Item previous;
    readonly bool singleTarget;
    bool launched, seenDocument;
    int blockedScans;
    public bool ShouldLaunch { get; private set; }
    public bool WaitingForWord { get; private set; }
    internal const string WordPrompt = "请先在 Word 中处理“文档恢复”或其他对话框，再只重试未完成项";

    public OfficeWait(Item saved, bool singleTarget = true)
    {
        this.saved = saved;
        this.singleTarget = singleTarget;
    }

    public void Launched()
    {
        launched = true;
        elapsed.Restart();
    }

    public Item Match(IEnumerable<Item> pending, List<Item> apps, HashSet<IntPtr> used)
    {
        var available = apps.Where(x => !used.Contains(x.H) && saved.Same(x)).ToList();
        if (saved.Type == "Word" && apps.Count(saved.Same) > 1)
        {
            if (singleTarget && available.Count > 0) return WordRecovery.Anchor(saved, available);
            var original = available.SingleOrDefault(x => !string.IsNullOrEmpty(saved.WindowToken) &&
                x.WindowToken == saved.WindowToken);
            if (original != null) return original;
            throw new Exception("同一 Word 文件有多个快照位置，请先确认各扇窗口的归属后重试");
        }
        var live = Plan.Instance(saved, pending, available);
        if (live == null && apps.Any(saved.Same))
            throw new Exception("文档窗口已分配给其他条目，请先为文件另开窗口");
        return live;
    }

    public bool Confirmed(Item live, IEnumerable<Item> windows, bool responding, long? milliseconds = null)
    {
        if (live != null && !saved.Same(live)) throw new Exception("文档路径不匹配");
        bool word = saved.Type == "Word";
        bool unknown = windows.Any(x => x.Type == "未识别" && x.Path.StartsWith(saved.Type + "（", StringComparison.Ordinal) &&
            !(word && WordRecovery.Named(saved, x) && !x.WordBlocked));
        var blocked = word && live == null ? windows.FirstOrDefault(x => x.WordBlocked) : null;
        blockedScans = blocked == null ? 0 : blockedScans + 1;
        if (blockedScans >= 3)
            throw new Exception($"桌面 {blocked.Number} 的 Word 正在等待操作。请处理对话框后点击“只重试未完成项”");
        WaitingForWord = word && (live == null && unknown || live != null && !responding);
        seenDocument |= live != null;
        ShouldLaunch = !launched && !seenDocument && !unknown;
        if (live != null && responding && previous?.H == live.H && previous.Pid == live.Pid) return true;
        previous = responding ? live : null;
        if ((milliseconds ?? elapsed.ElapsedMilliseconds) < 45000) return false;
        string app = saved.Type == "PPT" ? "PowerPoint" : saved.Type;
        if (saved.Type == "Word" && (unknown || seenDocument))
            throw new Exception((unknown ? "读不到文件路径。" : "原文件窗口尚未稳定。") + WordPrompt);
        if (seenDocument)
            throw new Exception("已找到文档，但窗口尚未稳定，请等加载完成后重试");
        if (unknown)
            throw new Exception(app + " 已打开，暂时读不到文件路径，请检查弹窗或退出编辑后重试");
        if (windows.Any(x => x.Type == saved.Type))
            throw new Exception(app + " 已打开，未找到路径一致的文件，请核对文件后重试");
        throw new Exception("未检测到 " + app + " 文档窗口，请手动打开文件后重试");
    }
}

// 采集时不激活文档，不使用应用级 ActiveDocument / ActiveWorkbook。
static class OfficeWindows
{
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object obj);
    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr h, uint flag);

    static string App(string kind) => kind == "PPT" ? "PowerPoint" : kind;

    static IntPtr Handle(object window, string kind)
    {
        // PowerPoint 的 HWND 是受限成员，晚绑定可能返回 DISP_E_MEMBERNOTFOUND。
        // 优先经本机 Office 互操作接口取值，未安装接口时仍尝试普通 COM。
        string app = App(kind);
        string name = "Microsoft.Office.Interop." + app;
        string member = kind == "PPT" ? "HWND" : "Hwnd";
        try
        {
            var type = Type.GetType(name + (kind == "PPT" ? ".DocumentWindow" : ".Window") +
                ", " + name + ", Version=15.0.0.0, Culture=neutral, PublicKeyToken=71e9bce111e9429c");
            if (type != null)
                return new IntPtr((int)type.GetProperty(member).GetValue(window, null));
        }
        catch (Exception) { }
        return new IntPtr((int)((dynamic)window).Hwnd);
    }

    static string Document(object window, string kind)
    {
        dynamic win = window;
        if (kind == "Word") return (string)win.Document.FullName;
        if (kind == "Excel") return (string)win.ActiveSheet.Parent.FullName;
        return (string)win.Presentation.FullName;
    }

    internal static string Unique(IEnumerable<string> paths)
    {
        var found = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    // 幻灯片 ID 在调序后保持不变。已有 ID 找不到时禁止按旧页序跳到别的内容。
    internal static int SlideTarget(int id, int number, int count, Func<int, int> find)
    {
        int index = id > 0 ? find(id) : number;
        return index > 0 && index <= count ? index : 0;
    }

    internal static void ReadSlide(Item item, dynamic window)
    {
        try
        {
            dynamic slide = window.View.Slide;
            int id = slide.SlideID;
            int index = slide.SlideIndex;
            if (index > 0 && id > 0)
            {
                item.SlideId = id;
                item.SlideNumber = index;
            }
        }
        catch (Exception) { /* 母版、对话框等视图只记录文件。 */ }
    }

    internal static bool GoToSlide(Item saved, dynamic window)
    {
        try
        {
            dynamic slides = window.Presentation.Slides;
            int target = SlideTarget(saved.SlideId, saved.SlideNumber, (int)slides.Count,
                id => (int)slides.FindBySlideID(id).SlideIndex);
            if (target > 0 && (int)window.View.Slide.SlideIndex != target)
                window.View.GotoSlide(target);
            return target > 0 && (int)window.View.Slide.SlideIndex == target;
        }
        catch (Exception) { return false; }
    }

    static int WordPage(IntPtr h, dynamic win)
    {
        // 优先用可见光标所在页。仅滚动、光标已离屏时，按正文视口中部取物理页。
        try
        {
            dynamic selection = win.Selection;
            int x, y, width, height;
            win.GetPoint(out x, out y, out width, out height, selection.Range);
            if (Native.Bounds(h).Contains(x, y)) return (int)selection.Information[3];
        }
        catch { }
        int page = 0;
        Native.EnumChildWindows(h, (child, arg) =>
        {
            if (Native.Class(child) != "_WwG" || !Native.Visible(child)) return true;
            var r = Native.Bounds(child);
            try { page = (int)win.RangeFromPoint(r.Left + r.Width / 2, r.Top + r.Height / 2).Information[3]; }
            catch { }
            return page <= 0;
        }, IntPtr.Zero);
        return page > 0 ? page : (int)win.Selection.Information[3];
    }

    internal static void ReadPosition(Item item, dynamic win)
    {
        try
        {
            if (item.Type == "Word") item.WordPage = WordPage(item.H, win);
            else if (item.Type == "Excel") item.SheetName = (string)win.ActiveSheet.Name;
            else if (item.Type == "PPT") ReadSlide(item, win);
        }
        catch { /* 编辑中或特殊视图仍可保留文件。 */ }
    }

    internal static bool Navigate(Item saved, dynamic win)
    {
        if (saved.Type == "PPT") return GoToSlide(saved, win);
        if (saved.Type == "Word")
        {
            // wdGoToPage、wdGoToAbsolute、wdActiveEndPageNumber。先核验，避免越界落到末页。
            dynamic range = win.Document.GoTo(1, 1, saved.WordPage);
            if ((int)range.Information[3] != saved.WordPage) return false;
            int start = range.Start;
            win.Selection.SetRange(start, start);
            win.ScrollIntoView(range, true);
            return (int)win.Selection.Information[3] == saved.WordPage;
        }
        if (saved.Type == "Excel")
        {
            if ((string)win.ActiveSheet.Name == saved.SheetName) return true;
            dynamic book = win.ActiveSheet.Parent;
            dynamic sheet = book.Sheets[saved.SheetName];
            if ((int)sheet.Visible != -1 || (string)sheet.Name != saved.SheetName) return false;
            if ((int)book.Windows.Count != 1) return false;
            sheet.Activate();
            return (string)win.ActiveSheet.Name == saved.SheetName;
        }
        return false;
    }

    public static void RestorePosition(Item saved, Item live, System.Threading.CancellationToken stop = default)
    {
        if (string.IsNullOrEmpty(saved.Position) && !(saved.Type == "PPT" && saved.SlideId > 0)) return;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (Native.Valid(live))
        {
            stop.ThrowIfCancellationRequested();
            if (saved.Type == "Word" && !Native.IsWindowEnabled(live.H)) throw new Exception(OfficeWait.WordPrompt);
            bool done = false;
            try
            {
                Resolve(live.H, saved.Type, window =>
                {
                    if (!stop.IsCancellationRequested && Native.Valid(live) &&
                        string.Equals(Document(window, saved.Type), saved.Path, StringComparison.OrdinalIgnoreCase))
                        done = (saved.Type == "Word" && WordPage(live.H, window) == saved.WordPage) ||
                            Navigate(saved, window);
                });
            }
            catch (Exception) { /* 等待冷启动中的编辑视图就绪。 */ }
            if (done) return;
            if (elapsed.ElapsedMilliseconds >= 3000) break;
            if (stop.WaitHandle.WaitOne(220)) stop.ThrowIfCancellationRequested();
        }
        throw new Exception("文件已打开，未能定位" + (saved.Type == "Excel" ? "工作表「" + saved.SheetName + "」" : saved.Position ?? "原幻灯片"));
    }

    public static string Resolve(IntPtr top, string kind, Action<object> onWindow = null)
    {
        var pathsForWindow = new List<string>();
        object matched = null;
        void Add(object window)
        {
            pathsForWindow.Add(Document(window, kind));
            matched = window;
        }
        string Finish()
        {
            string path = Unique(pathsForWindow);
            if (path != null) onWindow?.Invoke(matched);
            return path;
        }
        var dispatch = new Guid("00020400-0000-0000-C000-000000000046");
        string pane = kind == "Word" ? "_WwG" : kind == "Excel" ? "EXCEL7" : "paneClassDC";
        // 先按当前进程内的子窗口找对象，多实例时不依赖全局注册的第一个 Office。
        Native.EnumChildWindows(top, (h, arg) =>
        {
            if (Native.Class(h) != pane || !Native.Visible(h)) return true;
            try
            {
                if (AccessibleObjectFromWindow(h, 0xfffffff0, ref dispatch, out var obj) == 0 && obj != null)
                    Add(obj);
            }
            catch (Exception) { /* 另查窗口集合，兼容编辑中、启动中和不同视图。 */ }
            return true;
        }, IntPtr.Zero);
        if (pathsForWindow.Count > 0) return Finish();

        dynamic app = Marshal.GetActiveObject(App(kind) + ".Application");
        dynamic windows = app.Windows;
        int count = windows.Count;
        for (int n = 1; n <= count; n++)
        {
            try
            {
                object window = windows[n];
                IntPtr h = Handle(window, kind);
                // PowerPoint 返回的是 mdiClass 子窗口，需要先找到所属顶层框架。
                if (h != IntPtr.Zero && (h == top || GetAncestor(h, 2) == top))
                    Add(window);
            }
            catch (Exception) { /* 另一扇窗口关闭或拒绝访问，继续检查本窗。 */ }
        }
        return Finish();
    }
}
