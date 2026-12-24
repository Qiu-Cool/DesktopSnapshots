using System;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

[DataContract]
class Item
{
    [DataMember]
    public Guid Desktop;
    [DataMember]
    public int Number, Z;
    [DataMember]
    public string Type, Path, Mode;
    [DataMember]
    public Rectangle Rect, Normal, WorkArea;
    [DataMember]
    public string Display;
    [DataMember(EmitDefaultValue = false)]
    public string[] Urls;
    [DataMember(EmitDefaultValue = false)]
    public string[] Files;
    [DataMember(EmitDefaultValue = false)]
    public string ActiveFile;
    [DataMember(EmitDefaultValue = false)]
    public int SkippedFiles;
    public bool IsDesign => Type == "应用" && DesignFiles.ProgId(Path) != null;
    public bool HasFiles => IsDesign && Files?.Length > 0;
    public bool IsBrowser => Type == "应用" && Browsers.Supports(Path);
    public bool IsWeChat => Type == "应用" && (string.Equals(Path, "Weixin", StringComparison.OrdinalIgnoreCase) || string.Equals(Path, "WeChat", StringComparison.OrdinalIgnoreCase));
    public bool HasUrls => IsBrowser && Urls?.Length > 0;
    [DataMember(EmitDefaultValue = false)]
    public byte[] Icon;
    [DataMember(EmitDefaultValue = false)]
    public int SlideId, SlideNumber;
    [DataMember(EmitDefaultValue = false)]
    public int WordPage;
    [DataMember(EmitDefaultValue = false)]
    public string SheetName;
    public string Position => Type == "Excel" ? SheetName :
        Type == "Word" && WordPage > 0 ? "第 " + WordPage + " 页" :
        Type == "PPT" && SlideNumber > 0 ? "第 " + SlideNumber + " 页" : null;
    [DataMember(EmitDefaultValue = false)]
    public string Thumbnail, WindowToken;
    public bool IsYoudao => Type == "应用" && Path == "有道云笔记";
    public bool IsHarness => Type == "应用" && string.Equals(Path, "DeepSeek Harness", StringComparison.OrdinalIgnoreCase);
    public bool IsFolder => Type == "文件夹";
    public bool IsOffice => Type == "PPT" || Type == "Excel" || Type == "Word";
    public bool IsCockpit => Type == "应用" && string.Equals(Path, "cockpit-tools", StringComparison.OrdinalIgnoreCase);
    public string WebNotice, PickerTitle;
    // 仅本轮扫描，保留 Word 恢复窗口的关联信息，不作为启动路径。
    public string WordRecoveryName;
    public bool WordBlocked;
    public bool UnsupportedChild => Type == "应用" && string.Equals(Path, "WeChatAppEx", StringComparison.OrdinalIgnoreCase);
    public string BrowserSummary => HasUrls ? Urls.Length + " 个网址" : "仅窗口无网址";
    public string Hint => IsDesign ? (HasFiles ? Files.Length + " 个文件" : "仅窗口，需手动打开") +
        (SkippedFiles > 0 ? "，跳过 " + SkippedFiles + " 个" : "") : IsBrowser ? (WebNotice == "正在读取网址…" || HasUrls ? WebNotice ?? BrowserSummary : BrowserSummary) : IsWeChat ? "仅恢复主窗口" : UnsupportedChild ? "无法存快照" : CanOpen ? "" : "需手动打开";
    public IntPtr H;
    public int Pid;
    public Rectangle? Expected;
    public string Key => Type + "|" + Path;
    public string Label => IsDesign ? DesignFiles.Name(Path) : IsBrowser ? Browsers.Name(Path) : IsWeChat ? "微信" : System.IO.Path.GetFileName(Path.TrimEnd('\\'))is string s && s.Length > 0 ? s : Path;

