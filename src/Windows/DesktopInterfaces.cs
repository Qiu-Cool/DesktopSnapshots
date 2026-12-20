// 接口节选自 Markus Scholtes 的 VirtualDesktop 1.13、1.16 和 1.21，MIT 许可见随附文件。
// 22000 和早期 22621 的管理器标识相同，但后者在 List 前多一个方法，不能交换调用。
using System;
using System.Runtime.InteropServices;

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

[ComImport, Guid("2C08ADF0-A386-4B35-9250-0FE183476FCC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IViews1607
{
    void All(out IntPtr a);
    void Order(out IntPtr a);
    void ById(string id, out IntPtr a);
    void FromWindow(IntPtr h, out IntPtr view);
}

[ComImport, Guid("FF72FFDD-BE7E-43FC-9C03-AD81681E88E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktop10
{
    bool Visible(IntPtr view);
    Guid Id();
}

[ComImport, Guid("F31574D6-B682-4CDC-BD56-1827860ABEC6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager10
{
    int Count();
    void Move(IntPtr view, IDesktop10 d);
    bool CanMove(IntPtr view);
    IDesktop10 Current();
    void List(out IArray array);
    [PreserveSig]
    int Adjacent(IDesktop10 source, int direction, out IDesktop10 next);
    void Switch(IDesktop10 target);
    IDesktop10 Create();
}

[ComImport, Guid("536D3495-B208-4CC9-AE26-DE8111275BF8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktopEarly
{
    bool Visible(IntPtr view);
    Guid Id();
}

[ComImport, Guid("B2F925B9-5A0F-4D2E-9F4D-2B1507593C10"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager21
{
    int Count(IntPtr mon);
    void Move(IntPtr view, IDesktopEarly d);
    bool CanMove(IntPtr view);
    IDesktopEarly Current(IntPtr mon);
    void List(IntPtr mon, out IArray array);
    [PreserveSig]
    int Adjacent(IDesktopEarly source, int direction, out IDesktopEarly next);
    void Switch(IntPtr mon, IDesktopEarly target);
    IDesktopEarly Create(IntPtr mon);
}

[ComImport, Guid("B2F925B9-5A0F-4D2E-9F4D-2B1507593C10"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager22
{
    int Count(IntPtr mon);
    void Move(IntPtr view, IDesktopEarly d);
    bool CanMove(IntPtr view);
    IDesktopEarly Current(IntPtr mon);
    IArray AllCurrent();
    void List(IntPtr mon, out IArray array);
    [PreserveSig]
    int Adjacent(IDesktopEarly source, int direction, out IDesktopEarly next);
    void Switch(IntPtr mon, IDesktopEarly target);
    IDesktopEarly Create(IntPtr mon);
}

[ComImport, Guid("3F07F4BE-B107-441A-AF0F-39D82529072C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDesktopModern
{
    bool Visible(IntPtr view);
    Guid Id();
}

[ComImport, Guid("A3175F2D-239C-4BD2-8AA0-EEBA8B0B138E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager23
{
    int Count();
    void Move(IntPtr view, IDesktopModern d);
    bool CanMove(IntPtr view);
    IDesktopModern Current();
    void List(out IArray array);
    [PreserveSig]
    int Adjacent(IDesktopModern source, int direction, out IDesktopModern next);
    void Switch(IDesktopModern target);
    IDesktopModern Create();
}

[ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManagerModern
{
    int Count();
    void Move(IntPtr view, IDesktopModern d);
    bool CanMove(IntPtr view);
    IDesktopModern Current();
    void List(out IArray array);
    [PreserveSig]
    int Adjacent(IDesktopModern source, int direction, out IDesktopModern next);
    void Switch(IDesktopModern target);
    IDesktopModern Create();
}

// 24H2 起共用标识的管理器在创建前多了一个方法。
[ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IManager24
{
    int Count();
    void Move(IntPtr view, IDesktopModern d);
    bool CanMove(IntPtr view);
    IDesktopModern Current();
    void List(out IArray array);
    [PreserveSig]
    int Adjacent(IDesktopModern source, int direction, out IDesktopModern next);
    void Switch(IDesktopModern target);
    void SwitchAndMoveForeground(IDesktopModern target);
    IDesktopModern Create();
}
