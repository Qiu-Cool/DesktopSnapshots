using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization.Json;

sealed partial class Store
{
    readonly string root, local;
    public const string Local = "本机数据";
    public Store(string home)
    {
        root = Path.Combine(home, Folder);
        local = Path.Combine(home, Local);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(local);
        using var gate = Lock();
        SeparateFiles();
        portable = new Portable(root);
        UpgradeLegacy();
        Scan(migrate: true);
        LoadSettings();
    }

    Dictionary<Guid, string> paths = new();
    readonly Dictionary<string, Guid> unreadable = new(StringComparer.OrdinalIgnoreCase);
    string LegacyFile(Guid id) => Path.Combine(root, id.ToString("N") + ".snap");
    string FileOf(Guid id) => paths.TryGetValue(id, out var path) ? path :
        throw new IOException("快照已变化或存在重复副本，请重新打开软件。");
    internal string BackupOf(Guid id) => Path.Combine(local, id.ToString("N") + ".snap.bak");
    public bool HasBackup(Guid id) => File.Exists(BackupOf(id));
    Snapshot Read(Guid id, bool backup = false)
    {
        var data = File.ReadAllBytes(backup ? BackupOf(id) : FileOf(id));
        return Decode(portable.Open(data), id);
    }

    static Snapshot Decode(byte[] bytes, Guid? id = null)
    {
        using var input = new MemoryStream(bytes);
        var s = (Snapshot)new DataContractJsonSerializer(typeof(Snapshot)).ReadObject(input);
        s.Validate();
        if (id.HasValue && s.Id != id)
            throw new Exception("记录不匹配");
        return s;
    }

