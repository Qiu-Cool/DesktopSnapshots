using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

// 只处理已知文件，逐份原子替换。中断时下次从仍为旧格式的文件继续。
sealed partial class Store
{
    void UpgradeLegacy()
    {
        if (!portable.CanUpgrade) return;
        try
        {
            using var gate = new FileStream(Path.Combine(root, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var keyPath = Path.Combine(root, Portable.LegacyKey);
            var pair = Path.Combine(root, "浏览器配对.dat");
            var files = Directory.GetFiles(root).Where(f => string.Equals(f, pair, StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".snap", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".snap.bak", StringComparison.OrdinalIgnoreCase)).ToList();
            Preferences previous = null;
            if (File.Exists(SettingsFile))
            {
                try
                {
                    var p = ReadSettings();
                    if (portable.LegacyTrusted(p) && (p.Startup == Guid.Empty || IsLegacy(FileOf(p.Startup))))
                        previous = p;
                }
                catch (Exception) { /* 旧设置无效时由 LoadSettings 暂停自动操作。 */ }
            }

            bool complete = true;
            string backup = null;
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
                    else Decode(plain, Guid.ParseExact(Path.GetFileName(file).Split('.')[0], "N"));
                    if (data[0] != 1) continue;
                    backup ??= BackupLegacy(files, keyPath);
                    var packed = Portable.Pack(plain);
                    if (!portable.Open(packed).SequenceEqual(plain)) throw new InvalidDataException();
                    Portable.Write(file, packed);
                }
                catch (Exception) { complete = false; }
            }
            if (previous != null && (previous.Startup == Guid.Empty || !IsLegacy(FileOf(previous.Startup))))
            {
                backup ??= BackupLegacy(files, keyPath);
                Configure(previous.Startup, previous.Visit);
            }
            if (complete)
            {
                backup ??= BackupLegacy(files, keyPath);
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

    string BackupLegacy(System.Collections.Generic.List<string> files, string key)
    {
        var paths = files.Concat(new[] { key }).ToList();
        if (File.Exists(SettingsFile)) paths.Add(SettingsFile);
        string zip = Path.Combine(root, "升级前备份-" + Guid.NewGuid().ToString("N") + ".zip");
        string temp = zip + ".tmp";
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
                foreach (var file in paths)
                {
                    using var source = File.OpenRead(file);
                    using var entry = archive.CreateEntry(Path.GetFileName(file), CompressionLevel.Fastest).Open();
                    source.CopyTo(entry);
                }
            using (var input = File.OpenRead(temp))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
                foreach (var file in paths)
                {
                    using var source = File.OpenRead(file);
                    using var entry = archive.GetEntry(Path.GetFileName(file)).Open();
                    using var sha = System.Security.Cryptography.SHA256.Create();
                    if (!sha.ComputeHash(source).SequenceEqual(sha.ComputeHash(entry))) throw new InvalidDataException();
                }
            File.Move(temp, zip);
            return zip;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
