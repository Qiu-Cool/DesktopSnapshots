using System;
using System.IO;
using System.Linq;

static class BrowserExtension
{
    // 只迁移随机配对值，不从快照目录加载可执行脚本。
    public static byte[] Prepare(string home = null)
    {
        home ??= AppDomain.CurrentDomain.BaseDirectory;
        try
        {
            lock (Gate) return Repair(home);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new IOException("无法补齐浏览器扩展。请检查程序目录的写入权限和磁盘空间，再点「连接浏览器」。\n" + ex.Message, ex);
        }
    }

    static readonly object Gate = new();
    static byte[] Repair(string home)
    {
        var folder = Path.Combine(home, Browsers.Extension);
        Directory.CreateDirectory(folder);
        var root = Path.Combine(home, Store.Local);
        Directory.CreateDirectory(root);
        var portable = new Portable(Path.Combine(home, Store.Folder));
        foreach (var name in new[] { "manifest.json", "tabs.js" })
        {
            using var resource = typeof(BrowserExtension).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException("客户端缺少扩展资源，请重新解压。");
            using var buffer = new MemoryStream();
            resource.CopyTo(buffer);
            var data = buffer.ToArray();
            var path = Path.Combine(folder, name);
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(data))
                Portable.Write(path, data);
        }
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
        return key;
    }
}
