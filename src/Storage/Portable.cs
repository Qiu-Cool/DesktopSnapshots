using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

// 新格式独立存放。仅在升级旧数据时使用原密钥。
sealed class Portable
{
    readonly byte[] key;
    public static byte[] Random(int length)
    {
        var bytes = new byte[length];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return bytes;
    }

    public static void Write(string path, byte[] data, string backup = null)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, backup);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public const string LegacyKey = "portable.key";
    public bool CanUpgrade => key != null;

    public Portable(string root)
    {
        var path = Path.Combine(root, LegacyKey);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length == 64)
                key = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
    }

    // 版本 2 不加密。文件内的校验仅用于识别损坏，不依赖外部文件。
    public static byte[] Pack(byte[] plain)
    {
        using var sha = SHA256.Create();
        var output = new byte[33 + plain.Length];
        output[0] = 2;
        sha.ComputeHash(plain).CopyTo(output, 1);
        plain.CopyTo(output, 33);
        return output;
    }

    public byte[] Open(byte[] data)
    {
        if (data.Length > 33 && data[0] == 2)
        {
            using var sha = SHA256.Create();
            var plain = new byte[data.Length - 33];
            Buffer.BlockCopy(data, 33, plain, 0, plain.Length);
            if (!sha.ComputeHash(plain).SequenceEqual(data.Skip(1).Take(32))) throw new InvalidDataException();
            return plain;
        }
        if (!CanUpgrade || data.Length < 65 || data[0] != 1) throw new InvalidDataException();
        using var mac = new HMACSHA256(key.Skip(32).ToArray());
        int end = data.Length - 32;
        var tag = mac.ComputeHash(data, 0, end);
        int diff = 0;
        for (int i = 0; i < 32; i++) diff |= tag[i] ^ data[end + i];
        if (diff != 0) throw new InvalidDataException();
        using var aes = Aes.Create();
        aes.Key = key.Take(32).ToArray();
        aes.IV = data.Skip(1).Take(16).ToArray();
        using var decrypt = aes.CreateDecryptor();
        return decrypt.TransformFinalBlock(data, 17, end - 17);
    }

    static byte[] Consent(Guid target, bool visit) =>
        target.ToByteArray().Concat(BitConverter.GetBytes(visit)).ToArray();

    public static string Approve(Guid target, bool visit, byte[] context) => Convert.ToBase64String(
        ProtectedData.Protect(Consent(target, visit), context, DataProtectionScope.CurrentUser));

    public static bool Trusted(Preferences p, byte[] context)
    {
        try
        {
            return ProtectedData.Unprotect(Convert.FromBase64String(p.Approval), context, DataProtectionScope.CurrentUser)
                .SequenceEqual(Consent(p.Startup, p.Visit));
        }
        catch (Exception) { return false; }
    }

    public bool LegacyTrusted(Preferences p) => CanUpgrade && Trusted(p, key);

}

[DataContract]
sealed class Preferences
{
    [DataMember] public Guid Startup;
    [DataMember] public bool Visit;
    [DataMember] public string Approval;
}

sealed partial class Store
{
    readonly Portable portable;
    string SettingsFile => Path.Combine(root, "settings.json");
    public string Notice { get; private set; }
    public Preferences Settings { get; private set; } = new();

    // 绑定本机账户和选中的文件内容，替换同名文件不能触发自动恢复。
    byte[] StartupContext(Guid target)
    {
        using var sha = SHA256.Create();
        if (target == Guid.Empty) return sha.ComputeHash(target.ToByteArray());
        using var file = File.OpenRead(FileOf(target));
        return sha.ComputeHash(file);
    }

    Preferences ReadSettings()
    {
        using var input = File.OpenRead(SettingsFile);
        return (Preferences)new DataContractJsonSerializer(typeof(Preferences)).ReadObject(input);
    }

    void LoadSettings()
    {
        if (!File.Exists(SettingsFile)) return;
        try
        {
            var p = ReadSettings();
            if (!Portable.Trusted(p, StartupContext(p.Startup)))
            {
                Notice = "账户或设置有变化，已暂停启动恢复和自动切换桌面。请核对快照后重新勾选。";
                return;
            }
            Settings = p;
        }
        catch { Notice = "设置读取失败，已关闭启动恢复和自动切换桌面。"; }
    }

