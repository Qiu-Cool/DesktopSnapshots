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
        Route(26100, F.VModern);
        Route(26200, F.VModern);
        Route(30000, F.VModern);
        assert(!Desktops.Ordinary(new Guid("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC")) &&
               !Desktops.Ordinary(new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC")), "排除固定在所有桌面的窗口");
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        assert(Desktops.Valid(new[] { a, b }, 2, b), "桌面清单");
        assert(!Desktops.Valid(new[] { a, a }, 2, a) &&
               !Desktops.Valid(new[] { Guid.Empty, b }, 2, b) &&
               !Desktops.Valid(new[] { a }, 1, b) &&
               !Desktops.Valid(new[] { a }, 2, a) &&
               !Desktops.Valid(Array.Empty<Guid>(), 0, a), "拒绝错误桌面清单");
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
