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
    internal static bool TrayButton(IntPtr owner, bool invoke = false)
    {
        if (!IsOwner(owner)) return false;
        var icon = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Window = owner };
        var iid = typeof(IAccessible).GUID;
        foreach (var root in Native.Order().Where(h => Native.Class(h) == "NotifyIconOverflowWindow" ||
                                                       Native.Class(h) == "Shell_TrayWnd"))
        {
            bool found = false;
            Native.EnumChildWindows(root, (bar, unused) =>
            {
                if (Native.Class(bar) != "ToolbarWindow32" || Native.Pid(bar) != Native.Pid(root)) return true;
                try
                {
                    if (Shell_NotifyIconGetRect(ref icon, out var box) < 0 || box.Rect.IsEmpty ||
                        !Native.Bounds(bar).Contains(box.Rect) ||
                        AccessibleObjectFromWindow(bar, 0xfffffffc, ref iid, out var buttons) != 0) return true;
                    int count = buttons.accChildCount;
                    for (int n = 1; n <= count; n++)
                    {
                        buttons.accLocation(out int x, out int y, out int width, out int height, n);
                        if (box.Rect != new System.Drawing.Rectangle(x, y, width, height)) continue;
                        string name = buttons.get_accName(n) ?? "";
                        if (!new[] { "微信", "WeChat", "Weixin" }.Any(t => name.StartsWith(t, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (!IsOwner(owner) || Shell_NotifyIconGetRect(ref icon, out var again) < 0 ||
                            again.Rect != box.Rect) return false;
                        if (invoke) buttons.accDoDefaultAction(n);
                        found = true;
                        return false;
                    }
                }
                catch (Exception) { /* 系统托盘无辅助接口时回退到注册图标通知。 */ }
                return true;
            }, IntPtr.Zero);
            if (found) return true;
        }
        return false;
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
        foreach (var delay in RevealHidden(() => TrayButton(owner, true), NeedsWake, Notify))
        {
            var timer = Stopwatch.StartNew();
            while (!stop.IsCancellationRequested && timer.ElapsedMilliseconds < delay)
                yield return true;
        }
    }

    internal static IEnumerable<int> RevealHidden(Func<bool> invoke, Func<bool> needsWake, Action<int> notify)
    {
        // 只让应用自己显示和绘制，不强显隐藏的 Qt 窗口。
        if (!needsWake()) yield break;
        if (invoke()) yield return 900;
        if (!needsWake()) yield break;
        notify(0x203);
        yield return 800;
        if (needsWake()) notify(0x400);
    }
}
