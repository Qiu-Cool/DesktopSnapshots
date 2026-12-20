using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;

static class Worker
{
    public static Task<T> Run<T>(Func<T> fn)
    {
        var promise = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try
            {
                promise.SetResult(fn());
            }
            catch (Exception e)
            {
                promise.SetException(e);
            }
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return promise.Task;
    }
}

sealed class Outcome
{
    public readonly Dictionary<Item, string> Failed = new();
    public readonly Dictionary<Item, Item> Live = new();
    public bool WeChatUnverified, Stopped;
    public string Summary => Stopped ? "已停止，保留已启动程序" : WeChatUnverified ? "微信窗口已就位，未能核验画面" : Failed.Count == 0 ? "已恢复" : "";
}

static class Restore
{
    // 单个 STA 负责匹配、切换桌面和归位。外部进程并行加载，不并发访问 COM 或浏览器监听端口。
    internal static void Schedule(List<Item> tasks, bool onTarget, CancellationToken stop,
        Func<Item, IEnumerable<bool>> recover, Action<Item, string> finish, Action<bool> nextRound)
    {
        string Key(Item i) => i.IsWeChat ? "微信" : i.Type == "应用" || i.IsFolder ? i.Key : i.Type;
        var queue = new List<Item>(tasks);
        var active = new Dictionary<Item, IEnumerator<bool>>();
        try
        {
            while (queue.Count > 0 || active.Count > 0)
            {
                if (stop.IsCancellationRequested)
                {
                    foreach (var i in queue.Concat(active.Keys)) finish(i, "已停止，保留已启动程序");
                    break;
                }
                var desktop = active.Count > 0 ? active.Keys.First().Desktop : queue[0].Desktop;
                var reserved = new HashSet<string>(active.Keys.Select(Key), StringComparer.OrdinalIgnoreCase);
                // 每轮同资源只推进一次，防止用旧清单二次启动。就绪后立即给独立项目腾出位置。
                foreach (var i in active.Keys.Concat(queue).ToArray())
                {
                    if (stop.IsCancellationRequested || active.Count >= 3 && !active.ContainsKey(i)) break;
                    if (!active.TryGetValue(i, out var step))
                    {
                        if (!reserved.Add(Key(i)) || (onTarget && i.Desktop != desktop)) continue;
                        queue.Remove(i);
                        active[i] = step = recover(i).GetEnumerator();
                    }
                    string error = null;
                    try { if (step.MoveNext()) continue; }
                    catch (Exception e) { error = stop.IsCancellationRequested ? "已停止" : e.Message; }
                    step.Dispose();
                    active.Remove(i);
                    finish(i, error);
                }
                if (!stop.IsCancellationRequested && (active.Count > 0 || queue.Count > 0)) nextRound(active.Count > 0);
            }
        }
        finally { foreach (var step in active.Values) step.Dispose(); }
    }

    internal static int Required(Snapshot s)
    {
        var groups = s.Groups.ToArray();
        if (groups.Any(g => g.Any(i => i.Number < 1 || i.Number != g.First().Number)) ||
            groups.Select(g => g.First().Number).Distinct().Count() != groups.Length)
            throw new Exception("快照桌面编号冲突，已停止恢复。");
        return Math.Max(s.DesktopCount, s.Items.Max(i => i.Number));
    }

    internal static void Remap(Snapshot s, Guid[] ids)
    {
        if (Required(s) > ids.Length) throw new Exception("桌面数量不足。");
        var map = s.Groups.ToDictionary(g => g.Key, g => ids[g.First().Number - 1]);
        foreach (var image in s.Images)
            if (map.TryGetValue(image.Desktop, out var target)) image.Desktop = target;
        foreach (var item in s.Items) item.Desktop = map[item.Desktop];
    }