    public bool FoxitLayout => Type == "应用" && string.Equals(Path, Foxit.App, StringComparison.OrdinalIgnoreCase);
    public bool Same(Item b) => (IsWeChat && b.IsWeChat) || string.Equals(Key, b.Key, StringComparison.OrdinalIgnoreCase);
    public bool CanOpen => HasFiles || Type == "PDF" || IsYoudao || IsCockpit || IsWeChat || IsBrowser || IsFolder || Type == "Word" || Type == "Excel" || Type == "PPT" || Type == "Codex";
    public string Detail => "桌面 " + Number + "    " + Type + "    " + Path + (Hint.Length == 0 ? "" : " · " + Hint);

    public Item OnDesktop(int number, Guid desktop, int z)
    {
        var copy = (Item)MemberwiseClone();
        copy.Number = number;
        copy.Desktop = desktop;
        copy.Z = z;
        return copy;
    }
}

[DataContract]
class Preview
{
    [DataMember]
    public Guid Desktop;
    // 旧快照的图像是 JSON 数字数组。全屏 PNG 改用紧凑字符串，避免逐像素解析大数组。
    [DataMember(Name = "Image", EmitDefaultValue = false)]
    byte[] LegacyImage { get => Full ? null : Image; set => Image = value; }
    [DataMember(EmitDefaultValue = false)]
    string Png
    {
        get => Full && Image != null ? Convert.ToBase64String(Image) : null;
        set => Image = value == null ? null : Convert.FromBase64String(value);
    }
    public byte[] Image;
    [DataMember]
    public string Note;
    [DataMember(EmitDefaultValue = false)]
    public bool Full, Composite, Individual;
}

[DataContract]
class Snapshot
{
    [DataMember]
    public Guid Id = Guid.NewGuid();
    [DataMember]
    public int Version = 1, Revision;
    [DataMember(EmitDefaultValue = false)]
    public int DesktopCount;
    // 沿用旧字段名，旧移除记录的新增行数默认为零。
    [DataMember(Name = "RemovalRevision", EmitDefaultValue = false)]
    public int EditRevision;
    [DataMember(EmitDefaultValue = false)]
    public int AddedCount;
    [DataMember]
    public string Name;
    [DataMember]
    public List<Item> Items = new();
    [DataMember]
    public DateTime Saved;
    [DataMember]
    public List<Preview> Images = new();
    public IEnumerable<IGrouping<Guid, Item>> Groups => Items.GroupBy(i => i.Desktop).OrderBy(g => g.First().Number);
    public string Info => Groups.Count() + " 个桌面 · " + Items.Count + " 个窗口";

    public Snapshot Without(Item target)
    {
        var next = (Snapshot)MemberwiseClone();
        next.Items = Items.ToList();
        if (Items.Count <= 1 || !next.Items.Remove(target))
            throw new Exception("快照至少保留一个窗口，请检查所选条目。");
        if (!next.Items.Any(i => i.Desktop == target.Desktop))
            next.Images = Images.Where(p => p.Desktop != target.Desktop).ToList();
        next.EditRevision = Revision;
        next.AddedCount = 0;
        return next;
    }

    public Item Recorded(Item live) => Items.FirstOrDefault(i => i.Same(live) &&
        (live.IsWeChat || !string.IsNullOrEmpty(live.WindowToken) && live.WindowToken == i.WindowToken));

