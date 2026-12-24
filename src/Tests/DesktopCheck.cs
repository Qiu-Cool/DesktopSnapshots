using System;
using System.Linq;
using F = Desktops.Family;

static class DesktopCheck
{
    internal static void Run(Action<bool, string> assert)
    {
        void Route(int build, params F[] expected) =>
            assert(Desktops.Candidates(build).SequenceEqual(expected), "桌面接口候选 " + build);
        Route(9600);
        Route(10240, F.V10);
        Route(14393, F.V10);
        Route(19045, F.V10);
        Route(22000, F.V21);
        Route(22621, F.VModern, F.V23, F.V22);
        Route(22631, F.VModern, F.V23);
        Route(26100, F.V24);
        Route(26200, F.V24);
        Route(30000, F.VModern);
        assert(!Desktops.Ordinary(new Guid("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC")) &&
               !Desktops.Ordinary(new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC")), "排除固定在所有桌面的窗口");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        int moves = 0, waits = 0;
        Desktops.ConfirmMove(b, () => waits >= 2 ? b : a, () => moves++, () => false, default, _ => waits++);
        assert(moves == 1 && waits == 2, "归属延迟时等回读，不重复移动");
        moves = 0;
        Desktops.ConfirmMove(b, () => moves == 2 ? b : a, () => moves++, () => true, default, _ => { });
        assert(moves == 2, "第一次无效时核验后再移动一次");
        foreach (var mode in new[] { "取消", "换窗", "持续失败" })
        {
            using var stop = new System.Threading.CancellationTokenSource();
            moves = 0;
            bool failed = false;
            try
            {
                Desktops.ConfirmMove(b, () => a, () => moves++, () => mode != "换窗", stop.Token,
                    _ => { if (mode == "取消") stop.Cancel(); });
            }
            catch (OperationCanceledException) { failed = mode == "取消"; }
            catch (Exception e) { failed = e.Message.Contains(mode == "换窗" ? "已变化" : "目标桌面"); }
            assert(failed && moves == (mode == "持续失败" ? 2 : 1), "归位停止条件 " + mode);
        }
        assert(Desktops.Valid(new[] { a, b }, 2, b), "桌面清单");
        assert(!Desktops.Valid(new[] { a, a }, 2, a) &&
               !Desktops.Valid(new[] { Guid.Empty, b }, 2, b) &&
               !Desktops.Valid(new[] { a }, 1, b) &&
               !Desktops.Valid(new[] { a }, 2, a) &&
               !Desktops.Valid(Array.Empty<Guid>(), 0, a), "拒绝错误桌面清单");
        var c = Guid.NewGuid();
        int calls = 0;
        Guid Create() { calls++; return c; }
        var complete = Desktops.Complete(new[] { a, b }, 3, Create, () => new[] { a, b, c }, default);
        var saved = new Snapshot { Items = new() {
            new Item { Desktop = Guid.NewGuid(), Number = 1 },
            new Item { Desktop = Guid.NewGuid(), Number = 3 }
        }};
        Restore.Remap(saved, complete);
        assert(saved.Items[0].Desktop == a && saved.Items[1].Desktop == c &&
            Desktops.Complete(complete, 3, Create, null, default) == complete && calls == 1, "补建一个、老快照按编号归位和重复恢复");
        Restore.Remap(saved, new[] { c, b, a });
        assert(saved.Items[0].Desktop == c && saved.Items[1].Desktop == a, "原标识仍在但顺序改变时按序号归位");
        saved.DesktopCount = 4;
        assert(Restore.Required(saved) == 4, "保留空桌面");
        void Reject(Func<Guid> createOne, Func<Guid[]> refresh, int count, bool cancel = false)
        {
            try { Desktops.Complete(new[] { a, b }, count, createOne, refresh, new System.Threading.CancellationToken(cancel)); }
            catch (InvalidOperationException) { return; }
            catch (OperationCanceledException) when (cancel) { return; }
            throw new Exception("异常补建未停止");
        }
        Reject(null, null, 3);
        Reject(Create, null, 10000);
        Reject(Create, null, 3, true);
        assert(calls == 1, "取消及异常不创建");
        Reject(Create, () => new[] { b, a, c }, 3);
        Reject(Create, () => new[] { a, b }, 3);
        Desktops.CheckLocal(a, new[] { a, a });
        foreach (var ids in new[] { new[] { a, b }, new[] { b } })
        {
            bool blocked = false;
            try { Desktops.CheckLocal(a, ids); }
            catch (Exception e) { blocked = e.Message.Contains("兼容模式"); }
            assert(blocked, "兼容模式拒绝异桌面");
        }
    }
}