    // 只替换文件系统不接受的符号，快照内的原名保持不变。
    string NamedFile(string name, string current = null)
    {
        const string invalid = @"\/:*?""<>|", wide = "＼／：＊？＂＜＞｜";
        var stem = new string(name.Trim().Take(80).Select(c =>
        {
            int i = invalid.IndexOf(c);
            return i >= 0 ? wide[i] : char.IsControl(c) ? '_' : c;
        }).ToArray());
        var device = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
            device == "CONIN$" || device == "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) &&
                "0123456789¹²³".Contains(device[3])) || Guid.TryParseExact(stem, "N", out _))
            stem = "_" + stem;
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(root, stem + (n == 1 ? "" : $" ({n})") + ".snap");
            if (string.Equals(current, path, StringComparison.OrdinalIgnoreCase) ||
                (!File.Exists(path) && !Directory.Exists(path))) return path;
        }
    }

    public IEnumerable<Snapshot> List() => Scan(false);

    // 在锁内升级时只移动校验通过的主文件。内部编号仍用于启动授权和上一版。
    List<Snapshot> Scan(bool migrate)
    {
        var index = new Dictionary<Guid, string>();
        var records = new List<Snapshot>();
        foreach (var path in Directory.GetFiles(root, "*.snap"))
        {
            if (!path.EndsWith(".snap", StringComparison.OrdinalIgnoreCase)) continue;
            bool legacy = Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id);
            try
            {
                var s = Decode(portable.Open(File.ReadAllBytes(path)), legacy ? id : (Guid?)null);
                records.Add(s);
                index[s.Id] = path;
            }
            catch
            {
                // 刷新列表后仍能选中原来的损坏文件。
                if (!legacy && !unreadable.TryGetValue(path, out id)) unreadable[path] = id = Guid.NewGuid();
                records.Add(new Snapshot {
                    Id = id, Name = "无法读取的快照",
                    Error = "文件损坏、旧版资料不全或格式过新。已禁止覆盖。"
                });
            }
        }
        foreach (var group in records.GroupBy(s => s.Id))
        {
            if (group.Count() > 1)
            {
                index.Remove(group.Key);
                foreach (var copy in group) copy.Error = "存在同一快照的多个副本，请只保留一份后重新打开。";
                continue;
            }
            if (!migrate || !index.TryGetValue(group.Key, out var path)) continue;
            try
            {
                var target = NamedFile(group.First().Name, path);
                if (target != path) File.Move(path, target);
                index[group.Key] = target;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Notice = "有快照暂时无法改名，已保留原文件。请解除占用后重新打开。";
            }
        }
        paths = index;
        return records;
    }

    FileStream Lock() => new(Path.Combine(local, ".lock"), FileMode.OpenOrCreate,
        FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);

    Snapshot CheckCurrent(Snapshot expected)
    {
        var saved = Read(expected.Id);
        if (expected.Error != null || saved.Revision != expected.Revision)
            throw new Exception("快照已变化，请重新打开软件。");
        return saved;
    }

    public void Rename(Snapshot current, string name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 50 || name.Any(char.IsControl))
            throw new Exception("请输入 1 到 50 个字符的快照名称。");
        using var gate = Lock();
        var saved = CheckCurrent(current);
        if (saved.Name == name) return;
        saved.Name = name;
        WriteSnapshot(saved, false, rename: true);
        current.Name = saved.Name;
        current.Revision = saved.Revision;
    }

    public void RemoveWindow(Snapshot current, Item target)
    {
        using var gate = Lock();
        var saved = CheckCurrent(current);
        int index = current.Items.IndexOf(target);
        if (index < 0 || index >= saved.Items.Count || saved.Items[index].Key != target.Key ||
            saved.Items[index].Desktop != target.Desktop || saved.Items[index].Z != target.Z)
            throw new Exception("条目已变化，请重新选择快照。");
        WriteSnapshot(saved.Without(saved.Items[index]), false, backup: true);
    }

    public void AddWindows(Snapshot current, List<Item> selected, int number, Guid liveDesktop)
    {
        using var gate = Lock();
        var saved = CheckCurrent(current);
        WriteSnapshot(saved.AppendWindows(selected, number, liveDesktop), false, backup: true);
    }

    public Snapshot EditBackup(Snapshot current)
    {
        if (current.EditRevision <= 0 || !HasBackup(current.Id)) return null;
        var old = Read(current.Id, true);
        int delta = current.Items.Count - old.Items.Count;
        return old.Revision == current.EditRevision && old.Saved == current.Saved &&
            (current.AddedCount > 0 ? delta == current.AddedCount : delta == -1) ? old : null;
    }

    public void UndoEdit(Snapshot current)
    {
        using var gate = Lock();
        var saved = CheckCurrent(current);
        var old = EditBackup(saved) ?? throw new Exception("编辑前的记录已变化或不可用。");
        WriteSnapshot(saved.RestoreItems(old), false);
    }

    public void Delete(Snapshot current)
    {
        using var gate = Lock();
        CheckCurrent(current);
        // 先确认主文件可删除，最后才删除它。辅助文件被占用时保留主快照。
        var path = FileOf(current.Id);
        using var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        File.Delete(BackupOf(current.Id));
        if (Settings.Startup == current.Id) Configure(Guid.Empty);
        File.Delete(path);
        paths.Remove(current.Id);
    }

    public void Save(Snapshot s)
    {
        s.Validate();
        using var gate = Lock();
        WriteSnapshot(s, true);
    }

    void WriteSnapshot(Snapshot s, bool capture, bool backup = false, bool rename = false)
    {
        if (capture || rename)
        {
            var all = Scan(false);
            if (all.Any(x => x.Id != s.Id && string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase)))
                throw new Exception("名称已存在");
            var existing = all.FirstOrDefault(x => x.Id == s.Id);
            if (s.Error != null || (existing == null && (rename || s.Revision != 0)) ||
                (existing != null && (existing.Error != null || existing.Revision != s.Revision)))
                throw new Exception("快照已变化，请重新打开软件。");
        }
        paths.TryGetValue(s.Id, out var original);
        var path = original == null || rename || capture ? NamedFile(s.Name, original) : original;
        if (capture) { s.Saved = DateTime.Now; s.EditRevision = s.AddedCount = 0; }
        s.Revision++;
        using var m = new MemoryStream();
        var json = new DataContractJsonSerializer(typeof(Snapshot));
        json.WriteObject(m, s);
        var data = Portable.Pack(m.ToArray());
        Decode(portable.Open(data), s.Id);
        // 先移动再原子替换。若写入失败，退回旧名。意外中断时下次按文件内名称修正。
        bool moving = original != null && original != path;
        if (moving) File.Move(original, path);
        try
        {
            Portable.Write(path, data, (capture || backup) && original != null ? BackupOf(s.Id) : null,
                local, createOnly: original == null);
        }
        catch
        {
            if (moving) File.Move(path, original);
            throw;
        }
        paths[s.Id] = path;
        if (Settings.Startup == s.Id)
        {
            try { Configure(s.Id); }
            catch { Settings = new Preferences(); Notice = "快照已保存，请重新选择启动快照。"; }
        }
    }

    public void Undo(Snapshot current)
    {
        var old = Read(current.Id, true);
        old.Name = current.Name;
        old.Revision = current.Revision;
        Save(old);
    }
}