    public static Outcome Run(Snapshot s, Outcome previous, CancellationToken stop, Action<string> progress, bool launchOnTarget = false)
    {
        s.Validate();
        var d = new Desktops();
        d.Guard(s.Items.Select(i => i.Desktop));
        if (d.LocalOnly) return RunReady(s, previous, stop, progress, launchOnTarget, d);
        int needed = Required(s);
        if (needed > d.Ids.Length)
        {
            progress($"正在补建 {needed - d.Ids.Length} 个虚拟桌面…");
            d = d.EnsureCount(needed, stop);
        }
        stop.ThrowIfCancellationRequested();
        if (s.Items.All(i => d.Ids.Contains(i.Desktop)))
            return RunReady(s, previous, stop, progress, launchOnTarget, d);

        // 关联仅限本次恢复。保持条目对象不变，便于重试沿用已成功的窗口。
        var originals = s.Items.Select(i => i.Desktop).ToArray();
        var images = s.Images.Select(p => p.Desktop).ToArray();
        try
        {
            Remap(s, d.Ids);
            return RunReady(s, previous, stop, progress, launchOnTarget, d);
        }
        finally
        {
            for (int n = 0; n < s.Items.Count; n++) s.Items[n].Desktop = originals[n];
            for (int n = 0; n < s.Images.Count; n++) s.Images[n].Desktop = images[n];
        }
    }

