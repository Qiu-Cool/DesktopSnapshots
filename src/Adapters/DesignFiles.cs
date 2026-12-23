using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

// 按应用主窗管理多文档。只使用固定的 COM 接口，不用文件关联或快照提供的启动命令。
static class DesignFiles
{
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static bool Equal(string a, string b) => Paths.Equals(a, b);
    internal static string ProgId(string exe) => exe?.ToLowerInvariant() switch
    {
        "photoshop" => "Photoshop.Application",
        "illustrator" => "Illustrator.Application",
        "acad" => "AutoCAD.Application",
        _ => null
    };
    internal static string Name(string exe) => ProgId(exe).Split('.')[0];

    internal static bool Allowed(string exe, string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 32767 || path.Length < 5 ||
            !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
            path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOfAny(new[] { '/', '*', '?' }) >= 0 ||
            path.Substring(3).Split('\\').Any(s => s.Length == 0 || s.EndsWith(".") || s.EndsWith(" "))) return false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ProgId(exe) switch
        {
            "Photoshop.Application" => ext is ".psd" or ".psb" or ".jpg" or ".jpeg" or ".png" or ".tif" or ".tiff" or ".bmp",
            "Illustrator.Application" => ext is ".ai" or ".eps",
            "AutoCAD.Application" => ext == ".dwg",
            _ => false
        };
    }

    internal static bool Valid(Item i)
    {
        if (i.Files == null) return i.ActiveFile == null && i.SkippedFiles == 0;
        return i.IsDesign && i.Files.Length <= 512 && i.SkippedFiles >= 0 && i.SkippedFiles <= 512 &&
            i.Files.All(p => Allowed(i.Path, p)) && i.Files.Distinct(Paths).Count() == i.Files.Length &&
            (i.ActiveFile == null || i.Files.Contains(i.ActiveFile, Paths));
    }

    internal static bool Unchanged(Item a, Item b) => Equal(a.ActiveFile, b.ActiveFile) &&
        a.SkippedFiles == b.SkippedFiles && (a.Files ?? Array.Empty<string>()).OrderBy(x => x, Paths)
            .SequenceEqual((b.Files ?? Array.Empty<string>()).OrderBy(x => x, Paths), Paths);

    static int[] Processes(Item item)
    {
        var processes = Process.GetProcessesByName(item.Path);
        try { return processes.Select(p => p.Id).ToArray(); }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    internal static void CheckOwner(Item item, Item live, object app)
    {
        if (!Native.Valid(live) || !Processes(item).SequenceEqual(new[] { live.Pid }) ||
            (Equal(item.Path, "acad") && Native.Pid(new IntPtr(Convert.ToInt64(((dynamic)app).HWND))) != live.Pid))
            throw new Exception("无法确认唯一主窗口，请关闭多余实例后重试");
    }

    internal static object Connect(Item item, Item live, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        string id = ProgId(item.Path);
        if (live != null)
        {
            object current;
            try { current = Marshal.GetActiveObject(id); }
            catch (COMException) { throw new Exception("无法读取已开程序的文档接口，请退出对话框后重试"); }
            CheckOwner(item, live, current);
            return current;
        }
        if (Processes(item).Length != 0) throw new Exception("程序正在运行，未找到唯一主窗口，请稍后重试");
        if (!item.HasFiles || !Valid(item) || !item.Files.Any(File.Exists))
            throw new Exception("找不到可恢复的原文件，请检查路径");
        var type = Type.GetTypeFromProgID(id) ?? throw new Exception("未找到软件的自动化接口");
        stop.ThrowIfCancellationRequested();
        object app = Activator.CreateInstance(type);
        if (!Equal(item.Path, "illustrator")) ((dynamic)app).Visible = true;
        return app;
    }

    internal static void Capture(List<Item> windows)
    {
        foreach (var i in windows.Where(i => i.IsDesign && windows.Count(i.Same) == 1))
        {
            try { Read(i, Connect(i, i, default)); }
            catch (Exception) { i.Files = null; i.ActiveFile = null; i.SkippedFiles = 0; }
        }
    }

    static string FullName(object doc)
    {
        try { return (string)((dynamic)doc).FullName; }
        catch (COMException) { return null; } // 新建文档的 FullName 可能抛错。
    }

    internal static Dictionary<string, object> Read(Item target, object app)
    {
        object docs = ((dynamic)app).Documents;
        int count = ((dynamic)docs).Count;
        if (count < 0 || count > 512) throw new Exception("文档数量超出支持范围");
        var result = new Dictionary<string, object>(Paths);
        int start = Equal(target.Path, "acad") ? 0 : 1;
        for (int n = 0; n < count; n++)
        {
            object doc = docs.GetType().InvokeMember("Item", BindingFlags.GetProperty | BindingFlags.InvokeMethod |
                BindingFlags.Instance | BindingFlags.Public, null, docs, new object[] { start + n });
            string path = FullName(doc);
            if (!Allowed(target.Path, path)) continue;
            if (result.ContainsKey(path)) throw new Exception("同一路径存在多份文档，无法确认归属");
            result.Add(path, doc);
        }
        string active = count == 0 ? null : FullName(((dynamic)app).ActiveDocument);
        target.Files = result.Keys.ToArray();
        target.SkippedFiles = count - result.Count;
        target.ActiveFile = active != null && result.ContainsKey(active) ? active : null;
        return result;
    }

    internal static void Restore(Item saved, object app, CancellationToken stop, Func<string, bool> exists = null)
    {
        if (!saved.HasFiles || !Valid(saved)) throw new Exception("专业文件记录无效");
        exists ??= File.Exists;
        var now = new Item { Type = saved.Type, Path = saved.Path };
        stop.ThrowIfCancellationRequested();
        var open = Read(now, app);
        foreach (string path in saved.Files)
        {
            stop.ThrowIfCancellationRequested();
            if (open.ContainsKey(path) || !exists(path)) continue;
            stop.ThrowIfCancellationRequested();
            if (Equal(saved.Path, "acad")) ((dynamic)app).Documents.Open(path);
            else ((dynamic)app).Open(path);
            open = Read(now, app);
            if (!open.ContainsKey(path)) throw new Exception("打开后无法核对文件 " + path);
        }
        stop.ThrowIfCancellationRequested();
        if (saved.ActiveFile != null && !Equal(saved.ActiveFile, now.ActiveFile) &&
            open.TryGetValue(saved.ActiveFile, out var doc))
        {
            if (Equal(saved.Path, "photoshop")) ((dynamic)app).ActiveDocument = (dynamic)doc;
            else ((dynamic)doc).Activate();
        }
        Verify(saved, app);
    }

    internal static void Verify(Item saved, object app)
    {
        var now = new Item { Type = saved.Type, Path = saved.Path };
        var open = Read(now, app);
        var missing = saved.Files.Where(p => !open.ContainsKey(p)).ToArray();
        if (missing.Length > 0) throw new Exception("未能确认 " + missing.Length + " 个文件，首个为 " + missing[0]);
        if (saved.ActiveFile != null && !Equal(saved.ActiveFile, now.ActiveFile))
            throw new Exception("未能切回 " + saved.ActiveFile);
    }
}
