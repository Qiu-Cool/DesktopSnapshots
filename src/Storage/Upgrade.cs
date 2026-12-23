using System;
using System.IO;
using System.Linq;

// 只处理已知文件，逐份原子替换。中断时下次从仍为旧格式的文件继续。
sealed partial class Store
{
    // 只识别旧版确切的文件名。已有本机配对和授权优先，同名旧资料单独留存。
    void SeparateFiles()
    {
        string archive = Path.Combine(local, "旧版留存");
        string Keep(string name)
        {
            Directory.CreateDirectory(archive);
            var path = Path.Combine(archive, name);
            return File.Exists(path) || Directory.Exists(path) ? path + "." + Guid.NewGuid().ToString("N") : path;
        }
        foreach (var file in Directory.GetFiles(root))
        {
            string name = Path.GetFileName(file);
            if (name == ".lock" && new FileInfo(file).Length == 0)
            {
                File.Delete(file);
                continue;
            }
            if (name.StartsWith("升级前备份-") && name.EndsWith(".zip") &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(name).Substring("升级前备份-".Length), "N", out _))
                File.Move(file, Keep(name));
            else if (name == "settings.json" || name == "浏览器配对.dat" ||
                (name.EndsWith(".snap.bak", StringComparison.OrdinalIgnoreCase) && name.Length == 41 &&
                    Guid.TryParseExact(name.Substring(0, 32), "N", out _)))
            {
                var dest = Path.Combine(local, name);
                File.Move(file, File.Exists(dest) ? Keep(name) : dest);
            }
        }
        var deleted = Path.Combine(root, "已删除");
        if (Directory.Exists(deleted) && (File.GetAttributes(deleted) & FileAttributes.ReparsePoint) == 0)
            Directory.Move(deleted, Keep("已删除"));
    }

    void UpgradeLegacy()
    {
        if (!portable.CanUpgrade) return;
        try
        {
            var keyPath = Path.Combine(root, Portable.LegacyKey);
            var pair = Path.Combine(local, "浏览器配对.dat");
            var files = Directory.GetFiles(root, "*.snap").Concat(Directory.GetFiles(local, "*.snap.bak")).ToList();
            if (File.Exists(pair)) files.Add(pair);
            Preferences previous = null;
            if (File.Exists(SettingsFile))
            {
                try
                {
                    var p = ReadSettings();
                    if (portable.LegacyTrusted(p) && (p.Startup == Guid.Empty || IsLegacy(LegacyFile(p.Startup))))
                        previous = p;
                }
                catch (Exception) { /* 旧设置无效时由 LoadSettings 暂停自动操作。 */ }
            }

            bool complete = true;
            // 仅在转换旧加密记录时保留原件，不为普通升级打包。
            string originals = Path.Combine(local, "旧版原件");
            void Preserve(string file)
            {
                Directory.CreateDirectory(originals);
                var dest = Path.Combine(originals, Path.GetFileName(file));
                if (!File.Exists(dest)) File.Copy(file, dest);
                if (!File.ReadAllBytes(dest).SequenceEqual(File.ReadAllBytes(file))) throw new InvalidDataException();
            }
            foreach (var file in files)
            {
                try
                {
                    var data = File.ReadAllBytes(file);
                    var plain = portable.Open(data);
                    if (string.Equals(file, pair, StringComparison.OrdinalIgnoreCase))
                    {
                        if (plain.Length != 32) throw new InvalidDataException();
                    }
                    else if (data[0] == 1 || file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                        Decode(plain, Guid.ParseExact(Path.GetFileName(file).Split('.')[0], "N"));
                    else Decode(plain);
                    if (data[0] != 1) continue;
                    Preserve(keyPath);
                    Preserve(file);
                    var packed = Portable.Pack(plain);
                    if (!portable.Open(packed).SequenceEqual(plain)) throw new InvalidDataException();
                    Portable.Write(file, packed, staging: local);
                }
                catch (Exception) { complete = false; }
            }
            if (previous != null && (previous.Startup == Guid.Empty || !IsLegacy(LegacyFile(previous.Startup))))
            {
                Preserve(SettingsFile);
                if (previous.Startup != Guid.Empty) paths[previous.Startup] = LegacyFile(previous.Startup);
                Configure(previous.Startup);
            }
            if (complete)
            {
                File.Delete(keyPath);
            }
            else Notice = "部分旧资料未能转换，原件已保留。请检查旧版文件夹是否完整。";
        }
        catch (Exception) { Notice = "旧资料转换未完成，原件已留存。请检查写入权限和剩余空间。"; }
    }

    static bool IsLegacy(string path)
    {
        using var stream = File.OpenRead(path);
        return stream.ReadByte() == 1;
    }
}
