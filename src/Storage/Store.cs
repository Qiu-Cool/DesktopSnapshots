using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization.Json;

sealed partial class Store
{
    readonly string root;
    public Store(string path)
    {
        root = path;
        Directory.CreateDirectory(path);
        portable = new Portable(root);
        UpgradeLegacy();
        LoadSettings();
    }

    string FileOf(Guid id) => Path.Combine(root, id.ToString("N") + ".snap");
    public bool HasBackup(Guid id) => File.Exists(FileOf(id) + ".bak");
    Snapshot Read(Guid id, bool backup = false)
    {
        var data = File.ReadAllBytes(FileOf(id) + (backup ? ".bak" : ""));
        return Decode(portable.Open(data), id);
    }

    static Snapshot Decode(byte[] bytes, Guid id)
    {
        using var input = new MemoryStream(bytes);
        var s = (Snapshot)new DataContractJsonSerializer(typeof(Snapshot)).ReadObject(input);
        s.Validate();
        if (s.Id != id)
            throw new Exception("记录不匹配");
        return s;
    }

    public IEnumerable<Snapshot> List()
    {
        foreach (var path in Directory.GetFiles(root, "*.snap"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id))
                continue;
            Snapshot s;
            try
            {
                s = Read(id);
            }
            catch
            {
                s = new Snapshot
                {
                    Id = id,
                    Name = "无法读取的快照",
                    Error = "文件损坏、旧版资料不全或格式过新。已禁止覆盖。"
                };
            }

            yield return s;
        }
    }

    public void Save(Snapshot s)
    {
        s.Validate();
        using var gate = new FileStream(Path.Combine(root, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var path = FileOf(s.Id);
        bool exists = File.Exists(path);
        if ((exists ? Read(s.Id).Revision : 0) != s.Revision)
            throw new Exception("快照已变化，请重新打开软件。");
        if (List().Any(x => x.Id != s.Id && string.Equals(x.Name, s.Name, StringComparison.OrdinalIgnoreCase)))
            throw new Exception("名称已存在");
        s.Saved = DateTime.Now;
        s.Revision++;
        using var m = new MemoryStream();
        var json = new DataContractJsonSerializer(typeof(Snapshot));
        json.WriteObject(m, s);
        var data = Portable.Pack(m.ToArray());
        Decode(portable.Open(data), s.Id);
        Portable.Write(path, data, exists ? path + ".bak" : null);
        if (Settings.Startup == s.Id)
        {
            try { Configure(s.Id, Settings.Visit); }
            catch { Settings = new Preferences(); Notice = "快照已保存，请重新选择启动快照。"; }
        }
    }

    public void Undo(Snapshot current)
    {
        var old = Read(current.Id, true);
        old.Revision = current.Revision;
        Save(old);
    }
}
