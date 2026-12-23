using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

// 福昕多个标签共用进程。窗口标题决定当前文件名，启动参数不代表当前标签。
static class Foxit
{
    internal const string App = "FoxitPhantomPDF";

    // Windows x64 的 PSS_HANDLE_ENTRY，只取句柄及类型名，不读取进程内存或文件内容。
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    struct Entry
    {
        [FieldOffset(0)] public IntPtr Handle;
        [FieldOffset(56)] public ushort TypeBytes;
        [FieldOffset(64)] public IntPtr TypeName;
    }

    [DllImport("kernel32")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32")] static extern uint PssCaptureSnapshot(IntPtr process, uint flags, uint context, out IntPtr snapshot);
    [DllImport("kernel32")] static extern uint PssFreeSnapshot(IntPtr process, IntPtr snapshot);
    [DllImport("kernel32")] static extern uint PssWalkMarkerCreate(IntPtr allocator, out IntPtr marker);
    [DllImport("kernel32")] static extern uint PssWalkMarkerFree(IntPtr marker);
    [DllImport("kernel32")] static extern uint PssWalkSnapshot(IntPtr snapshot, int info, IntPtr marker, out Entry entry, int size);
    [DllImport("kernel32")] static extern bool DuplicateHandle(IntPtr process, IntPtr handle, IntPtr target,
        out IntPtr copy, uint access, bool inherit, uint options);
    [DllImport("kernel32")] static extern uint GetFileType(IntPtr file);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(IntPtr file, StringBuilder path, int size, uint flags);
    [DllImport("shlwapi", CharSet = CharSet.Unicode)]
    static extern int AssocQueryString(uint flags, uint kind, string ext, string verb, StringBuilder result, ref uint size);

    internal static bool NeedsSeparateWindow(IEnumerable<Item> apps) =>
        apps.Any(x => x.Type == "PDF" || x.FoxitLayout);

    internal static bool DefaultHandler()
    {
        var path = new StringBuilder(1024);
        uint size = (uint)path.Capacity;
        return AssocQueryString(0, 2, ".pdf", "open", path, ref size) == 0 &&
            new[] { App + ".exe", App + "Portable.exe" }.Contains(Path.GetFileName(path.ToString()), StringComparer.OrdinalIgnoreCase);
    }

    static IEnumerable<string> OpenFiles(int pid)
    {
        // 仅查询信息和复制句柄，副本申请零访问权限。只保留磁盘上的 PDF 路径。
        var process = OpenProcess(0x0400 | 0x0040, false, pid);
        if (process == IntPtr.Zero) yield break;
        var self = new IntPtr(-1);
        IntPtr snapshot = IntPtr.Zero, marker = IntPtr.Zero;
        try
        {
            if (PssCaptureSnapshot(process, 4 | 8, 0, out snapshot) != 0 ||
                PssWalkMarkerCreate(IntPtr.Zero, out marker) != 0) yield break;
            int size = Marshal.SizeOf(typeof(Entry));
            var path = new StringBuilder(1024);
            uint status;
            while ((status = PssWalkSnapshot(snapshot, 2, marker, out var e, size)) == 0)
            {
                if (e.TypeName == IntPtr.Zero || e.TypeBytes < 8 || Marshal.PtrToStringUni(e.TypeName, 4) != "File" ||
                    !DuplicateHandle(process, e.Handle, self, out var file, 0, false, 0)) continue;
                try
                {
                    if (GetFileType(file) != 1) continue;
                    uint len = GetFinalPathNameByHandle(file, path, path.Capacity, 0);
                    if (len == 0 || len >= path.Capacity) continue;
                    string value = path.ToString();
                    if (value.StartsWith(@"\\?\", StringComparison.Ordinal) && value.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                        yield return value.Substring(4);
                }
                finally { CloseHandle(file); }
            }
            if (status != 259) throw new IOException("无法核对福昕文件");
        }
        finally
        {
            if (marker != IntPtr.Zero) PssWalkMarkerFree(marker);
            if (snapshot != IntPtr.Zero) PssFreeSnapshot(self, snapshot);
            CloseHandle(process);
        }
    }

    internal static string Match(string title, IEnumerable<string> files)
    {
        int split = title.LastIndexOf(" - ", StringComparison.Ordinal);
        if (split <= 0) return null;
        string name = title.Substring(0, split).TrimEnd(' ', '*');
        var paths = files.Where(p => Adapters.Allowed("PDF", p) &&
            name.Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return paths.Length == 1 ? paths[0] : null;
    }

    internal static string Current(Item i)
    {
        try
        {
            string title = Native.Title(i.H);
            if (title.IndexOf(".pdf", StringComparison.OrdinalIgnoreCase) < 0 || !Native.Valid(i)) return null;
            string path = Match(title, OpenFiles(i.Pid));
            if (path != null && Native.Valid(i) && Native.Title(i.H) == title) return path;
        }
        catch (Exception) { /* 权限不足或系统不支持时保留窗口布局。 */ }
        return null;
    }
}