    public Snapshot AppendWindows(List<Item> selected, int number, Guid liveDesktop)
    {
        if (selected.Count == 0 || selected.Count + Items.Count > 512)
            throw new Exception("请至少选择一个窗口，每份快照最多保存 512 个窗口。");
        int required = Restore.Required(this);
        if (number < 1 || number > required && !Desktops.Ordinary(liveDesktop))
            throw new Exception("目标桌面已变化，请重新检测。");
        // 桌面重排过时，当前编号对应的标识可能已经被旧快照的其他组占用。
        var group = Items.Where(i => i.Number == number).ToList();
        Guid id = group.FirstOrDefault()?.Desktop ?? liveDesktop;
        if (group.Count == 0 && (!Desktops.Ordinary(id) || Items.Any(i => i.Desktop == id)))
            id = Guid.NewGuid();
        var next = (Snapshot)MemberwiseClone();
        next.Items = Items.ToList();
        int z = group.Select(i => i.Z).DefaultIfEmpty(-1).Max();
        foreach (var item in selected.OrderBy(i => i.Z))
        {
            if (!Plan.Selectable(item) || next.Recorded(item) != null)
                throw new Exception(item.Label + " 无法添加或已在快照中，请重新检测。");
            next.Items.Add(item.OnDesktop(number, id, checked(++z)));
        }
        next.DesktopCount = Math.Max(DesktopCount, number);
        next.EditRevision = Revision;
        next.AddedCount = selected.Count;
        next.Validate();
        return next;
    }

    public Snapshot RestoreItems(Snapshot previous)
    {
        var next = (Snapshot)MemberwiseClone();
        next.Items = previous.Items;
        next.Images = previous.Images;
        next.DesktopCount = previous.DesktopCount;
        next.EditRevision = 0;
        next.AddedCount = 0;
        return next;
    }

    public string Error;
    public void Validate()
    {
        if (Version != 1 || Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Items == null || Items.Count < 1 || Items.Count > 512)
            throw new Exception("快照损坏或版本不支持");
        foreach (var i in Items)
            if (!DesignFiles.Valid(i) || i.Desktop == Guid.Empty || i.Number < 1 || string.IsNullOrEmpty(i.Path) || i.Normal.Width <= 0 || i.Normal.Height <= 0 ||
                (i.Urls != null && (!i.IsBrowser || i.Urls.Any(u => !Plan.SafeUrl(u)))))
                throw new Exception("无效窗口数据");
        Images ??= new();
    }
}

static class Plan
{
    public static bool SafeUrl(string value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 31000 &&
        !value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '"' || c == '\\') &&
        Uri.TryCreate(value, UriKind.Absolute, out var u) &&
        (u.Scheme == "https" || u.Scheme == "http") && u.Host.Length > 0 && u.UserInfo.Length == 0;

    public static string NewName(DateTime local, IEnumerable<string> names)
    {
        string stem = local.ToString("MM月dd日 HH':'mm", System.Globalization.CultureInfo.InvariantCulture);
        var taken = new HashSet<string>(names);
        var name = stem;
        for (int n = 2; taken.Contains(name); n++)
            name = stem + " (" + n + ")";
        return name;
    }

    // 标签移动不影响复用。重复网址仍按次数比较，路径和查询串区分大小写。
    public static bool SameResource(Item saved, Item live)
    {
        // 旧版福昕记录只有程序标识，允许继续按窗口恢复。文件记录始终要求路径一致。
        if (saved.FoxitLayout && live.Type == "PDF") return true;
        if (!saved.Same(live))
            return false;
        if (!saved.HasUrls)
            return true;
        if (!live.HasUrls || saved.Urls.Length != live.Urls.Length)
            return false;
        return saved.Urls.OrderBy(u => u, StringComparer.Ordinal)
            .SequenceEqual(live.Urls.OrderBy(u => u, StringComparer.Ordinal));
    }

    public static bool Selectable(Item item) => item.Type != "未识别" && !item.UnsupportedChild;

    public static bool Duplicate(Item item, IEnumerable<Item> saved) =>
        saved.Count(x => x.HasUrls == item.HasUrls && SameResource(item, x)) > 1;

