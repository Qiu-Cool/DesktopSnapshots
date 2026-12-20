// 桌面接口节选自 Markus Scholtes 的 VirtualDesktop 1.13，MIT 许可见随附文件。
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellServices
{
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object Query(ref Guid id, ref Guid iid);
}

[ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPublicDesktop
{
    bool Current(IntPtr h);
    Guid DesktopOf(IntPtr h);
}

[ComImport, Guid("536D3495-B208-4CC9-AE26-DE8111275BF8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktop
{
    bool Visible(IntPtr view);
    Guid Id();
}

[ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IArray
{
    void Count(out int n);
    void At(int i, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object o);
}

[ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IViews
{
    void All(out IntPtr a);
    void Order(out IntPtr a);
    void ById(string id, out IntPtr a);
    void FromWindow(IntPtr h, out IntPtr view);
}

[ComImport, Guid("B2F925B9-5A0F-4D2E-9F4D-2B1507593C10"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager
{
    int Count(IntPtr mon);
    void Move(IntPtr view, IDesktop d);
    bool CanMove(IntPtr view);
    IDesktop Current(IntPtr mon);
    IArray AllCurrent();
    void List(IntPtr mon, out IArray array);
    [PreserveSig]
    int Adjacent(IDesktop source, int direction, out IDesktop next);
    void Switch(IntPtr mon, IDesktop target);
}

sealed class Desktops
{
    readonly IPublicDesktop pub = (IPublicDesktop)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")));
    readonly IManager manager;
    readonly IViews views;
    readonly List<IDesktop> list = new();
    public Guid[] Ids => list.Select(x => x.Id()).ToArray();
    public Guid Active => manager.Current(IntPtr.Zero).Id();

    public static bool Supported()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return (string)key?.GetValue("CurrentBuild") == "22621" && Convert.ToInt32(key.GetValue("UBR")) == 1702;
    }

    public Desktops()
    {
        if (!Supported())
            throw new NotSupportedException("系统版本有变化，需重新验证桌面接口。已停用采集和移动。");
        var shell = (IShellServices)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
        T Get<T>(Guid id)
        {
            var iid = typeof(T).GUID;
            return (T)shell.Query(ref id, ref iid);
        }

        manager = Get<IManager>(new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"));
        views = Get<IViews>(typeof(IViews).GUID);
        manager.List(IntPtr.Zero, out var array);
        array.Count(out var n);
        var guid = typeof(IDesktop).GUID;
        for (int i = 0; i < n; i++)
        {
            array.At(i, ref guid, out var d);
            list.Add((IDesktop)d);
        }

        if (n == 0 || Ids.Distinct().Count() != n || !Ids.Contains(Active))
            throw new Exception("桌面清单不完整。");
    }

    public void SwitchTo(Guid target)
    {
        var desktop = list.Single(x => x.Id() == target);
        manager.Switch(IntPtr.Zero, desktop);
        for (int n = 0; n < 40 && Active != target; n++)
            System.Threading.Thread.Sleep(50);
        if (Active != target) throw new Exception("未能切到目标桌面");
        System.Threading.Thread.Sleep(350);
    }

    public Guid Of(IntPtr h) => pub.DesktopOf(h);
    public void Place(IntPtr h, Guid target)
    {
        var d = list.FirstOrDefault(x => x.Id() == target) ?? throw new Exception("桌面已不存在");
        if (Of(h) == target)
            return;
        views.FromWindow(h, out var v);
        if (v == IntPtr.Zero)
            throw new Exception("无法获取窗口");
        try
        {
            if (!manager.CanMove(v))
                throw new Exception("窗口不允许跨桌面移动");
            manager.Move(v, d);
        }
        finally
        {
            Marshal.Release(v);
        }

        if (Of(h) != target)
            throw new Exception("桌面归属校验失败");
    }
}

// 仅由用户明确选择的逐桌面模式启用。用户自行切走后不再接管。
sealed class DesktopVisit : IDisposable
{
    readonly Func<Guid> active;
    readonly Action<Guid> move;
    readonly Guid origin;
    Guid expected;
    bool interrupted;

    public DesktopVisit(Func<Guid> active, Action<Guid> move)
    {
        this.active = active;
        this.move = move;
        expected = origin = active();
    }

    public void Check()
    {
        if (interrupted || active() != expected)
        {
            interrupted = true;
            throw new Exception("桌面已切换，已停止自动切换");
        }
    }

    public void Enter(Guid target)
    {
        Check();
        if (expected == target) return;
        expected = target;
        move(target);
        Check();
    }

    public void Dispose()
    {
        if (!interrupted && expected != origin && active() == expected)
            move(origin);
    }
}
