using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Collections.Generic;

static class Checks
{
    static void Assert(bool ok, string what)
    {
        if (!ok)
            throw new Exception(what);
    }

    public static string Run(string mode, string root)
    {
        if (mode == "--startup-check") return StartupCheck.Run(root);
        if (mode == "--office-check")
            return OfficeCheck.Run(root);
        if (mode == "--multi-check")
        {
            var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["360ChromeX"] = "/360?x=1&y=2", ["msedge"] = "/edge?x=1&y=2"
            };
            string prefix = Environment.GetEnvironmentVariable("SNAP_TEST_PREFIX");
            var handles = Environment.GetEnvironmentVariable("SNAP_TEST_WINDOWS")?.Split(',');
            Assert(handles?.Length == 2 || handles?.Length == 3, "请用隔离浏览器脚本运行");
            bool two = handles.Length == 3 && handles.Any(value => Native.Title(new IntPtr(long.Parse(value))).StartsWith("快照示例二"));
            if (handles.Length == 3 && !two) expected.Add("chrome", "/chrome?x=1&y=2");
            var desktop = Guid.NewGuid();
            var windows = handles.Select(value =>
            {
                var h = new IntPtr(long.Parse(value));
                var sample = new Item { H = h, Pid = Native.Pid(h), Desktop = desktop, Number = 1 };
                using var process = System.Diagnostics.Process.GetProcessById(sample.Pid);
                Adapters.RememberWindow(sample, process);
                if (Native.Title(h).StartsWith("快照示例二"))
                {
                    sample.Desktop = Guid.NewGuid();
                    sample.Number = 2;
                }
                Assert(expected.ContainsKey(process.ProcessName) && Native.Title(h).StartsWith("快照示例") &&
                    Adapters.Resolve(sample, process.ProcessName, Native.Class(h)) && sample.IsBrowser &&
                    MainView.Choice(sample).IsChecked == true, "隔离浏览器窗口未能识别");
                Native.Read(sample);
                return sample;
            }).ToList();
            Assert(expected.Keys.All(id => windows.Count(i => id.Equals(i.Path, StringComparison.OrdinalIgnoreCase)) == (two && id == "360ChromeX" ? 2 : 1)),
                "浏览器窗口身份重复");
            BrowserTabs.Read(windows);
            var limited = windows.SingleOrDefault(i => i.Path.Equals("chrome", StringComparison.OrdinalIgnoreCase) && !i.HasUrls);
            if (limited != null) Assert(limited.WebNotice.StartsWith("未连接"), "Chrome 未能区分页面");
            foreach (var sample in windows.Where(i => i != limited))
                Assert(sample.Urls?.SequenceEqual(Native.Title(sample.H).StartsWith("快照示例二")
                    ? new[] { prefix + "/second/1", prefix + "/second/2#part" }
                    : new[] { prefix + expected[sample.Path], prefix + "/b#part" }) == true,
                    sample.Label + " 未取得对应的两个网址");
            // 保存前马上再查一次，覆盖短连接连续重开和扩展后台唤醒。
            var firstRead = windows.Select(i => i.Urls).ToArray();
            BrowserTabs.Read(windows);
            Assert(windows.Select((i, n) => i == limited || (i.HasUrls && i.Urls.SequenceEqual(firstRead[n]))).All(ok => ok),
                "再次核对网址不一致");
            var testStore = new Store(Path.Combine(root, Guid.NewGuid().ToString("N")));
            testStore.Save(new Snapshot { Name = "浏览器隔离验证", Items = windows });
            var copy = testStore.List().Single();
            Assert(copy.Items.Count == windows.Count && copy.Items.All(i => Plan.Match(i, windows)?.HasUrls == i.HasUrls),
                "隔离浏览器快照回读不一致");
            if (two)
            {
                var pair = windows.Where(i => i.Path.Equals("360ChromeX", StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert(pair.All(x => x.WindowToken != null) && pair[0].WindowToken != pair[1].WindowToken, "独立原窗标记");
                (pair[0].Desktop, pair[1].Desktop) = (pair[1].Desktop, pair[0].Desktop);
                foreach (var saved in copy.Items.Where(i => i.Same(pair[0])))
                {
                    var match = Plan.Instance(saved, copy.Items, windows.AsEnumerable().Reverse());
                    Assert(match != null && match.Desktop != saved.Desktop && match.WindowToken == saved.WindowToken,
                        "双 360 交换模拟桌面后应按网址找回");
                    saved.WindowToken = null;
                    Assert(Plan.Instance(saved, copy.Items, windows) == match, "双 360 旧记录应按网址找回");
                }
            }
            return "通过　同轮采集 360、Edge 同标题窗口，各两个网址，参数与锚点正确" +
                (two ? "，360 双窗口连续两次核对，交换模拟桌面并清除原窗标记后匹配正确" : windows.Count == 2 ? "" : limited != null ? "，Chrome 未自动连接，仅保留布局" : "，Chrome 双标签") +
                "，默认勾选、回读与匹配通过";
        }
        if (mode == "--auto-check")
        {
            // 隔离浏览器只接受本机测试网页。不输出窗口标题、地址或普通用户的浏览内容。
            for (int n = 0; n < 4; n++)
            {
                var sample = BrowserTabs.Receive();
                if (sample == null)
                    continue;
                foreach (var group in sample)
                {
                    if (group.urls.Length == 2 && Uri.TryCreate(group.urls[0], UriKind.Absolute, out var first) &&
                        first.Host == "127.0.0.1" && first.PathAndQuery == "/a?x=1&y=2" &&
                        group.urls[1] == first.GetLeftPart(UriPartial.Authority) + "/b#part" && group.title == "快照示例")
                        return "通过　" + group.Browser + " 临时配置、自动连接、两个本机标签及查询串和锚点";
                }
            }
            throw new Exception("隔离浏览器未返回预期双标签");
        }
        if (mode == "--tabs-check")
        {
            var groups = BrowserTabs.Receive();
            Assert(groups != null && groups.Any(g => g.title == "快照示例" &&
                g.urls.SequenceEqual(new[] { "https://snapshot.test/a?x=1&y=2", "https://snapshot.test/b#part" })), "扩展样例读取失败");
            return "通过　扩展配对、双标签网址顺序、参数与锚点";
        }
        if (mode == "--p1")
            return MoveCheck.Run();
        if (mode == "--fixture")
            return MoveCheck.Window();
        if (mode != "--check")
            throw new Exception("此验证模式未启用");
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var result = Regression(root, dir);
        // 只清理本轮成功验收的模拟数据，失败时保留现场。
        Directory.Delete(dir, true);
        return result;
    }

    static string Regression(string root, string dir)
    {
        var store = new Store(dir);
        var snap = new Snapshot
        {
            Name = "交叠测试"
        };
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        Item Add(int n, int z, string path, int x)
        {
            var r = new Rectangle(x, 10, 100, 80);
            var i = new Item
            {
                Number = n,
                Z = z,
                Desktop = ids[n - 1],
                Rect = r,
                Normal = r,
                Type = "Excel",
                Path = path,
                Mode = "普通"
            };
            snap.Items.Add(i);
            return i;
        }

        var front = Add(1, 0, @"D:\甲\数据.xlsx", 60);
        var time = new DateTime(2026, 3, 7, 9, 5, 0);
        var name = Plan.NewName(time, Array.Empty<string>());
        Assert(name == "03月07日 09:05" && Plan.NewName(time, new[] { name, name + " (2)" }) == name + " (3)", "名称与重名");
        var wx = new Item { Type = "应用", Path = "Weixin" };
        Assert(wx.CanOpen && wx.IsWeChat && !new Item { Type = "应用", Path = "WeChatAppEx" }.CanOpen, "微信旧记录与小程序");
        Item Browser() => new Item { Type = "应用", Path = "360ChromeX", Desktop = ids[0], Number = 1, Normal = front.Normal };
        var a = Browser();
        var b2 = Browser();
        b2.H = new IntPtr(2);
        Assert(a.CanOpen && !a.HasUrls && Adapters.Arguments(a) == "--new-window", "旧浏览器记录");
        Assert(MainView.ExtensionAddress(a.Path) == "chrome://extensions/" &&
            MainView.ExtensionAddress("msedge") == "edge://extensions/", "扩展管理地址");
        var reveal = MainView.SelectExtension();
        Assert(Path.GetFileName(reveal.FileName) == "explorer.exe" && reveal.Arguments == "/select,\"" +
            Browsers.Folder + "\"" && !reveal.UseShellExecute && Adapters.Arguments(wx) == "", "选中整个扩展目录与微信唤起参数");
        using (var gray = new Bitmap(480, 640))
        using (var painter = Graphics.FromImage(gray))
        {
            painter.Clear(Color.FromArgb(224, 224, 224));
            painter.DrawRectangle(Pens.DimGray, 0, 0, 479, 639);
            painter.FillRectangle(Brushes.Black, 0, 0, 480, 32);
            Assert(!Previews.HasContent(gray), "带标题栏的微信灰窗");
            painter.FillRectangle(Brushes.White, 12, 112, 95, 500);
            Assert(Previews.HasContent(gray), "微信内容区");
        }
        var failure = new Outcome();
        Assert(!failure.Issues().Any(), "正常完成无提示");
        failure.Failed[a] = "未确认位置";
        Assert(failure.Issues().Single().Contains("桌面 1") && failure.Issues().Single().Contains("未确认位置"),
            "黄框包含桌面和原因");
        failure.Stopped = true;
        Assert(!failure.Issues().Any() && new Outcome { WeChatUnverified = true }.Issues().Any(), "停止静默，核验不足就地提示");
        var child = new Item { Type = "应用", Path = "WeChatAppEx" };
        Assert(!MainView.Choice(child).IsEnabled && child.Hint == "无法存快照" &&
            a.Hint == "仅窗口无网址", "子窗禁选及旧记录、浏览器文案");
        var ps = new Item { Type = "应用", Path = "Photoshop" };
        Assert(Plan.Selectable(ps) && !ps.CanOpen && Plan.Instance(ps, new[] { ps }, new[] { ps }) == ps, "普通应用可复用但不补开");
        var harness = new Item { Type = "应用", Path = "DeepSeek Harness" };
        Assert(harness.IsHarness && !harness.CanOpen && Native.HiddenHarness(harness) == null &&
            Native.HiddenHarness(ps) == null, "无原窗标识或其他应用不得唤起");
        var area = new Rectangle(0, 60, 2880, 1740);
        var off = new Item { Normal = new Rectangle(1718, -95, 1274, 1231), WorkArea = area };
        Assert(Native.Target(off, area, new[] { area }) == new Rectangle(1718, 60, 1274, 1231), "顶栏越界只修正纵坐标");
        Assert(Native.Target(off, area, new[] { area, new Rectangle(0, -1800, 2880, 1800) }) == off.Normal, "上方副屏保留负坐标");
        var groupsForTest = new[] {
            new BrowserTabs.Group { Browser = "360ChromeX", title = "甲", urls = new[] { "https://example.org/Ab", "https://example.org/?q=1&b=2" }, total = 2 },
            new BrowserTabs.Group { Browser = "360ChromeX", title = "乙", urls = new[] { "https://example.org/ab" }, total = 1 }
        };
        BrowserTabs.Assign(new[] { a, b2 }, groupsForTest, h => h == IntPtr.Zero ? "甲 - 360" : "乙 - 360");
        var choices = new[] { wx, a, b2, new Item { Type = "应用", Path = "未知程序" } };
        Assert(choices.All(Plan.Selectable) && Plan.Selectable(front) &&
            Plan.Selectable(new Item { Type = "文件夹" }) && !Plan.Selectable(new Item { Type = "未识别" }),
            "新建与覆盖全选，含仅复用应用");
        foreach (var i in choices.Concat(new[] { front, new Item { Type = "文件夹", Path = @"X:\资料" } }))
        {
            var cb = MainView.Choice(i);
            Assert(cb.IsEnabled && cb.IsChecked == true, "编辑窗口默认全选");
        }
        var invalid = MainView.Choice(new Item { Type = "未识别", Path = "Word（未保存）" });
        Assert(!invalid.IsEnabled && invalid.IsChecked == false, "未识别项不可选");
        var all = new System.Windows.Controls.CheckBox();
        var count = new System.Windows.Controls.TextBlock();
        var pendingBrowser = Browser();
        var webChoice = MainView.Choice(pendingBrowser);
        var appChoice = MainView.Choice(choices.Last());
        MainView.BindSelection(new[] { webChoice, appChoice, invalid }, all, count);
        Assert(all.IsChecked == true && count.Text.StartsWith("已选 2 / 2"), "仅可选项目计入全选");
        webChoice.IsChecked = false;
        MainView.UpdateBrowserChoice(webChoice, pendingBrowser, a);
        Assert(all.IsChecked == null && webChoice.IsChecked == false && pendingBrowser.HasUrls &&
            count.Text.StartsWith("已选 1 / 2"), "异步返回网址保留手动选择");
        void ClickAll() => all.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        ClickAll();
        Assert(webChoice.IsChecked == true && all.IsChecked == true && invalid.IsChecked == false, "半选后一键全选");
        ClickAll();
        Assert(webChoice.IsChecked == false && appChoice.IsChecked == false && all.IsChecked == false, "一键清空");
        ClickAll();
        Assert(all.IsChecked == true && invalid.IsChecked == false, "清空后重新全选");
        Assert(Adapters.Allowed("Word", @"X:\甲.docx") && Adapters.Allowed("Excel", @"C:\乙.xlsb") &&
            Adapters.Allowed("PPT", @"X:\丙.pptx") && !Adapters.Allowed("Word", "文档1") &&
            !Adapters.Allowed("Excel", "Book1.xlsx") && !Adapters.Allowed("PPT", @"C:\丙.exe") &&
            OfficeWindows.Unique(new[] { @"X:\甲.docx", @"Y:\甲.docx" }) == null, "Office 路径约束");
        var edge = new Item { Type = "应用", Path = "msedge", Desktop = ids[0], Number = 1, Normal = front.Normal };
        var chrome = new Item { Type = "应用", Path = "chrome", Desktop = ids[0], Number = 1, Normal = front.Normal };
        var mixed = new[] { edge, chrome };
        var edgePages = new BrowserTabs.Group { Browser = "MSEDGE", title = "甲", urls = new[] { "https://example.org/edge" }, total = 1 };
        var chromePages = new BrowserTabs.Group { Browser = "chrome", title = "甲", urls = new[] { "https://example.org/chrome" }, total = 1 };
        BrowserTabs.Assign(mixed, new[] { chromePages, edgePages }, h => "甲 - 示例");
        Assert(edge.Urls.Single() == edgePages.urls[0] && chrome.Urls.Single() == chromePages.urls[0] &&
            !edge.Same(chrome) && Adapters.Arguments(edge).Contains("--new-window") &&
            Adapters.Arguments(chrome).Contains(chrome.Urls[0]) && !Browsers.Supports(@"D:\chrome.exe"),
            "同标题跨浏览器隔离与启动");
        var browserStore = new Store(Path.Combine(dir, "多浏览器"));
        browserStore.Save(new Snapshot { Name = "多浏览器", Items = mixed.ToList() });
        var savedBrowsers = browserStore.List().Single().Items;
        Assert(mixed.All(i => Plan.Match(i, savedBrowsers) != null), "多浏览器回读");
        var layout = new Item { Type = "应用", Path = "msedge" };
        var pageOnly = new[] { edge };
        var together = new List<Item> { layout, edge };
        var blankWindow = new Item { Type = "应用", Path = "msedge", H = new IntPtr(5), Urls = Array.Empty<string>() };
        var assigned = new Dictionary<Item, Item> { [edge] = edge };
        Assert(!together.Any(i => Plan.Duplicate(i, together)) &&
            Plan.Duplicate(edge, new[] { edge, edge }) && Plan.Duplicate(layout, new[] { layout, layout }),
            "仅布局与网址窗分开判重");
        Assert(Plan.MatchLayout(layout, pageOnly, assigned, new() { blankWindow, chrome, edge }) == blankWindow &&
            Plan.MatchLayout(layout, pageOnly, assigned, new() { edge }) == null, "仅布局窗复用及缺失");
        Assert(!Plan.Diff(new Snapshot { Items = new() { edge, layout } }, together).Contains("标签变化"),
            "同一浏览器混合记录换序");
        void RefuseLayout(params Item[] windows)
        {
            try { Plan.MatchLayout(layout, pageOnly, assigned, windows.ToList()); }
            catch (Exception) { return; }
            throw new Exception("仅布局窗口误配");
        }
        RefuseLayout(blankWindow);
        RefuseLayout(edge, layout);
        RefuseLayout(edge, blankWindow, blankWindow);
        RefuseLayout(edge, new Item { Type = "应用", Path = "msedge", H = new IntPtr(6), Urls = chrome.Urls });
        assigned.Clear();
        RefuseLayout(edge, blankWindow);
        BrowserTabs.Assign(mixed, new[] { chromePages }, h => "甲 - 示例");
        Assert(!edge.HasUrls && chrome.HasUrls, "一个浏览器断连不影响其他浏览器");
        var reordered = Browser();
        reordered.Urls = a.Urls.Reverse().ToArray();
        Assert(Plan.Match(a, new[] { b2, reordered }) == reordered, "重排后复用");
        reordered.Urls = new[] { a.Urls[0], a.Urls[0] };
        Assert(!Plan.SameResource(a, reordered), "重复标签次数");
        Assert(Plan.Match(a, new[] { b2, a }) == a && Adapters.Arguments(a) == "--new-window \"https://example.org/Ab\" \"https://example.org/?q=1&b=2\"", "按窗口匹配与启动参数");
        Assert(new[] { "file:///C:/", "javascript:0", "https://user:pass@a.test/", "https://a.test/\" --flag", "https://a.test/\n", "--app" }.All(u => !Plan.SafeUrl(u)), "网址过滤");
        var webStore = new Store(Path.Combine(dir, "网址"));
        webStore.Save(new Snapshot { Name = "网址", Items = new List<Item> { a, b2 } });
        Assert(webStore.List().Single().Items[0].Urls.SequenceEqual(a.Urls), "网址单文件往返");
        BrowserTabs.Assign(new[] { a, b2 }, groupsForTest, h => "甲 - 360");
        Assert(!a.HasUrls && !b2.HasUrls, "同标题不猜测");
        a.Rect = new Rectangle(0, 0, 800, 600);
        b2.Rect = new Rectangle(820, 0, 800, 600);
        var sameTitle = new[] {
            new BrowserTabs.Group { Browser = a.Path, title = "甲", urls = new[] { "https://example.org/2" }, total = 1, left = 820, top = 0, state = "normal", width = 800, height = 600 },
            new BrowserTabs.Group { Browser = a.Path, title = "甲", urls = new[] { "https://example.org/1" }, total = 1, width = 800, height = 600 }
        };
        BrowserTabs.Assign(new[] { a, b2 }, sameTitle, h => "甲 - 360");
        Assert(a.Urls.Single().EndsWith("/1") && b2.Urls.Single().EndsWith("/2"), "同标题按唯一位置配对");
        b2.Rect = a.Rect;
        BrowserTabs.Assign(new[] { a, b2 }, sameTitle, h => "甲 - 360");
        Assert(!a.HasUrls && !b2.HasUrls, "同标题重叠拒绝误配");
        sameTitle[1].urls = sameTitle[0].urls;
        sameTitle[0].left = 0;
        BrowserTabs.Assign(new[] { a, b2 }, sameTitle, h => "甲 - 360");
        Assert(a.HasUrls && b2.HasUrls && a.Urls.SequenceEqual(b2.Urls), "同标题重叠但整组网址相同");
        BrowserTabs.Assign(new[] { a }, sameTitle, h => "甲 - 360");
        Assert(!a.HasUrls, "同组网址窗口数量不符不猜");
        BrowserTabs.Assign(new[] { a }, null, h => "", new HashSet<string> { a.Path });
        Assert(!a.HasUrls && a.Hint == "仅窗口无网址" && a.WebNotice.Contains("重新加载"), "扩展配对失败提示");
        BrowserTabs.Assign(new[] { a }, null, h => "", new HashSet<string> { "msedge" });
        Assert(!a.HasUrls && a.WebNotice.Contains("Edge") && a.WebNotice.Contains("360"), "插件装在其他浏览器");
        var back = Add(1, 1, @"D:\乙\数据.xlsx", 0);
        Add(3, 2, "测试三", 12);
        Assert(snap.Groups.Select(g => g.First().Number).SequenceEqual(new[] { 1, 3 }), "桌面序号");
        Add(2, 3, "测试二", 12);
        Assert(snap.Groups.Count() == 3, "三桌面");
        Add(4, 4, "测试四", 12);
        Assert(Plan.Match(front, new[] { back, front }) == front, "同名文档");
        bool skipped = false;
        try
        {
            Plan.Match(front, new[] { front, front });
        }
        catch
        {
            skipped = true;
        }

        Assert(skipped, "歧义");
        Assert(Plan.Fit(new Rectangle(-1600, 0, 800, 800), new Rectangle(-1600, 0, 1600, 800), new Rectangle(0, 0, 1200, 600)) == new Rectangle(0, 0, 600, 600), "负坐标屏幕调整");
        var screen = new Rectangle(0, 0, 200, 100);
        Bitmap Fake(Item i)
        {
            var b = new Bitmap(100, 80);
            using var g = Graphics.FromImage(b);
            g.Clear(i == front ? Color.Red : Color.Blue);
            return b;
        }

        var pic = Previews.Render(new[] { front, back }, screen, Fake);
        using (var b = new Bitmap(new MemoryStream(pic.Image)))
        {
            Assert(b.GetPixel(400, 180).R == 255 && b.GetPixel(80, 180).B == 255, "叠放前后顺序");
        }

        front.Mode = "最小化";
        using (var b = new Bitmap(new MemoryStream(Previews.Render(new[] { front, back }, screen, Fake).Image)))
            Assert(b.GetPixel(400, 180).B == 255, "最小化");
        front.Mode = "普通";
        Assert(Previews.Render(new[] { front }, screen, i => null).Image == null, "缺图");
        var range = new Rectangle(-40, -10, 200, 100);
        using (var shot = new Bitmap(200, 100))
        using (var wall = new Bitmap(200, 100))
        {
            using (var g = Graphics.FromImage(shot))
            {
                g.Clear(Color.Magenta);
                g.FillRectangle(Brushes.Gold, 0, 0, 200, 12);
            }
            using (var g = Graphics.FromImage(wall))
                g.Clear(Color.Green);
            var preview = Previews.Render(new[] { front, back }, range, Fake,
                shot, new[] { new Rectangle(-40, -10, 200, 12) }, wall);
            using var image = new Bitmap(new MemoryStream(preview.Image));
            Assert(preview.Composite && preview.Full && image.Size == shot.Size &&
                image.GetPixel(0, 0).ToArgb() == Color.Gold.ToArgb() &&
                image.GetPixel(199, 11).ToArgb() == Color.Gold.ToArgb() &&
                image.GetPixel(1, 99).ToArgb() == Color.Green.ToArgb() &&
                image.GetPixel(170, 50).ToArgb() == Color.Red.ToArgb(), "负坐标顶栏与背景");
            var fullStore = new Store(Path.Combine(dir, "整屏"));
            var icon = AppIcons.Read(front);
            Assert(icon?.Length > 0, "文档图标");
            front.Icon = icon;
            fullStore.Save(new Snapshot { Name = "整屏", Images = new List<Preview> { preview }, Items = new List<Item> { front } });
            var copy = fullStore.List().Single();
            Assert(copy.Images[0].Image.SequenceEqual(preview.Image) && copy.Items[0].Icon.SequenceEqual(icon), "整屏图标单文件往返");
        }
        snap.Images.Add(pic);
        store.Save(snap);
        var restored = store.List().Single();
        Assert(restored.Error == null && restored.Groups.Count() == 4 && restored.Items.First().Rect == front.Rect && restored.Images[0].Image.SequenceEqual(pic.Image), "单文件往返 " + restored.Error);
        restored.Images.Clear();
        restored.Items.RemoveAt(0);
        store.Save(restored);
        Assert(store.HasBackup(restored.Id) && store.List().Single().Images.Count == 0, "覆盖与关闭截图");
        store.Undo(restored);
        Assert(store.List().Single().Items.Count == 5 && store.List().Single().Images.Count == 1, "还原");
        var stale = false;
        try
        {
            store.Save(restored);
        }
        catch
        {
            stale = true;
        }

        Assert(stale, "旧版本写入");
        var live = store.List().Single();
        var saved = live.Saved;
        var backup = store.BackupOf(live.Id);
        var previous = File.ReadAllBytes(backup);
        var other = new Snapshot { Name = "Other", Items = live.Items };
        store.Save(other);
        store.Configure(live.Id);
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (Exception) { return; }
            throw new Exception(reason);
        }
        Reject(() => store.Rename(live, "  "), "不允许空白名称");
        Reject(() => store.Rename(live, " other "), "不允许重名");
        store.Rename(live, " 新名称 ");
        Reject(() => store.Rename(restored, "过期"), "不允许过期改名");
        Reject(() => store.Delete(restored), "不允许过期删除");
        var reopened = new Store(dir);
        var renamed = reopened.List().Single(s => s.Id == live.Id);
        Assert(renamed.Name == "新名称" && renamed.Saved == saved && renamed.Revision == live.Revision &&
            reopened.Settings.Startup == live.Id && renamed.Images.Single().Image.SequenceEqual(pic.Image) &&
            File.ReadAllBytes(backup).SequenceEqual(previous), "改名保留内容、备份和启动授权");
        reopened.Delete(other);
        Assert(reopened.Settings.Startup == live.Id && reopened.List().Single().Id == live.Id, "删除非启动项");
        reopened.Delete(renamed);
        var empty = new Store(dir);
        Assert(!empty.List().Any() && empty.Settings.Startup == Guid.Empty && empty.Notice == null &&
            !File.Exists(backup) && !Directory.Exists(Path.Combine(dir, Store.Folder, "已删除")) &&
            !File.Exists(Path.Combine(dir, Store.Local, "settings.json")), "删除及启动设置清理");

        File.WriteAllText(Path.Combine(dir, Store.Folder, Guid.NewGuid().ToString("N") + ".snap"), "损坏");
        Assert(store.List().Count(x => x.Error != null) == 1, "隔离损坏记录");
        Assert(MainView.CaptureModes(false).SequenceEqual(new[] { "完整桌面", "只截勾选窗口", "不保存截图" }) &&
            MainView.CaptureModes(true).First() == "当前桌面", "截图三选项");
        const string pdfPath = @"D:\甲\笔记.pdf", pdfTitle = "笔记.pdf - 福昕高级PDF编辑器";
        var pdf = new Item { Type = "PDF", Path = pdfPath, Desktop = ids[0], Number = 1, Normal = front.Normal };
        var otherPdf = new Item { Type = "PDF", Path = @"D:\乙\笔记.pdf" };
        var oldFoxit = new Item { Type = "应用", Path = Foxit.App };
        Assert(Foxit.Match(pdfTitle, new[] { @"D:\另一个.pdf", pdfPath, pdfPath }) == pdfPath &&
            Foxit.Match(pdfTitle, new[] { pdfPath, otherPdf.Path }) == null &&
            Foxit.Match(pdfTitle, new[] { @"\\共享\笔记.pdf" }) == null &&
            !Adapters.Allowed("PDF", @"D:\甲\笔记.pdf.exe") && !Adapters.Allowed("PDF", @"D:\文件:笔记.pdf") &&
            !Foxit.NeedsSeparateWindow(new[] { edge }) && Foxit.NeedsSeparateWindow(new[] { otherPdf }) &&
            Foxit.NeedsSeparateWindow(new[] { oldFoxit }) &&
            oldFoxit.Hint == "需手动打开" && !oldFoxit.CanOpen && Plan.Match(oldFoxit, new[] { pdf }) == pdf &&
            Plan.Match(pdf, new[] { otherPdf, oldFoxit }) == null, "福昕路径核对和布局兼容");
        var pdfStore = new Store(Path.Combine(dir, "PDF验证"));
        pdfStore.Save(new Snapshot { Name = "PDF", Items = { pdf } });
        var doc = pdfStore.List().Single().Items.Single();
        Assert(doc.CanOpen && doc.Position == null && Plan.Match(doc, new[] { otherPdf, pdf }) == pdf,
            "福昕文件回读及同名核对");
        DesignCheck.Run(dir, Assert);
        DesktopCheck.Run(Assert);
        PortableCheck.Run(dir, snap, Assert);
        RecoveryCheck.Run(dir, Assert);
        VisualCheck.Run(root, dir);
        return "通过　编辑后冷启动、切换、关窗与坏备份、按名存盘、旧编号迁移、重名和重复副本保护、PS、CAD、AI 多文件模拟及回读、移除单行、指定桌面批量追加与整批撤销、360 账号配置、截图三选项、福昕路径与歧义拒绝、旧布局和 PDF 回读、免密钥存取、旧快照与配对转换、启动授权核对、桌面按需补建与编号归位、Data 与配对迁移、同标题按位置核对、Win10/11 接口分支与兼容模式保护、仅快照迁移、辅助文件分离、删空重启、无升级压缩包、启动指定与取消、交接跳过、桌面重绑、标题栏图标、三路并行与资源互斥、取消与失败隔离、旧版页表兼容、隐藏表拒绝、同路径双文件夹分配与补开、重试保留成功窗、有道启动限制、微信隐藏主窗与唤起回退、绘制重试、单窗预览、微信进程分流、旧开关忽略、扩展目录和脚本自修复、恢复黄框、标题栏越界、子窗禁选、普通应用复用、PPT 调序和删页、双 Codex、全选控件、Office 路径、多浏览器同标题与断连隔离、顶栏与负坐标背景、图标、微信灰窗识别、扩展文件夹选中参数、改名保留备份、删除和启动目标联动、默认名称与重名、微信与浏览器旧记录、分窗口网址匹配、网址过滤与保存、启动参数、灰底绿字标签、界面离屏渲染、副屏缩放、桌面 1/3、三桌面、四桌面、同名区分、歧义拒绝、遮挡像素、最小化、缺图、单文件往返、覆盖、关闭截图、还原、过期写入和坏记录隔离";
    }
}