    // 先按完整路径或网址组限定候选。每一步同时为其他桌面保留窗口，避免先处理的条目抢走原窗。
    public static Item Instance(Item item, IEnumerable<Item> pending, IEnumerable<Item> available, bool multipleLayouts = false)
    {
        var needs = pending.Where(x => x.HasUrls == item.HasUrls && SameResource(item, x)).ToList();
        var windows = available.Where(x => SameResource(item, x)).ToList();
        if (!needs.Contains(item)) throw new Exception("该条目已处理");
        if (windows.Count == 0) return null;
        bool multiple = multipleLayouts || needs.Count > 1 || windows.Count > 1;
        Item Reserve(Func<Item, Item, bool> matches)
        {
            foreach (var need in needs.ToArray())
            {
                var choices = windows.Where(w => matches(need, w)).Take(2).ToArray();
                if (choices.Length != 1 || needs.Count(n => matches(n, choices[0])) != 1) continue;
                if (need == item) return choices[0];
                windows.Remove(choices[0]);
                needs.Remove(need);
            }
            return null;
        }
        var original = Reserve((n, w) => !string.IsNullOrEmpty(n.WindowToken) && n.WindowToken == w.WindowToken);
        if (original != null) return original;
        var local = Reserve((n, w) => n.Desktop == w.Desktop);
        if (local != null) return local;
        if (windows.Count == 0) return null;
        if (windows.Count == 1 && needs.Count == 1 && (!multiple || item.HasUrls || item.Type != "应用"))
            return windows[0];
        throw new Exception("同一程序有多个窗口，无法确定归属，请将对应窗口放回原桌面后重试");
    }

    // 新快照优先锁定仍然存活的原窗。旧记录只描述布局，按桌面、状态、矩形分配。
    public static Dictionary<Item, Item> CodexWindows(IEnumerable<Item> saved, IEnumerable<Item> live)
    {
        return PairWindows(saved.Where(i => i.Type == "Codex"), live.Where(i => i.Type == "Codex"));
    }

    public static Item FolderWindow(Item item, IEnumerable<Item> pending, IEnumerable<Item> available)
    {
        var needs = pending.Where(item.Same).ToList();
        var candidates = available.Where(item.Same).ToList();
        var pairs = PairWindows(needs, candidates);
        if (pairs.TryGetValue(item, out var existing)) return existing;
        if (pairs.Count < candidates.Count)
            throw new Exception("同路径的文件夹窗口过多，无法确定要移动哪一扇");
        return null;
    }

    public static Item NewFolder(Item item, IEnumerable<Item> live, HashSet<IntPtr> before) =>
        Match(item, live.Where(x => !before.Contains(x.H)));

    static Dictionary<Item, Item> PairWindows(IEnumerable<Item> saved, IEnumerable<Item> live)
    {
        var needs = saved.OrderBy(i => i.Z).ToList();
        var available = live.OrderBy(i => i.Z).ToList();
        var result = new Dictionary<Item, Item>();
        void Pair(Item i, Item v)
        {
            result.Add(i, v);
            needs.Remove(i);
            available.Remove(v);
        }
        foreach (var i in needs.ToArray())
        {
            var exact = available.FirstOrDefault(v => i.WindowToken != null && i.WindowToken == v.WindowToken);
            if (exact != null) Pair(i, exact);
        }
        while (needs.Count > 0 && available.Count > 0)
        {
            var choices = from i in needs from v in available
                          where available.Count <= needs.Count ||
                              (i.Desktop == v.Desktop && i.Mode == v.Mode && i.Normal == v.Normal)
                          orderby i.Desktop != v.Desktop, i.Mode != v.Mode,
                              Math.Abs((long)i.Normal.X - v.Normal.X) + Math.Abs((long)i.Normal.Y - v.Normal.Y) +
                              Math.Abs((long)i.Normal.Width - v.Normal.Width) + Math.Abs((long)i.Normal.Height - v.Normal.Height)
                          select (i, v);
            var best = choices.FirstOrDefault();
            if (best.i == null || (available.Count > needs.Count && choices.Count(x => x.i == best.i) > 1)) break;
            Pair(best.i, best.v);
        }
        return result;
    }

