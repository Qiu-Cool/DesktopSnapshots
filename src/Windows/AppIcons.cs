using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

static class AppIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo
    {
        public IntPtr icon;
        public int index, attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attrs, out ShellInfo info, int size, uint flags);
    [DllImport("user32")]
    static extern bool DestroyIcon(IntPtr icon);

    static string Executable(Item item)
    {
        if (item.Pid > 0 && Native.Valid(item))
        {
            using var process = Process.GetProcessById(item.Pid);
            return process.MainModule.FileName;
        }
        if (item.IsBrowser || item.IsWeChat)
            return Adapters.Installed(item);
        if (item.Type == "Codex" || item.Type == "应用")
        {
            var all = Process.GetProcessesByName(item.Type == "Codex" ? "ChatGPT" : item.Path);
            try { return all.Length > 0 ? all[0].MainModule.FileName : null; }
            finally { foreach (var process in all) process.Dispose(); }
        }
        return null;
    }

    public static byte[] Read(Item item)
    {
        try
        {
            bool folder = item.Type == "文件夹";
            string exe = folder ? null : Executable(item);
            // 文件夹与旧文档只查询类型图标，不访问文档路径。
            string file = exe ?? (folder ? "Folder" : item.Type switch
            {
                "PDF" => "data.pdf", "Excel" => "data.xlsx", "PPT" => "data.pptx", "Word" => "data.docx", _ => "app.exe"
            });
            SHGetFileInfo(file, folder ? 16u : 128u, out var info, Marshal.SizeOf(typeof(ShellInfo)),
                exe == null ? 0x110u : 0x100u);
            if (info.icon == IntPtr.Zero)
                return null;
            try
            {
                using var icon = Icon.FromHandle(info.icon);
                using var bmp = icon.ToBitmap();
                using var bytes = new MemoryStream();
                bmp.Save(bytes, ImageFormat.Png);
                return bytes.ToArray();
            }
            finally { DestroyIcon(info.icon); }
        }
        catch { return null; }
    }
}
