using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

sealed class Desktops
{
    readonly IPublicDesktop pub = (IPublicDesktop)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")));
    delegate void ViewOf(IntPtr h, out IntPtr view);
    readonly ViewOf viewOf;
    static readonly Guid PinnedApp = new Guid("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC");
    static readonly Guid PinnedWindow = new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC");
    internal static bool Ordinary(Guid id) => id != Guid.Empty && id != PinnedApp && id != PinnedWindow;
    readonly Func<Guid> create;
    readonly Func<Guid> active;
    readonly Action<IntPtr, Guid> move;
    public Guid[] Ids { get; }
    public Guid Active => active();
    public int LocalNumber { get; } = 1;
    public bool LocalOnly => move == null;
    public string Mode { get; }
    internal enum Family { V10, V21, V22, V23, VModern, V24 }

    static int Build()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return int.TryParse(key?.GetValue("CurrentBuild") as string, out int b) ? b : 0;
    }

    public static bool Supported() => Build() >= 10240 && Environment.Is64BitProcess;

    // 每个候选都必须由系统明确返回对应的接口。共享标识的旧版只在已知构建分支启用。
    internal static Family[] Candidates(int build) => build switch
    {
        >= 10240 and < 22000 => new[] { Family.V10 },
        22000 => new[] { Family.V21 },
        22621 => new[] { Family.VModern, Family.V23, Family.V22 },
        22631 => new[] { Family.VModern, Family.V23 },
        26100 or 26200 => new[] { Family.V24 },
        >= 22000 => new[] { Family.VModern },
        _ => Array.Empty<Family>()
    };

    internal static bool Valid(Guid[] ids, int count, Guid current) =>
        count > 0 && ids.Length == count && ids.All(Ordinary) &&
        ids.Distinct().Count() == count && ids.Contains(current);

    sealed class Access
    {
        public Guid[] Ids;
        public Func<Guid> Active, Create;
        public Action<IntPtr, Guid> Move;
    }

    static Access Bind<T>(IArray a, int count, Func<T, Guid> id, Func<Guid> current,
        Func<IntPtr, bool> allowed, Action<IntPtr, T> place, Func<T> add)
    {
        a.Count(out var n);
        if (n < 1 || n != count) throw new InvalidOperationException("桌面数量已变化");
        var ids = new Guid[n];
        var desktops = new T[n];
        var iid = typeof(T).GUID;
        for (int i = 0; i < n; i++)
        {
            a.At(i, ref iid, out var obj);
            desktops[i] = (T)obj;
            ids[i] = id(desktops[i]);
        }
        if (!Valid(ids, count, current())) throw new InvalidOperationException("桌面清单不完整");
        T Target(Guid target)
        {
            int index = Array.IndexOf(ids, target);
            if (index < 0) throw new Exception("桌面已不存在");
            return desktops[index];
        }
        return new Access
        {
            Ids = ids, Active = current, Create = () => id(add()),
            Move = (v, target) =>
            {
                if (!allowed(v)) throw new Exception("窗口不允许跨桌面移动");
                place(v, Target(target));
            }
        };
    }

    static Access Open(Family family, IShellServices shell, out ViewOf viewOf)
    {
        T Get<T>(Guid id)
        {
            var iid = typeof(T).GUID;
            return (T)(shell.Query(ref id, ref iid) ?? throw new InvalidOperationException("桌面接口不可用"));
        }
        try { viewOf = Get<IViews>(typeof(IViews).GUID).FromWindow; }
        catch (Exception ex) when (family == Family.V10 && ex.HResult == unchecked((int)0x80004002))
        {
            viewOf = Get<IViews1607>(typeof(IViews1607).GUID).FromWindow;
        }
        var service = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        switch (family)
        {
            case Family.V10:
            {
                var m = Get<IManager10>(service);
                m.List(out var a);
                return Bind<IDesktop10>(a, m.Count(), x => x.Id(), () => m.Current().Id(),
                    m.CanMove, m.Move, m.Create);
            }
            case Family.V21:
            {
                var m = Get<IManager21>(service);
                m.List(IntPtr.Zero, out var a);
                return Bind<IDesktopEarly>(a, m.Count(IntPtr.Zero), x => x.Id(), () => m.Current(IntPtr.Zero).Id(),
                    m.CanMove, m.Move, () => m.Create(IntPtr.Zero));
            }
            case Family.V22:
            {
                var m = Get<IManager22>(service);
                m.List(IntPtr.Zero, out var a);
                return Bind<IDesktopEarly>(a, m.Count(IntPtr.Zero), x => x.Id(), () => m.Current(IntPtr.Zero).Id(),
                    m.CanMove, m.Move, () => m.Create(IntPtr.Zero));
            }
            case Family.V23:
            {
                var m = Get<IManager23>(service);
                m.List(out var a);
                return Bind<IDesktopModern>(a, m.Count(), x => x.Id(), () => m.Current().Id(),
                    m.CanMove, m.Move, m.Create);
            }
            case Family.VModern:
            {
                var m = Get<IManagerModern>(service);
                m.List(out var a);
                return Bind<IDesktopModern>(a, m.Count(), x => x.Id(), () => m.Current().Id(),
                    m.CanMove, m.Move, m.Create);
            }
            case Family.V24:
            {
                var m = Get<IManager24>(service);
                m.List(out var a);
                return Bind<IDesktopModern>(a, m.Count(), x => x.Id(), () => m.Current().Id(),
                    m.CanMove, m.Move, m.Create);
            }
            default: throw new NotSupportedException();
        }
    }

    public Desktops() : this(false) { }

    internal Desktops(bool publicOnly)
    {
        var build = Build();
        if (build < 10240) throw new NotSupportedException("需要 Windows 10 或 11 x64");
        if (!publicOnly)
        {
            try
            {
                var shell = (IShellServices)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
                foreach (var family in Candidates(build))
                {
                    Access access;
                    try { access = Open(family, shell, out viewOf); }
                    catch (Exception ex) when (ex.HResult == unchecked((int)0x80004002)) { continue; }
                    Ids = access.Ids;
                    active = access.Active;
                    // 未确认方法表的构建只使用通用前缀，禁止猜测 Create 的位置。
                    if (family != Family.VModern || build == 22621 || build == 22631)
                        create = access.Create;
                    move = access.Move;
                    Mode = "多桌面 " + family;
                    return;
                }
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException ||
                ex is InvalidOperationException || ex is UnauthorizedAccessException)
            {
                // Explorer 服务重启或清单不一致时，不再调用写接口。
            }
        }
        active = CurrentFromWindows;
        Ids = new[] { Active };
        LocalNumber = ReadNumber(Ids[0]);
        Mode = "兼容模式，仅当前桌面";
    }

    // 注册表只提供显示序号，归属和写操作始终以接口返回的标识为准。
    static int ReadNumber(Guid id)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
            if (key?.GetValue("VirtualDesktopIDs") is byte[] data && data.Length % 16 == 0)
            {
                var bytes = new byte[16];
                for (int i = 0; i < data.Length; i += 16)
                {
                    Array.Copy(data, i, bytes, 0, 16);
                    if (new Guid(bytes) == id) return 1 + i / 16;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.IO.IOException || ex is System.Security.SecurityException) { }
        return 1;
    }

    Guid CurrentFromWindows()
    {
        foreach (var h in Native.Order())
        {
            if (!Native.Visible(h)) continue;
            try
            {
                if (!pub.Current(h)) continue;
                var id = Of(h);
                if (Ordinary(id) && pub.Current(h)) return id;
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is UnauthorizedAccessException) { }
        }
        throw new Exception("无法确定当前虚拟桌面，请先打开一个普通窗口再重试。");
    }

    internal static void CheckLocal(Guid current, IEnumerable<Guid> targets)
    {
        if (current == Guid.Empty || targets.Any(id => id != current))
            throw new Exception("兼容模式仅支持当前桌面，已停止处理其他桌面的快照。");
    }

    public void Guard(IEnumerable<Guid> targets)
    {
        if (!LocalOnly) return;
        CheckLocal(Active, targets.Concat(Ids));
    }

    internal static Guid[] Complete(Guid[] ids, int count, Func<Guid> createOne, Func<Guid[]> refresh,
        System.Threading.CancellationToken stop)
    {
        if (count > ids.Length && (count > 64 || createOne == null))
            throw new InvalidOperationException("无法自动补建桌面，请先手动准备 " + count + " 个虚拟桌面。");
        while (ids.Length < count)
        {
            stop.ThrowIfCancellationRequested();
            var added = createOne();
            var next = refresh();
            if (!Ordinary(added) || ids.Contains(added) || next.Length != ids.Length + 1 ||
                next.Last() != added || !ids.SequenceEqual(next.Take(ids.Length)))
                throw new InvalidOperationException("桌面列表已变化，已停止恢复，请核对后重试。");
            ids = next;
        }
        return ids;
    }

    public Desktops EnsureCount(int count, System.Threading.CancellationToken stop)
    {
        if (Ids.Length >= count) return this;
        var current = this;
        Guid origin = Active;
        Guid Add()
        {
            if (current.create == null || current.Active != origin) throw new Exception("当前桌面已变化或系统不支持补建。");
            return current.create();
        }
        Complete(Ids, count, Add, () =>
        {
            current = new Desktops();
            if (current.LocalOnly || current.Active != origin) throw new Exception("补建后桌面状态发生变化，已停止恢复。");
            return current.Ids;
        }, stop);
        return current;
    }

    public Guid Of(IntPtr h) => pub.DesktopOf(h);
    // 外壳可能先接受移动请求，随后才更新窗口归属。先等回读，再决定是否重新提交。
    internal static void ConfirmMove(Guid target, Func<Guid> read, Action moveOnce,
        Func<bool> stillSame, CancellationToken stop, Action<int> wait)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            stop.ThrowIfCancellationRequested();
            var current = read();
            if (current == target) return;
            if (!Ordinary(current)) throw new Exception("窗口不属于可移动的虚拟桌面");
            if (attempt > 0 && !stillSame()) throw new Exception("窗口或内容已变化，已停止移动");
            stop.ThrowIfCancellationRequested();
            try { moveOnce(); }
            catch (COMException) when (attempt == 0) { /* 重新核验后再试一次。 */ }
            foreach (int delay in new[] { 0, 80, 160, 240 })
            {
                if (delay > 0) wait(delay);
                stop.ThrowIfCancellationRequested();
                if (read() == target) return;
            }
        }
        throw new Exception("窗口未能留在目标桌面，请检查应用弹窗后重试");
    }

    public void Place(Item live, Guid target, Func<bool> stillSame, CancellationToken stop)
    {
        Guid Read()
        {
            Guard(new[] { target });
            if (!Native.Valid(live)) throw new Exception("目标窗口已变化或无响应");
            if (live.Type == "Word" && !Native.IsWindowEnabled(live.H)) throw new Exception(OfficeWait.WordPrompt);
            return Of(live.H);
        }
        ConfirmMove(target, Read, () =>
        {
            if (LocalOnly) throw new Exception("兼容模式无法跨桌面移动窗口");
            var current = Read();
            if (current == target) return;
            if (!Ids.Contains(current)) throw new Exception("窗口所在桌面已变化");
            viewOf(live.H, out var v);
            if (v == IntPtr.Zero) throw new Exception("无法获取窗口");
            try { move(v, target); }
            finally { Marshal.Release(v); }
        }, stillSame, stop, ms => stop.WaitHandle.WaitOne(ms));
    }
}