    // 混合快照先核对已分配的网址窗，再分配确认无普通网址的剩余窗口。
    public static Item MatchLayout(Item layout, Item[] pages, Dictionary<Item, Item> assigned, List<Item> live,
        IEnumerable<Item> pending = null, HashSet<IntPtr> used = null)
    {
        var remaining = live.Where(layout.Same).ToList();
        foreach (var page in pages)
        {
            if (!assigned.TryGetValue(page, out var previous) ||
                remaining.RemoveAll(x => x.H == previous.H && x.Pid == previous.Pid && SameResource(page, x)) != 1)
                throw new Exception("同一浏览器的网址窗口尚未核实，已跳过仅布局窗口");
        }
        if (remaining.Any(x => x.Urls == null || x.HasUrls))
            throw new Exception("剩余窗口有其他网页或无法核对，已跳过仅布局窗口");
        return Instance(layout, pending ?? new[] { layout }, remaining.Where(x => used?.Contains(x.H) != true),
            assigned.Keys.Any(x => layout.Same(x) && !x.HasUrls));
    }

    public static Rectangle Fit(Rectangle r, Rectangle from, Rectangle to)
    {
        if (from.Width <= 0 || from.Height <= 0 || from == to)
            return r;
        double sx = to.Width / (double)from.Width, sy = to.Height / (double)from.Height;
        var w = Math.Min(to.Width, Math.Max(80, (int)Math.Round(r.Width * sx)));
        var h = Math.Min(to.Height, Math.Max(60, (int)Math.Round(r.Height * sy)));
        var x = to.Left + (int)Math.Round((r.Left - from.Left) * sx);
        var y = to.Top + (int)Math.Round((r.Top - from.Top) * sy);
        return new Rectangle(Math.Max(to.Left, Math.Min(x, to.Right - w)), Math.Max(to.Top, Math.Min(y, to.Bottom - h)), w, h);
    }

    public static Item Match(Item saved, IEnumerable<Item> available)
    {
        var found = available.Where(x => SameResource(saved, x)).ToArray();
        if (found.Length > 1)
            throw new Exception("多个同名候选，跳过以免误移");
        return found.SingleOrDefault();
    }

    public static string Diff(Snapshot old, List<Item> items)
    {
        var left = old.Items.ToList();
        var add = new List<string>();
        var changed = new List<string>();
        var tabs = new List<string>();
        foreach (var i in items.OrderByDescending(x => x.HasUrls))
        {
            var was = left.Where(i.Same)
                .OrderByDescending(x => x.HasUrls == i.HasUrls && SameResource(i, x))
                .ThenByDescending(x => i.WindowToken != null && x.WindowToken == i.WindowToken)
                .ThenByDescending(x => x.HasUrls == i.HasUrls)
                .ThenByDescending(x => x.Desktop == i.Desktop).FirstOrDefault();
            if (was == null)
                add.Add(i.Label);
            else
            {
                left.Remove(was);
                if (i.Position != was.Position || i.SlideId != was.SlideId)
                    changed.Add(i.Label + " " + (i.Position ?? "仅文件"));
                if (i.IsDesign && !DesignFiles.Unchanged(i, was))
                    changed.Add(i.Label + " 文件或活动文档变化");
                if (i.IsBrowser && !(was.Urls ?? Array.Empty<string>()).SequenceEqual(i.Urls ?? Array.Empty<string>()))
                    tabs.Add($"{i.Label} 桌面 {i.Number}，{was.Urls?.Length ?? 0} → {i.Urls?.Length ?? 0} 个网址");
                if (i.Rect != was.Rect || i.Desktop != was.Desktop || i.Mode != was.Mode || i.Normal != was.Normal)
                    changed.Add(i.Label);
            }
        }

        string Names(IEnumerable<string> names) => string.Join("、", names.DefaultIfEmpty("无"));
        return "新增　" + Names(add) + "\n移出　" + Names(left.Select(x => x.Label)) + "\n布局变化　" + Names(changed) +
            (tabs.Count == 0 ? "" : "\n浏览器标签变化　" + Names(tabs));
    }
}