    static Outcome RunReady(Snapshot s, Outcome previous, CancellationToken stop, Action<string> progress, bool launchOnTarget, Desktops d)
    {
        var ids = d.Ids;
        var result = new Outcome();
        bool MixedLayout(Item i) => i.IsBrowser && !i.HasUrls && s.Items.Any(x => x.HasUrls && i.Same(x));
        var tasks = s.Items.Where(i => previous == null || previous.Failed.ContainsKey(i))
            .OrderBy(MixedLayout).ThenBy(i => launchOnTarget ? i.Number : 0).ThenByDescending(i => i.Z).ToList();
        var used = new HashSet<IntPtr>();
        if (previous != null)
            foreach (var pair in previous.Live)
            {
                if (!tasks.Contains(pair.Key) && Native.Valid(pair.Value))
                {
                    result.Live[pair.Key] = pair.Value;
                    used.Add(pair.Value.H);
                }
            }

        Dictionary<Item, Item> codex = null;
        var pendingFolders = new HashSet<Item>(tasks.Where(i => i.IsFolder && ids.Contains(i.Desktop)));
        var waitingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var visit = launchOnTarget ? new DesktopVisit(() => d.Active, d.SwitchTo) : null;
        List<Item> scan = null;
        List<Item> Scan() => scan ??= Native.Scan(d, readPosition: false);
        // 每次让出执行权后，其他进程可以同时加载。相同轮次复用同一份窗口清单。
        IEnumerable<bool> Recover(Item item)
        {
            progress($"正在恢复桌面 {item.Number}　{item.Label}");
            if (!ids.Contains(item.Desktop))
                throw new Exception("原虚拟桌面已不存在");
            if (!item.IsFolder && item.Type != "Codex" && Plan.Duplicate(item, s.Items))
                throw new Exception("同一资源有多扇窗口，无法唯一匹配");
            var apps = Scan();
            bool mixed = MixedLayout(item);
            if (item.HasUrls || mixed)
                BrowserTabs.Read(apps.Where(item.Same), stop);
            if (stop.IsCancellationRequested)
                throw new Exception("已停止");
            Item MatchMixed(List<Item> scanned) => Plan.MatchLayout(item,
                s.Items.Where(x => x.HasUrls && item.Same(x)).ToArray(), result.Live, scanned);
            Item live;
            if (item.Type == "Codex")
            {
                codex ??= Plan.CodexWindows(tasks, apps.Where(x => !used.Contains(x.H)));
                if (codex.TryGetValue(item, out var original))
                    live = apps.SingleOrDefault(x => x.H == original.H && x.Pid == original.Pid && item.Same(x))
                        ?? throw new Exception("原 Codex 窗口已关闭，请重试");
                else if (apps.Any(item.Same))
                    throw new Exception("缺少可单独分配的 Codex 窗口，请新开一扇后重试");
                else live = null;
            }
            else if (item.IsFolder)
                live = Plan.FolderWindow(item, pendingFolders, apps.Where(x => !used.Contains(x.H)));
            else live = mixed ? MatchMixed(apps) : Plan.Match(item, apps);
            bool opened = live == null;
            if (opened)
            {
                if (item.HasUrls && apps.Any(x => item.Same(x) && x.Urls == null))
                    throw new Exception("无法核对已开 " + item.Label + " 的标签页，请检查连接及同名页面");
                if (apps.Any(x => x.Type == "未识别" && x.Path.StartsWith(item.Type + "（")))
                    throw new Exception("有未识别的同类窗口，已避免重复打开");
                if (stop.IsCancellationRequested)
                    throw new Exception("已停止");
                if (!item.CanOpen) throw new Exception("此目标仅支持复用");
                d.Guard(new[] { item.Desktop });
                visit?.Enter(item.Desktop);
                if (stop.IsCancellationRequested) throw new Exception("已停止");
                if (item.IsFolder && waitingFolders.Contains(item.Path))
                    throw new Exception("同一路径的上一次打开尚未确认，请稍后重试");
                var before = item.IsFolder ? new HashSet<IntPtr>(Native.Order()) : null;
                foreach (var waiting in Adapters.Launch(item, stop)) yield return waiting;
                if (item.IsFolder) waitingFolders.Add(item.Path);
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                do
                {
                    yield return true;
                    if (stop.IsCancellationRequested)
                        throw new Exception("已停止，保留已启动程序");
                    var now = Scan();
                    if (item.HasUrls)
                    {
                        // 先等浏览器创建新窗口。不要按进程号匹配，多个窗口可以共用一个进程。
                        if (!now.Any(x => item.Same(x) && !apps.Any(a => a.H == x.H)))
                            continue;
                        BrowserTabs.Read(now.Where(item.Same), stop);
                        live = Plan.Match(item, now.Where(x => !apps.Any(a => a.H == x.H)));
                        if (live == null && elapsed.ElapsedMilliseconds >= 2500)
                            throw new Exception(item.Label + " 已启动，网址未完全匹配，请检查是否加载完成或发生跳转");
                    }
                    else if (item.IsFolder)
                        live = Plan.NewFolder(item, now, before);
                    else if (mixed)
                        live = Plan.Match(item, now.Where(x => !apps.Any(a => a.H == x.H)));
                    else
                        live = Plan.Match(item, now);
                } while (live == null && elapsed.ElapsedMilliseconds < 15000);

                if (live == null)
                    throw new Exception(item.IsWeChat ? WeChat.Failure() :
                        item.IsFolder ? "未检测到独立的新窗口，请检查资源管理器后重试" : "未能确认新窗口，请检查文件或应用");
                yield return true;
                var check = Scan();
                if (mixed)
                    BrowserTabs.Read(check.Where(item.Same), stop);
                var checkedAgain = mixed ? MatchMixed(check) :
                    item.HasUrls || item.IsFolder ? check.SingleOrDefault(x => x.H == live.H && x.Same(item)) : Plan.Match(item, check);
                if (checkedAgain == null || checkedAgain.H != live.H || checkedAgain.Pid != live.Pid)
                    throw new Exception("启动后窗口发生变化，请重试");
                live = checkedAgain;
            }

            if (!used.Add(live.H) || !Native.Valid(live))
                throw new Exception("目标已变化");
            if (item.IsFolder) waitingFolders.Remove(item.Path);
            if (stop.IsCancellationRequested)
                throw new Exception("已停止");
            if (item.IsWeChat && live.Mode != "最小化" && Previews.WeChatBlank(live) == true)
            {
                // 旧版可能留下已显示但 Qt 未绘制的外框。先等首帧，再由微信自己重新唤起。
                yield return true;
                if (!Native.Valid(live) || !Native.Visible(live.H)) throw new Exception(WeChat.Failure());
                Native.Read(live);
                // 已确认过空框后，仅凭一次取图超时不能认定恢复成功。
                if (live.Mode != "最小化" && Previews.WeChatBlank(live) != false)
                {
                    visit?.Enter(item.Desktop);
                    foreach (var waiting in WeChat.Reveal(stop, live)) yield return waiting;
                    for (int attempt = 0; ; attempt++)
                    {
                        yield return true;
                        if (!Native.Valid(live) || !Native.Visible(live.H) || !Native.WeChatMain(live.H))
                            throw new Exception(WeChat.Failure());
                        Native.Read(live);
                        if (live.Mode == "最小化" || Previews.WeChatBlank(live) == false) break;
                        if (attempt >= 4) throw new Exception("微信仍未绘制内容，已跳过空框");
                        Native.RefreshWeChat(live);
                    }
                }
            }
            if (stop.IsCancellationRequested) throw new Exception("已停止");
            if (item.IsWeChat && (!Native.Visible(live.H) || !Native.WeChatMain(live.H)))
                throw new Exception(WeChat.Failure());
            d.Place(live.H, item.Desktop);
            Native.Apply(live, item);
            result.Live[item] = live;
            OfficeWindows.RestorePosition(item, live, stop);
            if (item.IsWeChat && item.Mode != "最小化")
                Native.RefreshWeChat(live);
        }

        Schedule(tasks, launchOnTarget, stop, Recover, (item, error) =>
        {
            pendingFolders.Remove(item);
            if (error != null) result.Failed[item] = error;
        }, waiting =>
        {
            scan = null;
            if (waiting) stop.WaitHandle.WaitOne(320);
        });

        // 只重排选中的非最小化窗口，前一扇作为后一扇的参照。
        foreach (var group in s.Groups)
        {
            IntPtr front = IntPtr.Zero;
            foreach (var i in group.OrderBy(x => x.Z))
            {
                if (stop.IsCancellationRequested)
                    break;
                if (i.Mode == "最小化" || !result.Live.TryGetValue(i, out var v) || !Native.Valid(v))
                    continue;
                try
                {
                    d.Guard(new[] { i.Desktop });
                    if (front != IntPtr.Zero && Native.Order().IndexOf(v.H) < Native.Order().IndexOf(front))
                        Native.Stack(v.H, front);
                    front = v.H;
                }
                catch (Exception e)
                {
                    result.Failed[i] = e.Message;
                }
            }
        }

        if (stop.WaitHandle.WaitOne(250)) { result.Stopped = true; return result; }
        var verified = Native.Scan(d);
        if (result.Live.Keys.Any(x => x.HasUrls))
            BrowserTabs.Read(verified.Where(v => result.Live.Keys.Any(i => i.HasUrls && i.Same(v))), stop);
        var order = Native.Order();
        foreach (var group in s.Groups)
        {
            int last = -1;
            foreach (var i in group.OrderBy(x => x.Z))
            {
                if (stop.IsCancellationRequested) { result.Stopped = true; return result; }
                if (!result.Live.TryGetValue(i, out var v))
                    continue;
                try
                {
                    var actual = verified.FirstOrDefault(x => x.H == v.H && x.Pid == v.Pid && Plan.SameResource(i, x));
                    if (actual == null)
                        throw new Exception(i.HasUrls ? i.Label + " 网址有变化或未连接" : "文件或应用未能确认");
                    if ((i.WordPage > 0 && actual.WordPage != i.WordPage) ||
                        (i.SheetName != null && actual.SheetName != i.SheetName) ||
                        (i.SlideId > 0 ? actual.SlideId != i.SlideId : i.SlideNumber > 0 && actual.SlideNumber != i.SlideNumber))
                        throw new Exception("未能确认" + (i.Type == "Excel" ? "工作表「" + i.SheetName + "」" : i.Position ?? "原幻灯片"));
                    if (!Native.Valid(v) || d.Of(v.H) != i.Desktop)
                        throw new Exception("未能确认桌面");
                    Native.Read(v);
                    if (v.Mode != i.Mode || !Native.Near(v.Normal, v.Expected ?? i.Normal))
                        throw new Exception("窗口状态或位置与快照不一致");
                    if (i.Mode != "最小化")
                    {
                        if (i.IsWeChat)
                        {
                            bool? painted = Previews.WaitForWeChat(v, stop);
                            if (painted == false) throw new Exception("微信尚未绘制主窗口，已保留原进程");
                            result.WeChatUnverified = painted == null;
                        }
                        int z = order.IndexOf(v.H);
                        if (z <= last)
                            throw new Exception("前后顺序未还原");
                        last = z;
                    }
                }
                catch (Exception e)
                {
                    result.Failed[i] = e.Message;
                }
            }
        }

        result.Stopped = stop.IsCancellationRequested;
        return result;
    }
}