    public void Configure(Guid startup, bool visit)
    {
        var p = new Preferences { Startup = startup, Visit = visit, Approval = Portable.Approve(startup, visit, StartupContext(startup)) };
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(Preferences)).WriteObject(stream, p);
        Portable.Write(SettingsFile, stream.ToArray());
        Settings = p;
    }

    public void PairingFailed() => Notice = (Notice + " 浏览器扩展配对失败，请检查目录写入权限。").Trim();
    public const string Folder = "快照存放处";

    // 只迁移随机配对值，不从快照目录加载可执行脚本。
    public void PairBrowser(string home)
    {
        var folder = Path.Combine(home, Browsers.Extension);
        if (!Directory.Exists(folder)) return;
        string pair = Path.Combine(folder, "pair.js");
        string saved = Path.Combine(root, "浏览器配对.dat");
        string legacy = Path.Combine(home, "360网址采集", "pair.js");
        byte[] ReadPair(string path)
        {
            if (!File.Exists(path)) return null;
            var parts = File.ReadAllText(path).Split('\'');
            if (parts.Length != 3) return null;
            try { var value = Convert.FromBase64String(parts[1]); return value.Length == 32 ? value : null; }
            catch (FormatException) { return null; }
        }
        byte[] key = null;
        if (File.Exists(saved))
            try { key = portable.Open(File.ReadAllBytes(saved)); }
            catch (InvalidDataException) { /* 配对损坏不阻断快照读取。 */ }
        if (key?.Length != 32)
        {
            key = ReadPair(legacy) ?? ReadPair(pair) ?? Portable.Random(32);
            if (!File.Exists(saved)) Portable.Write(saved, Portable.Pack(key));
        }
        string script = "const pairKey = '" + Convert.ToBase64String(key) + "';";
        if (!File.Exists(pair) || File.ReadAllText(pair) != script)
            Portable.Write(pair, System.Text.Encoding.UTF8.GetBytes(script));
    }

    public static Store OpenFolder(string home, string legacy)
    {
        string root = Path.Combine(home, Folder);
        string old = Path.Combine(home, "Data");
        if (Directory.Exists(old) && Directory.EnumerateFileSystemEntries(old).Any() &&
            (!Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any()))
        {
            // 在同一卷的临时目录核对副本。导入中断时不把半份数据当成已完成的升级。
            var stage = Directory.CreateDirectory(Path.Combine(home, ".迁移-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                foreach (var file in Directory.EnumerateFiles(old))
                {
                    var name = Path.GetFileName(file);
                    if (name != Portable.LegacyKey && name != "settings.json" && name != "浏览器配对.dat" &&
                        !name.EndsWith(".snap", StringComparison.OrdinalIgnoreCase) &&
                        !name.EndsWith(".snap.bak", StringComparison.OrdinalIgnoreCase)) continue;
                    File.Copy(file, Path.Combine(stage, name));
                }
                if (Directory.EnumerateFiles(stage).Any())
                {
                    if (Directory.Exists(root)) Directory.Delete(root, false);
                    Directory.Move(stage, root);
                    return new Store(root);
                }
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        bool fresh = !Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any();
        var store = new Store(root);
        if (!fresh || !Directory.Exists(legacy)) return store;
        int count = 0, errors = 0;
        foreach (var path in Directory.GetFiles(legacy, "*.snap*"))
        {
            bool backup = path.EndsWith(".snap.bak", StringComparison.OrdinalIgnoreCase);
            if (!backup && !path.EndsWith(".snap", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Guid.TryParseExact(Path.GetFileName(path).Split('.')[0], "N", out var id)) continue;
            try
            {
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                Decode(bytes, id);
                var dest = store.FileOf(id) + (backup ? ".bak" : "");
                if (!File.Exists(dest)) Portable.Write(dest, Portable.Pack(bytes));
                if (!backup) count++;
            }
            catch (Exception) { errors++; }
        }
        if (count + errors > 0)
            store.Notice = $"已迁入 {count} 份旧快照，保留原件。" + (errors > 0 ? $"另有 {errors} 个文件迁移失败，请检查旧目录和磁盘空间。" : "");
        return store;
    }
}
