using System;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class Native
{
    public delegate bool Callback(IntPtr h, IntPtr arg);
    [StructLayout(LayoutKind.Sequential)]
    public struct Box
    {
        public int l, t, r, b;
        public Rectangle Rect => Rectangle.FromLTRB(l, t, r, b);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Placement
    {
        public int length, flags, show;
        public Point min, max;
        public Box normal;
    }

    [DllImport("user32")]
    public static extern bool SetProcessDPIAware();
    [DllImport("user32")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32")]
    static extern bool EnumWindows(Callback cb, IntPtr arg);
    [DllImport("user32")]
    public static extern bool EnumChildWindows(IntPtr h, Callback cb, IntPtr arg);
    [DllImport("user32")]
    static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")]
    static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("user32")]
    internal static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32")]
    static extern IntPtr GetWindow(IntPtr h, int flag);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetWindowLong(IntPtr h, int field);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr h, StringBuilder name, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr h, StringBuilder text, int n);

    public static string Title(IntPtr h)
    {
        var text = new StringBuilder(1024);
        GetWindowText(h, text, text.Capacity);
        return text.ToString();
    }

    public static bool WeChatMain(IntPtr h)
    {
        if (GetWindow(h, 4) != IntPtr.Zero || (GetWindowLong(h, -20) & 0x88) != 0) return false;
        string cls = Class(h);
        if (cls == "WeChatMainWndForPC")
            return true;
        // 新版微信主窗口可调整大小，通知、小程序、登录框不能充当主窗口。
        return cls.StartsWith("Qt") && cls.EndsWith("QWindowIcon") &&
            (GetWindowLong(h, -16) & 0x50000) == 0x50000 &&
            new[] { "微信", "Weixin", "WeChat" }.Contains(Title(h));
    }

    [DllImport("user32")]
    static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr region, uint flags);

    public static void RefreshWeChat(Item i)
    {
        if (Valid(i) && i.IsWeChat && Visible(i.H) && WeChatMain(i.H))
            RedrawWindow(i.H, IntPtr.Zero, IntPtr.Zero, 0x81); // 异步重绘主窗和子控件。
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr h);

    public static double Scale(IntPtr h)
    {
        try { uint dpi = GetDpiForWindow(h); return dpi == 0 ? 1 : dpi / 96.0; }
        catch (EntryPointNotFoundException) { return 1; }
    }

    public static Rectangle Bounds(IntPtr h) => GetWindowRect(h, out var box) ? box.Rect : Rectangle.Empty;
    [DllImport("user32")]
    static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32")]
    static extern bool GetWindowRect(IntPtr h, out Box b);
    [DllImport("user32")]
    static extern bool GetWindowPlacement(IntPtr h, ref Placement wp);
    [DllImport("user32")]
    static extern bool SetWindowPlacement(IntPtr h, ref Placement wp);
    [DllImport("user32")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, int flags);
    [DllImport("user32")]
    public static extern bool PrintWindow(IntPtr h, IntPtr target, uint flags);
    [DllImport("user32")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("dwmapi")]
    internal static extern int DwmGetWindowAttribute(IntPtr h, int key, out int value, int size);
    public static string Class(IntPtr h)
    {
        var s = new StringBuilder(256);
        GetClassName(h, s, 256);
        return s.ToString();
    }

    public static bool Visible(IntPtr h) => IsWindowVisible(h);
    [DllImport("user32")]
    static extern bool ShowWindowAsync(IntPtr h, int command);

    // 收到托盘后可能已没有虚拟桌面归属。仅认同一次运行中保存的原窗，不按标题猜测。
    internal static Item HiddenHarness(Item saved)
    {
        if (!saved.IsHarness || string.IsNullOrEmpty(saved.WindowToken)) return null;
        foreach (var h in Order())
        {
            if (Visible(h) || Class(h) != "Chrome_WidgetWin_1" || GetWindow(h, 4) != IntPtr.Zero ||
                (GetWindowLong(h, -20) & 0x88) != 0 || !IsWindowEnabled(h)) continue;
            var candidate = new Item { H = h, Pid = Pid(h), Type = "应用" };
            if (candidate.Pid <= 0 || !Valid(candidate)) continue;
            try
            {
                using var process = Process.GetProcessById(candidate.Pid);
                candidate.Path = process.ProcessName;
                if (!saved.Same(candidate)) continue;
                Adapters.RememberWindow(candidate, process);
                if (candidate.WindowToken == saved.WindowToken) return candidate;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException ||
                e is System.ComponentModel.Win32Exception) { /* 枚举中窗口可能退出。 */ }
        }
        return null;
    }

    internal static bool RevealHarness(Item saved, Item hidden, System.Threading.CancellationToken stop)
    {
        if (stop.IsCancellationRequested || HiddenHarness(saved)?.H != hidden.H || !Valid(hidden)) return false;
        return !stop.IsCancellationRequested && ShowWindowAsync(hidden.H, 4); // SW_SHOWNOACTIVATE
    }

    public static int Pid(IntPtr h)
    {
        GetWindowThreadProcessId(h, out var pid);
        return pid;
    }

    public static bool Valid(Item i) => i.H != IntPtr.Zero && Pid(i.H) == i.Pid && !IsHungAppWindow(i.H);
    public static List<IntPtr> Order()
    {
        var all = new List<IntPtr>();
        EnumWindows((h, a) =>
        {
            all.Add(h);
            return true;
        }, IntPtr.Zero);
        return all;
    }

    static Placement State(IntPtr h)
    {
        var p = new Placement
        {
            length = Marshal.SizeOf(typeof(Placement))
        };
        if (!GetWindowPlacement(h, ref p))
            throw new Exception("读取窗口状态失败");
        return p;
    }

    static Point Offset(Screen s) => new(s.WorkingArea.X - s.Bounds.X, s.WorkingArea.Y - s.Bounds.Y);
    public static void Read(Item i)
    {
        var p = State(i.H);
        i.Mode = p.show == 3 ? "最大化" : p.show == 2 ? "最小化" : "普通";
        if (!GetWindowRect(i.H, out var box))
            throw new Exception("没有窗口矩形");
        var rect = p.normal.Rect;
        rect.Offset(Offset(Screen.FromHandle(i.H)));
        i.Normal = i.Mode == "普通" ? box.Rect : rect;
        var display = Screen.FromHandle(i.H);
        i.Display = display.DeviceName;
        i.WorkArea = display.WorkingArea;
        i.Rect = i.Mode == "最小化" ? rect : box.Rect;
    }

    public static List<Item> Scan(Desktops d, bool readPosition = true)
    {
        var ids = d.Ids;
        var list = new List<Item>();
        int z = 0;
        int own = Process.GetCurrentProcess().Id;
        foreach (var h in Order())
        {
            int pid = Pid(h);
            if (pid == 0 || pid == own || !IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero || (GetWindowLong(h, -20) & 0x88) != 0)
                continue;
            if ((GetWindowLong(h, -16) & 0x00C00000) == 0 && Class(h) != "Chrome_WidgetWin_1")
                continue;
            if (DwmGetWindowAttribute(h, 14, out var cloak, 4) == 0 && (cloak & 1) != 0)
                continue;
            try
            {
                var desk = d.Of(h);
                int num = Array.IndexOf(ids, desk) + 1;
                if (num == 0)
                    continue;
                var item = new Item
                {
                    Desktop = desk,
                    Number = d.LocalOnly ? d.LocalNumber : num,
                    H = h,
                    Pid = pid,
                    Z = z++
                };
                Read(item);
                if (item.Rect.Width < 60 || item.Rect.Height < 40)
                    continue;
                using var process = Process.GetProcessById(pid);
                string exe = process.ProcessName;
                if (!Adapters.Resolve(item, exe, Class(h), readPosition)) continue;
                if ((Plan.Selectable(item) || item.WordRecoveryName != null) && !item.IsWeChat)
                    Adapters.RememberWindow(item, process);
                list.Add(item);
            }
            catch (Exception)
            {
                continue;
            }
        }

        return list;
    }

    public static bool Near(Rectangle a, Rectangle b) => Math.Abs(a.Left - b.Left) <= 8 && Math.Abs(a.Top - b.Top) <= 8 && Math.Abs(a.Bottom - b.Bottom) <= 8 && Math.Abs(a.Right - b.Right) <= 8;
    internal static Rectangle Target(Item saved, Rectangle area, IEnumerable<Rectangle> workAreas)
    {
        var r = Plan.Fit(saved.Normal, saved.WorkArea, area);
        // 同一布局允许窗口横跨显示器。仅当标题栏完全不可见时，就近修正越界方向。
        var title = new Rectangle(r.X, r.Y, r.Width, 24);
        if (workAreas.Any(w => w.IntersectsWith(title))) return r;
        if (r.Right <= area.Left || r.Left >= area.Right)
            r.X = Math.Max(area.Left, Math.Min(r.X, area.Right - r.Width));
        r.Y = Math.Max(area.Top, Math.Min(r.Y, area.Bottom - Math.Min(24, r.Height)));
        return r;
    }

    public static void Apply(Item live, Item saved)
    {
        if (!Valid(live))
            throw new Exception("目标窗口已变化或无响应");
        if (live.IsWeChat && (!Visible(live.H) || !WeChatMain(live.H)))
            throw new Exception("微信主窗口已收起，已取消调整");
        var p = State(live.H);
        var screens = Screen.AllScreens;
        var display = screens.FirstOrDefault(s => s.WorkingArea == saved.WorkArea)
            ?? screens.FirstOrDefault(s => s.DeviceName == saved.Display) ?? Screen.PrimaryScreen;
        var r = Target(saved, display.WorkingArea, screens.Select(s => s.WorkingArea));
        live.Expected = r;
        var delta = Offset(Screen.FromRectangle(r));
        p.normal = new Box
        {
            l = r.Left - delta.X,
            t = r.Top - delta.Y,
            r = r.Right - delta.X,
            b = r.Bottom - delta.Y
        };
        p.show = saved.Mode == "最大化" ? 3 : saved.Mode == "最小化" ? 7 : 4;
        p.flags = 0;
        if (!SetWindowPlacement(live.H, ref p))
            throw new Exception("窗口拒绝调整");
        if (saved.Mode == "普通" && !SetWindowPos(live.H, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x214))
            throw new Exception("尺寸调整失败");
    }

    public static void Stack(IntPtr behind, IntPtr front)
    {
        if (!SetWindowPos(behind, front, 0, 0, 0, 0, 0x213))
            throw new Exception("调整层序失败");
    }
}
