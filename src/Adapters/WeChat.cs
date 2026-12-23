using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Accessibility;
using System.Runtime.InteropServices;
using System.Threading;

static class WeChat
{
    [StructLayout(LayoutKind.Sequential)]
    struct IconId
    {
        public int Size;
        public IntPtr Window;
        public uint Id;
        public Guid Guid;
    }

    [DllImport("shell32")]
    static extern int Shell_NotifyIconGetRect(ref IconId icon, out Native.Box rect);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32")]
    static extern bool ScreenToClient(IntPtr h, ref System.Drawing.Point point);

    static readonly string[] Names = { "Weixin", "WeChat" };

    public static bool Running()
    {
        using var self = Process.GetCurrentProcess();
        foreach (var name in Names)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                    if (process.SessionId == self.SessionId) return true;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        return false;
    }

    internal static IEnumerable<bool> OpenOrWake(Func<bool> running, Func<string> installed, Func<IEnumerable<bool>> wake, Action<string> start)
    {
        if (running()) return wake();
        string path = installed();
        // 扫描安装目录期间可能已由其他入口启动。
        if (running()) return wake();
        start(path);
        return Array.Empty<bool>();
    }

    static bool IsWeChat(IntPtr h)
    {
        try
        {
            using var process = Process.GetProcessById(Native.Pid(h));
            return Names.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static Item[] Mains() => Native.Order()
        .Where(h => Native.WeChatMain(h) && IsWeChat(h))
        .Select(h => new Item { H = h, Pid = Native.Pid(h), Type = "应用", Path = "Weixin" }).ToArray();

    public static string Failure() => Mains().Any(x => !Native.Visible(x.H))
        ? "微信主窗口仍在后台，请从托盘打开后重试"
        : Running() ? "未识别到微信主窗口，请检查登录或弹窗后重试" : "微信未启动，请检查安装后重试";

    static bool IsOwner(IntPtr h)
    {
        string cls = Native.Class(h);
        if (!cls.StartsWith("Qt", StringComparison.Ordinal) ||
            !cls.EndsWith("TrayIconMessageWindowClass", StringComparison.Ordinal)) return false;
        if (!IsWeChat(h)) return false;
        var icon = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Window = h };
        return Shell_NotifyIconGetRect(ref icon, out _) >= 0;
    }

    public static IntPtr[] Owners(int pid = 0) => Native.Order()
        .Where(h => (pid == 0 || pid == Native.Pid(h)) && IsOwner(h)).ToArray();

    internal static Item UniqueHidden(Item[] mains, int[] trayPids, Func<IntPtr, bool> visible)
    {
        if (trayPids.Length > 1 || mains.Length > 1 ||
            (trayPids.Length == 1 && mains.Length == 1 && mains[0].Pid != trayPids[0]))
            throw new Exception("微信主窗口或托盘不唯一，请先显示目标主窗口");
        return mains.Length == 1 && !visible(mains[0].H) ? mains[0] : null;
    }

    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible obj);

    // 直接使用系统托盘的按钮，兼容微信自定义的 WxTrayIconMessageWindowClass。
    // 收纳区未展开也能查找，不打开面板、不移动鼠标。
    internal enum TrayAction { Probe, Invoke, DoubleClick }
    internal sealed class Button
    {
        public IntPtr Bar;
        public int Pid, Index;
        public string Name;
        public System.Drawing.Rectangle Bounds, Rect;
        public bool Overflow;
        public IAccessible Buttons;
    }

    internal static Button MatchButton(List<Button> entries, System.Drawing.Rectangle icon)
    {
        // 折叠后系统可能返回整个主托盘的范围，主栏仍保留同序号、零尺寸的占位项。
        var visible = entries.Where(b => b.Rect.Width > 0 && b.Rect.Height > 0 && b.Bounds.Contains(b.Rect)).ToList();
        if (visible.Count != 1) return null;
        var button = visible[0];
        if (icon == button.Rect) return button;
        if (!button.Overflow) return null;
        return entries.Count(b => !b.Overflow && b.Bounds == icon && b.Pid == button.Pid &&
            b.Index == button.Index && b.Name == button.Name && b.Rect.IsEmpty) == 1 ? button : null;
    }

