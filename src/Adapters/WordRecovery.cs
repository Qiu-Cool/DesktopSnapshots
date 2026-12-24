using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// 只处理 Word 自己已经打开的窗口。恢复标记仅在本次扫描中使用，不写入快照。
static class WordRecovery
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Prefixes = { "AutoRecovery save of ", "自动恢复 保存的 ", "自动恢复保存的 ", "自动恢复保存 ", "自动恢复 保存 " };
    static readonly string[] Markers = { "[已恢复]", "[自动恢复]", "[恢复的]", "[已自动恢复]", "[恢复]",
        "[Recovered]", "[AutoRecovered]", "(已恢复)", "(自动恢复)", "（已恢复）", "（自动恢复）",
        "【已恢复】", "【自动恢复】", "(Recovered)", "(AutoRecovered)" };

    internal static string RecoveryName(string path, string caption)
    {
        string name = string.IsNullOrWhiteSpace(path) ? "" : Path.GetFileName(path);
        bool temporary = name.EndsWith(".asd", StringComparison.OrdinalIgnoreCase);
        if (temporary) name = name.Substring(0, name.Length - 4);
        foreach (var prefix in Prefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return name.Substring(prefix.Length).Trim();
        string title = (caption ?? "").Trim();
        foreach (var tail in new[] { " - Microsoft Word", " - Word" })
            if (title.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                title = title.Substring(0, title.Length - tail.Length).TrimEnd();
        foreach (var value in new[] { name, title })
            foreach (var marker in Markers)
                if (value.EndsWith(marker, StringComparison.OrdinalIgnoreCase))
                    return value.Substring(0, value.Length - marker.Length).TrimEnd();
        return temporary ? name : null;
    }

    internal static bool Named(Item saved, Item candidate) =>
        !string.IsNullOrWhiteSpace(candidate.WordRecoveryName) &&
        (Names.Equals(candidate.WordRecoveryName, Path.GetFileName(saved.Path)) ||
         Names.Equals(candidate.WordRecoveryName, Path.GetFileNameWithoutExtension(saved.Path)));

    static bool Temporary(Item candidate)
    {
        if (candidate.Type == "未识别") return true;
        if (candidate.Type != "Word") return false;
        // 有的恢复副本仍带 .docx 扩展名。只接受带恢复标记、处在临时目录的文件。
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var roots = new[] { Path.GetTempPath(), Path.Combine(local, @"Microsoft\Office\UnsavedFiles"),
            Path.Combine(roaming, @"Microsoft\Word") };
        string full = Path.GetFullPath(candidate.Path);
        return roots.Any(root => full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    // 同路径多窗共用一个布局。没有原窗凭据且不能区分原件时只分配布局，不对文档实施跳页。
    internal static Item Anchor(Item saved, List<Item> available)
    {
        var original = available.FirstOrDefault(x => !string.IsNullOrEmpty(saved.WindowToken) &&
            x.WindowToken == saved.WindowToken);
        return original ?? available.OrderBy(x => Named(saved, x)).ThenBy(x => x.H.ToInt64()).FirstOrDefault();
    }

    internal static bool CanNavigate(Item saved, Item live, List<Item> windows) =>
        !Named(saved, live) && ((!string.IsNullOrEmpty(saved.WindowToken) && saved.WindowToken == live.WindowToken) ||
            windows.Count(w => saved.Same(w) && !Named(saved, w)) == 1);

    internal static IEnumerable<Item> Companions(Item saved, Item anchor, List<Item> windows, List<Item> targets)
    {
        if (targets.Count(saved.Same) != 1 || Restore.VerifiedWindow(saved, anchor, windows) == null) yield break;
        foreach (var other in windows)
        {
            if (other.H == anchor.H || other.WordBlocked) continue;
            if (saved.Same(other)) { yield return other; continue; }
            // 异路径普通文件不能仅凭同名或同进程加入。临时恢复文件需有恢复标记和唯一的原件。
            if (other.Pid != anchor.Pid || !Named(saved, other) || !Temporary(other) || targets.Any(other.Same)) continue;
            if (targets.Concat(windows).Any(w => w != other && w.Type == "Word" && !saved.Same(w) && Named(w, other))) continue;
            yield return other;
        }
    }

    internal static bool SameWindow(Item a, Item b) =>
        a.H == b.H && a.Pid == b.Pid && a.WindowToken == b.WindowToken && a.Same(b) &&
        Names.Equals(a.WordRecoveryName, b.WordRecoveryName);
}

// 同一个快照条目只保留一个主窗。其余窗口只跟随布局，不写回快照、不启动文档。
sealed class WordLayout
{
    readonly Item saved, anchor;
    readonly List<Item> targets;
    List<Item> prior;
    readonly Dictionary<IntPtr, Item> placed = new();
    public readonly bool Navigate;
    public bool Pending { get; private set; }

    internal WordLayout(Item saved, Item anchor, List<Item> targets, List<Item> first)
    {
        this.saved = saved;
        this.anchor = anchor;
        this.targets = targets;
        Navigate = WordRecovery.CanNavigate(saved, anchor, first);
        prior = Candidates(first);
    }

    List<Item> Candidates(List<Item> windows) =>
        WordRecovery.Companions(saved, anchor, windows, targets).ToList();

    public bool Align(List<Item> windows, Desktops desktops, System.Threading.CancellationToken stop)
    {
        bool changed = false;
        Pending = false;
        var next = Candidates(windows);
        foreach (var copy in next)
        {
            stop.ThrowIfCancellationRequested();
            if (!prior.Any(old => WordRecovery.SameWindow(copy, old))) { Pending = true; continue; }
            if (placed.TryGetValue(copy.H, out var oldCopy) && WordRecovery.SameWindow(copy, oldCopy) &&
                !Restore.Drifted(saved, oldCopy, copy)) continue;
            bool Recheck() => Candidates(Native.Scan(desktops, readPosition: false))
                .Any(w => WordRecovery.SameWindow(copy, w));
            if (!Native.Valid(copy) || !Native.IsWindowEnabled(copy.H)) throw new Exception(OfficeWait.WordPrompt);
            desktops.Place(copy, saved.Desktop, Recheck, stop);
            stop.ThrowIfCancellationRequested();
            if (!Native.IsWindowEnabled(copy.H)) throw new Exception(OfficeWait.WordPrompt);
            Native.Apply(copy, saved);
            placed[copy.H] = copy;
            changed = true;
        }
        prior = next;
        return changed;
    }

    public string Verify(List<Item> windows, Desktops desktops)
    {
        var current = Candidates(windows);
        foreach (var copy in current)
        {
            if (!placed.TryGetValue(copy.H, out var priorCopy) || !WordRecovery.SameWindow(priorCopy, copy) ||
                !Native.Valid(copy) || desktops.Of(copy.H) != saved.Desktop || Restore.Drifted(saved, priorCopy, copy))
                throw new Exception("Word 同一文档的其他窗口尚未归位，请重试");
        }
        if (placed.Values.Any(old => !current.Any(w => WordRecovery.SameWindow(w, old)) && Native.Valid(old)))
            throw new Exception("Word 恢复窗口发生变化，请核对后重试");
        if (current.Count == 0 && Navigate) return null;
        string text = current.Count == 0 ? "Word 窗口已归位。" :
            $"《{saved.Label}》的 {current.Count + 1} 个 Word 窗口已按同一布局归位。";
        if (!Navigate && saved.WordPage > 0) text += "未区分原件与副本，保留当前页。";
        return text + "如有“文档恢复”提示，请在 Word 中选择保留的版本。";
    }
}
