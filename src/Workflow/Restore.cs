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
    public readonly Dictionary<Item, string> Notices = new();
    public readonly Dictionary<Item, Item> Live = new();
    public bool WeChatUnverified, Stopped;
    public void SkipCodex(Item item, bool ambiguous)
    {
        Notices[item] = ambiguous
            ? "Codex 已打开多个窗口，无法确定该用哪一扇，已跳过。"
            : "Codex 已打开，现有窗口已分配给快照中的其他位置，已跳过。";
    }
    public IEnumerable<string> Issues()
    {
        if (Stopped) yield break;
        foreach (var f in Failed)
            yield return $"桌面 {f.Key.Number}　{f.Key.Label}　{f.Value}";
        if (WeChatUnverified) yield return "微信窗口已就位，未能核验画面。";
    }
}

static class Restore
{
    // 单个 STA 负责匹配和归位。外部进程并行加载，不并发访问 COM 或浏览器监听端口。
    internal static void Schedule(List<Item> tasks, CancellationToken stop,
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
                var reserved = new HashSet<string>(active.Keys.Select(Key), StringComparer.OrdinalIgnoreCase);
                // 每轮同资源只推进一次，防止用旧清单二次启动。就绪后立即给独立项目腾出位置。
                foreach (var i in active.Keys.Concat(queue).ToArray())
                {
                    if (stop.IsCancellationRequested || active.Count >= 3 && !active.ContainsKey(i)) break;
                    if (!active.TryGetValue(i, out var step))
                    {
                        if (!reserved.Add(Key(i))) continue;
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

    internal static Item VerifiedWindow(Item saved, Item live, List<Item> windows)
    {
        return windows.FirstOrDefault(x => x.H == live.H && x.Pid == live.Pid &&
            (live.WindowToken == null || live.WindowToken == x.WindowToken) && Plan.SameResource(saved, x));
    }

    internal static bool Drifted(Item saved, Item live, Item current) =>
        current.Desktop != saved.Desktop || current.Mode != saved.Mode ||
        !Native.Near(current.Normal, live.Expected ?? saved.Normal);

    public static Outcome Run(Snapshot s, Outcome previous, CancellationToken stop, Action<string> progress)
    {
        s.Validate();
        // 旧版可选的微信子窗口只保留展示，不参与建桌面、匹配或重试。
        if (s.Items.Any(i => i.UnsupportedChild))
        {
            var items = s.Items.Where(i => !i.UnsupportedChild).ToList();
            if (items.Count == 0) throw new Exception("仅含无法存快照的子窗口，没有可恢复的窗口。");
            s = new Snapshot { Items = items, DesktopCount = s.DesktopCount };
        }
        var d = new Desktops();
        d.Guard(s.Items.Select(i => i.Desktop));
        if (d.LocalOnly) return RunReady(s, previous, stop, progress, d);
        int needed = Required(s);
        if (needed > d.Ids.Length)
        {
            progress($"正在补建 {needed - d.Ids.Length} 个虚拟桌面…");
            d = d.EnsureCount(needed, stop);
        }
        stop.ThrowIfCancellationRequested();

        // 关联仅限本次恢复。保持条目对象不变，便于重试沿用已成功的窗口。
        var originals = s.Items.Select(i => i.Desktop).ToArray();
        var images = s.Images.Select(p => p.Desktop).ToArray();
        try
        {
            Remap(s, d.Ids);
            return RunReady(s, previous, stop, progress, d);
        }
        finally
        {
            for (int n = 0; n < s.Items.Count; n++) s.Items[n].Desktop = originals[n];
            for (int n = 0; n < s.Images.Count; n++) s.Images[n].Desktop = images[n];
        }
    }

    static Outcome RunReady(Snapshot s, Outcome previous, CancellationToken stop, Action<string> progress, Desktops d)
    {
        var ids = d.Ids;
        var result = new Outcome();
        bool MixedLayout(Item i) => i.IsBrowser && !i.HasUrls && s.Items.Any(x => x.HasUrls && i.Same(x));
        var tasks = s.Items.Where(i => previous == null || previous.Failed.ContainsKey(i))
            .OrderBy(MixedLayout).ThenByDescending(i => i.Z).ToList();
        var used = new HashSet<IntPtr>();
        if (previous != null)
            foreach (var pair in previous.Live)
            {
                if (tasks.Contains(pair.Key)) continue;
                if (!Native.Valid(pair.Value))
                    result.Failed[pair.Key] = "上次已恢复的窗口已关闭或发生变化，请重试";
                else
                {
                    result.Live[pair.Key] = pair.Value;
                    used.Add(pair.Value.H);
                }
            }

        Dictionary<Item, Item> codex = null;
        var unconfirmed = new HashSet<Item>();
        var designApps = new Dictionary<Item, object>();
        var wordLayouts = new Dictionary<Item, WordLayout>();
        string wordAction = null;
        void Report(string message) => progress(wordAction == null ? message : wordAction + "\n" + message);
        IEnumerable<Item> Pending() => tasks.Where(i => !result.Live.ContainsKey(i));
        var pendingFolders = new HashSet<Item>(tasks.Where(i => i.IsFolder && ids.Contains(i.Desktop)));
        var waitingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Item> scan = null;
        List<Item> Scan() => scan ??= Native.Scan(d, readPosition: false);
        void Place(Item saved, Item live)
        {
            bool Recheck()
            {
                var now = Native.Scan(d, readPosition: false);
                if (saved.HasUrls) BrowserTabs.Read(now.Where(saved.Same), stop);
                return VerifiedWindow(saved, live, now) != null;
            }
            d.Place(live, saved.Desktop, Recheck, stop);
            stop.ThrowIfCancellationRequested();
        }
        // 每次让出执行权后，其他进程可以同时加载。相同轮次复用同一份窗口清单。
        IEnumerable<bool> Recover(Item item)
        {
            Report($"正在恢复桌面 {item.Number}　{item.Label}");
            if (!ids.Contains(item.Desktop))
                throw new Exception("原虚拟桌面已不存在");
            if (item.IsWeChat && Plan.Duplicate(item, s.Items))
                throw new Exception("微信主窗口无法重复分配");
            if (unconfirmed.Any(i => i.HasUrls == item.HasUrls && Plan.SameResource(item, i)))
                throw new Exception("同一内容的上次打开尚未确认，请稍后重试");
            var apps = Scan();
            bool mixed = MixedLayout(item);
            if (item.HasUrls || mixed)
                BrowserTabs.Read(apps.Where(item.Same), stop);
            if (stop.IsCancellationRequested)
                throw new Exception("已停止");
            Item MatchMixed(List<Item> scanned) => Plan.MatchLayout(item,
                s.Items.Where(x => x.HasUrls && item.Same(x)).ToArray(), result.Live, scanned, Pending(), used);
            Item live = null;
            if (item.Type == "Codex")
            {
                codex ??= Plan.CodexWindows(tasks, apps.Where(x => !used.Contains(x.H)));
                if (codex.TryGetValue(item, out var original))
                    live = apps.SingleOrDefault(x => x.H == original.H && x.Pid == original.Pid && item.Same(x))
                        ?? throw new Exception("原 Codex 窗口已关闭，请重试");
                else if (apps.Any(item.Same))
                {
                    result.SkipCodex(item, apps.Any(x => item.Same(x) && !used.Contains(x.H) &&
                        !codex.Values.Any(v => v.H == x.H)));
                    yield break;
                }
            }
            else if (item.IsOffice)
            {
                var wait = new OfficeWait(item, s.Items.Count(item.Same) == 1);
                int blocked = 0;
                while (true)
                {
                    stop.ThrowIfCancellationRequested();
                    live = wait.Match(Pending(), apps, used);
                    bool ready = live != null && Native.Valid(live) &&
                        (item.Type != "Word" || Native.IsWindowEnabled(live.H));
                    if (wordAction != null && !apps.Any(x => x.WordBlocked)) wordAction = null;
                    if (wait.Confirmed(live, apps, ready)) break;
                    var modal = item.Type == "Word" && live == null ? apps.FirstOrDefault(x => x.WordBlocked) : null;
                    if (modal != null)
                    {
                        wordAction = $"请处理桌面 {modal.Number} 的 Word 对话框。";
                        Report("其他窗口将继续恢复。");
                    }
                    else if (!wait.WaitingForWord) blocked = 0;
                    else if (++blocked == 4)
                        Report("正在读取 Word 原件，如有“文档恢复”提示，请先处理。");
                    if (wait.ShouldLaunch)
                    {
                        d.Guard(new[] { item.Desktop });
                        unconfirmed.Add(item);
                        foreach (var waiting in Adapters.Launch(item, stop)) yield return waiting;
                        wait.Launched();
                    }
                    yield return true;
                    stop.ThrowIfCancellationRequested();
                    apps = Scan();
                }
                unconfirmed.Remove(item);
            }
            else if (item.IsFolder)
                live = Plan.FolderWindow(item, pendingFolders, apps.Where(x => !used.Contains(x.H)));
            else if (item.IsWeChat) live = Plan.Match(item, apps);
            else if (item.IsHarness && !apps.Any(item.Same) && Native.HiddenHarness(item) is Item hidden)
            {
                d.Guard(new[] { item.Desktop });
                const string hint = "原窗口已隐藏，请从托盘打开后重试";
                if (!Native.RevealHarness(item, hidden, stop)) throw new Exception(hint);
                // 等系统把原窗重新加入桌面，再走常规移动和布局复核。其他项目同时继续。
                for (int attempt = 0; attempt < 10 && live == null; attempt++)
                {
                    yield return true;
                    stop.ThrowIfCancellationRequested();
                    live = VerifiedWindow(item, hidden, Scan());
                }
                if (live == null) throw new Exception(hint);
            }
            else live = mixed ? MatchMixed(apps) : Plan.Instance(item, Pending(), apps.Where(x => !used.Contains(x.H)),
                item.Type == "应用" && !item.HasUrls && Plan.Duplicate(item, s.Items));
            bool opened = live == null;
            if (item.HasFiles)
            {
                if (apps.Count(item.Same) > 1 || s.Items.Count(item.Same) > 1)
                    throw new Exception("同一专业软件有多个窗口，无法确定文件归属");
                d.Guard(new[] { item.Desktop });
                designApps[item] = DesignFiles.Connect(item, live, stop);
            }
            if (opened)
            {
                if (!item.IsBrowser && !item.IsFolder && item.Type != "Codex" && apps.Any(item.Same))
                    throw new Exception("已有窗口属于其他条目，请另开独立窗口后重试");
                if (item.HasUrls && apps.Any(x => item.Same(x) && x.Urls == null))
                    throw new Exception("无法核对已开 " + item.Label + " 的标签页，请检查连接及同名页面");
                if (apps.Any(x => x.Type == "未识别" && x.Path.StartsWith(item.Type + "（")))
                    throw new Exception("有未识别的同类窗口，已避免重复打开");
                if (stop.IsCancellationRequested)
                    throw new Exception("已停止");
                if (item.Type == "PDF" && Foxit.NeedsSeparateWindow(apps))
                    throw new Exception("请在独立福昕窗口打开该 PDF 后重试，以免移动其他标签页");
                if (!item.CanOpen) throw new Exception("请先手动打开对应窗口，再重试");
                d.Guard(new[] { item.Desktop });
                if (stop.IsCancellationRequested) throw new Exception("已停止");
                if (item.IsFolder && waitingFolders.Contains(item.Path))
                    throw new Exception("同一路径的上一次打开尚未确认，请稍后重试");
                var before = item.IsFolder || item.IsBrowser ? new HashSet<IntPtr>(Native.Order()) : null;
                if (item.IsBrowser) unconfirmed.Add(item);
                if (!item.HasFiles)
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
                        if (!now.Any(x => item.Same(x) && !before.Contains(x.H)))
                            continue;
                        BrowserTabs.Read(now.Where(item.Same), stop);
                        live = Plan.Match(item, now.Where(x => !before.Contains(x.H)));
                        if (live == null && elapsed.ElapsedMilliseconds >= 2500)
                            throw new Exception(item.Label + " 已启动，网址未完全匹配，请检查是否加载完成或发生跳转");
                    }
                    else if (item.IsFolder)
                        live = Plan.NewFolder(item, now, before);
                    else if (item.IsBrowser)
                        live = Plan.Match(item, now.Where(x => !before.Contains(x.H)));
                    else
                        live = Plan.Match(item, now);
                } while (live == null && elapsed.ElapsedMilliseconds < (item.HasFiles ? 45000 : 15000));

                if (live == null)
                    throw new Exception(item.IsWeChat ? WeChat.Failure() :
                        item.IsFolder ? "未检测到独立的新窗口，请检查资源管理器后重试" : "未能确认新窗口，请检查文件或应用");
                yield return true;
                var check = Scan();
                if (mixed || item.HasUrls)
                    BrowserTabs.Read(check.Where(item.Same), stop);
                var checkedAgain = mixed ? MatchMixed(check) :
                    item.IsBrowser || item.IsFolder ? check.SingleOrDefault(x => x.H == live.H && Plan.SameResource(item, x)) : Plan.Match(item, check);
                if (checkedAgain == null || checkedAgain.H != live.H || checkedAgain.Pid != live.Pid)
                    throw new Exception("启动后窗口发生变化，请重试");
                live = checkedAgain;
                unconfirmed.Remove(item);
            }

            if (!used.Add(live.H) || !Native.Valid(live))
                throw new Exception("目标已变化");
            if (item.IsFolder) waitingFolders.Remove(item.Path);
            if (stop.IsCancellationRequested)
                throw new Exception("已停止");
            if (item.HasFiles)
            {
                var app = designApps[item];
                DesignFiles.CheckOwner(item, live, app);
                DesignFiles.Restore(item, app, stop);
                scan = null;
                if (Plan.Match(item, Scan())?.H != live.H || !Native.Valid(live))
                    throw new Exception("打开文件后主窗口已变化，请重试");
            }
            if (item.IsWeChat && live.Mode != "最小化" && Previews.WeChatBlank(live) == true)
            {
                // 旧版可能留下已显示但 Qt 未绘制的外框。先等首帧，再由微信自己重新唤起。
                yield return true;
                if (!Native.Valid(live) || !Native.Visible(live.H)) throw new Exception(WeChat.Failure());
                Native.Read(live);
                // 已确认过空框后，仅凭一次取图超时不能认定恢复成功。
                if (live.Mode != "最小化" && Previews.WeChatBlank(live) != false)
                {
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
            if (item.Type == "PDF" && !string.Equals(Foxit.Current(live), item.Path, StringComparison.OrdinalIgnoreCase))
                throw new Exception("福昕当前文档已变化，请重试");
            Place(item, live);
            Native.Apply(live, item);
            result.Live[item] = live;
            if (item.Type == "Word")
                wordLayouts[item] = new WordLayout(item, live, s.Items, apps);
            if (item.Type != "Word" || wordLayouts[item].Navigate)
                OfficeWindows.RestorePosition(item, live, stop);
            if (item.Type == "Codex" && !opened)
                result.Notices[item] = "Codex 已打开，已复用现有窗口。";
            if (item.IsOffice)
            {
                // 工作表激活和启动末尾的自动布局可能重新展开窗口。只对同一文档纠正一次。
                yield return true;
                stop.ThrowIfCancellationRequested();
                var current = VerifiedWindow(item, live, Scan());
                if (item.Type == "Word") wordLayouts[item].Align(Scan(), d, stop);
                if (current != null && Native.Valid(live) && (item.Type != "Word" || Native.IsWindowEnabled(live.H)))
                {
                    if (current.Desktop != item.Desktop) Place(item, live);
                    if (current.Mode != item.Mode || !Native.Near(current.Normal, live.Expected.Value))
                        Native.Apply(live, item);
                }
            }
            if (item.IsWeChat && item.Mode != "最小化")
                Native.RefreshWeChat(live);
        }

        Schedule(tasks, stop, Recover, (item, error) =>
        {
            pendingFolders.Remove(item);
            if (error != null) result.Failed[item] = error;
        }, waiting =>
        {
            scan = null;
            if (waiting) stop.WaitHandle.WaitOne(320);
        });

        List<Item> Inspect(bool positions)
        {
            var windows = Native.Scan(d, readPosition: positions);
            if (result.Live.Keys.Any(x => x.HasUrls))
                BrowserTabs.Read(windows.Where(v => result.Live.Keys.Any(i => i.HasUrls && i.Same(v))), stop);
            return windows;
        }

        // 所有程序都已发出启动请求。等最后一批窗口完成初始布局，纠正后再排层序。
        if (result.Live.Count == 0) { result.Stopped = stop.IsCancellationRequested; return result; }
        Report("正在复核桌面和窗口位置…");
        if (stop.WaitHandle.WaitOne(420)) { result.Stopped = true; return result; }
        var verified = Inspect(false);
        for (int pass = 0; pass < 3; pass++)
        {
            bool repaired = false, newWordWindow = false;
            foreach (var i in tasks)
            {
                if (stop.IsCancellationRequested) { result.Stopped = true; return result; }
                // 末轮只补确认上一轮刚出现的 Word 副本。
                if (pass == 2 && (!wordLayouts.TryGetValue(i, out var late) || !late.Pending)) continue;
                if (!result.Live.TryGetValue(i, out var v)) continue;
                var current = VerifiedWindow(i, v, verified);
                if (current == null || !Native.Valid(v)) continue;
                try
                {
                    if (wordLayouts.TryGetValue(i, out var layout))
                    {
                        repaired |= layout.Align(verified, d, stop);
                        newWordWindow |= layout.Pending;
                    }
                    if (pass == 2) continue;
                    if (!Drifted(i, v, current)) continue;
                    if (i.HasFiles)
                    {
                        if (verified.Count(i.Same) != 1) continue;
                        DesignFiles.CheckOwner(i, current, designApps[i]);
                        DesignFiles.Verify(i, designApps[i]);
                    }
                    Place(i, v);
                    Native.Apply(v, i);
                    repaired = true;
                }
                catch (Exception e) { result.Failed[i] = e.Message; }
            }
            if (pass > 0 && !repaired && !newWordWindow) break;
            foreach (var group in s.Groups)
            {
                IntPtr front = IntPtr.Zero;
                foreach (var i in group.OrderBy(x => x.Z))
                {
                    if (stop.IsCancellationRequested) { result.Stopped = true; return result; }
                    if (i.Mode == "最小化" || !result.Live.TryGetValue(i, out var v) || !Native.Valid(v) ||
                        VerifiedWindow(i, v, verified) == null ||
                        i.Type == "Word" && !Native.IsWindowEnabled(v.H))
                        continue;
                    try
                    {
                        d.Guard(new[] { i.Desktop });
                        if (d.Of(v.H) != i.Desktop) continue;
                        if (front != IntPtr.Zero && Native.Order().IndexOf(v.H) < Native.Order().IndexOf(front))
                            Native.Stack(v.H, front);
                        front = v.H;
                    }
                    catch (Exception e) { result.Failed[i] = e.Message; }
                }
            }
            if (stop.WaitHandle.WaitOne(350)) { result.Stopped = true; return result; }
            verified = Inspect(true);
        }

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
                    var actual = VerifiedWindow(i, v, verified);
                    if (i.Type == "Word" && (actual == null || !Native.IsWindowEnabled(v.H)))
                        throw new Exception("无法确认 Word 原件。" + OfficeWait.WordPrompt);
                    if (actual == null)
                        throw new Exception(i.HasUrls ? i.Label + " 网址有变化或未连接" : "文件或应用未能确认");
                    if (i.HasFiles)
                    {
                        if (verified.Count(i.Same) != 1) throw new Exception("无法确认文件所属窗口");
                        if (!designApps.TryGetValue(i, out var app)) app = DesignFiles.Connect(i, actual, stop);
                        DesignFiles.CheckOwner(i, actual, app);
                        DesignFiles.Verify(i, app);
                    }
                    if (!Native.Valid(v)) throw new Exception("窗口已变化或无响应");
                    var desktop = d.Of(v.H);
                    int number = Array.IndexOf(ids, desktop) + 1;
                    if (desktop != i.Desktop)
                        throw new Exception(number > 0 ? $"窗口仍在桌面 {number}，请检查弹窗后重试" : "未能确认桌面");
                    bool checkPage = i.Type != "Word" || WordRecovery.CanNavigate(i, actual, verified);
                    if (wordLayouts.TryGetValue(i, out var layout))
                    {
                        var notice = layout.Verify(verified, d);
                        if (notice != null && !result.Failed.ContainsKey(i)) result.Notices[i] = notice;
                        checkPage = layout.Navigate;
                    }
                    if ((checkPage && i.WordPage > 0 && actual.WordPage != i.WordPage) ||
                        (i.SheetName != null && actual.SheetName != i.SheetName) ||
                        (i.SlideId > 0 ? actual.SlideId != i.SlideId : i.SlideNumber > 0 && actual.SlideNumber != i.SlideNumber))
                        throw new Exception("未能确认" + (i.Type == "Excel" ? "工作表「" + i.SheetName + "」" : i.Position ?? "原幻灯片"));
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