    static Button FindButton(IntPtr owner)
    {
        var icon = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Window = owner };
        if (Shell_NotifyIconGetRect(ref icon, out var box) < 0 || box.Rect.IsEmpty) return null;
        var entries = new List<Button>();
        var iid = typeof(IAccessible).GUID;
        foreach (var root in Native.Order().Where(h => Native.Class(h) == "NotifyIconOverflowWindow" ||
                                                       Native.Class(h) == "Shell_TrayWnd"))
        {
            bool overflow = Native.Class(root) == "NotifyIconOverflowWindow";
            int pid = Native.Pid(root);
            Native.EnumChildWindows(root, (bar, unused) =>
            {
                if (Native.Class(bar) != "ToolbarWindow32" || Native.Pid(bar) != pid) return true;
                try
                {
                    if (AccessibleObjectFromWindow(bar, 0xfffffffc, ref iid, out var buttons) != 0) return true;
                    int count = buttons.accChildCount;
                    for (int n = 1; n <= count; n++)
                    {
                        string name = buttons.get_accName(n) ?? "";
                        if (!new[] { "微信", "WeChat", "Weixin" }.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                        buttons.accLocation(out int x, out int y, out int width, out int height, n);
                        entries.Add(new Button { Bar = bar, Index = n, Name = name, Pid = pid,
                            Bounds = Native.Bounds(bar), Rect = new System.Drawing.Rectangle(x, y, width, height),
                            Overflow = overflow, Buttons = buttons });
                    }
                }
                catch (Exception) { /* 无辅助接口时仍可走注册图标通知。 */ }
                return true;
            }, IntPtr.Zero);
        }
        var match = MatchButton(entries, box.Rect);
        if (match == null || Shell_NotifyIconGetRect(ref icon, out var again) < 0 || again.Rect != box.Rect) return null;
        return match;
    }

    internal static bool TrayButton(IntPtr owner, TrayAction action = TrayAction.Probe, Func<bool> ready = null)
    {
        if (!IsOwner(owner)) return false;
        try
        {
            var b = FindButton(owner);
            if (b == null || (ready != null && !ready())) return false;
            var center = new System.Drawing.Point(b.Rect.X + b.Rect.Width / 2, b.Rect.Y + b.Rect.Height / 2);
            if (Native.Pid(b.Bar) != b.Pid || Native.Bounds(b.Bar) != b.Bounds ||
                !(b.Buttons.accHitTest(center.X, center.Y) is int hit) || hit != b.Index ||
                b.Buttons.get_accName(hit) != b.Name || !ScreenToClient(b.Bar, ref center) || !IsOwner(owner))
                return false;
            if (action == TrayAction.DoubleClick)
            {
                // 由系统工具栏按实际注册消息分发双击，不展开收纳区、不移动鼠标。
                var point = new IntPtr((center.X & 65535) | (center.Y << 16));
                return PostMessage(b.Bar, 0x203, new IntPtr(1), point) &&
                       PostMessage(b.Bar, 0x202, IntPtr.Zero, point);
            }
            if (action == TrayAction.Invoke) b.Buttons.accDoDefaultAction(hit);
            return true;
        }
        catch (Exception) { return false; }
    }

    public static IEnumerable<bool> Reveal(CancellationToken stop, Item blank = null)
    {
        var mains = Mains();
        var owners = Owners();
        var hidden = UniqueHidden(mains, owners.Select(Native.Pid).ToArray(), Native.Visible);
        var target = blank ?? hidden;
        if (stop.IsCancellationRequested || owners.Length == 0 || (target == null && mains.Length != 0)) yield break;
        var owner = owners.Single();
        int pid = Native.Pid(owner);
        bool NeedsWake()
        {
            if (stop.IsCancellationRequested || !IsOwner(owner) || Native.Pid(owner) != pid ||
                !Owners().SequenceEqual(new[] { owner })) return false;
            var now = Mains();
            if (target == null) return now.Length == 0;
            if (target.Pid != pid || !Native.Valid(target) || now.Length != 1 || now[0].H != target.H) return false;
            if (!Native.Visible(target.H)) return true;
            if (blank == null) return false;
            Native.Read(target);
            return target.Mode != "最小化" && Previews.WeChatBlank(target) == true;
        }

        void Notify(int notification)
        {
            var icon = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Window = owner };
            if (stop.IsCancellationRequested || Shell_NotifyIconGetRect(ref icon, out var box) < 0) return;
            int point = ((box.l + box.r) / 2 & 65535) | ((box.t + box.b) / 2 << 16);
            if (!PostMessage(owner, 0x8065, new IntPtr(point), new IntPtr(notification)))
                throw new Exception("微信拒绝托盘唤起，已保留现有进程");
        }
        foreach (var delay in RevealHidden(action => TrayButton(owner, action, NeedsWake), NeedsWake, Notify))
        {
            var timer = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested && timer.ElapsedMilliseconds < delay)
                yield return true;
        }
    }

    internal static IEnumerable<int> RevealHidden(Func<TrayAction, bool> invoke, Func<bool> needsWake, Action<int> notify)
    {
        // 只让应用自己显示和绘制，不强显隐藏的 Qt 窗口。
        if (!needsWake()) yield break;
        if (invoke(TrayAction.DoubleClick)) yield return 1200;
        if (!needsWake()) yield break;
        if (invoke(TrayAction.Invoke)) yield return 900;
        if (!needsWake()) yield break;
        notify(0x203);
        yield return 800;
        if (needsWake()) notify(0x400);
    }
}
