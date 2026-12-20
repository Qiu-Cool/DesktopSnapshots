using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

static class Browsers
{
    // 安装路径和进程名来自本机白名单，快照中不接受启动路径或命令。
    static readonly Dictionary<string, (string Label, string Folder)> Known =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["360ChromeX"] = ("360 极速浏览器 X", @"360ChromeX\Chrome\Application"),
        ["msedge"] = ("Microsoft Edge", @"Microsoft\Edge\Application"),
        ["chrome"] = ("Google Chrome", @"Google\Chrome\Application"),
        ["360se"] = ("360 安全浏览器", @"360se6\Application"),
        ["360chrome"] = ("360 极速浏览器", @"360Chrome\Chrome\Application"),
        ["brave"] = ("Brave", @"BraveSoftware\Brave-Browser\Application"),
        ["vivaldi"] = ("Vivaldi", @"Vivaldi\Application")
    };

    public static IEnumerable<string> Ids => Known.Keys;
    public static bool Supports(string id) => id != null && Known.ContainsKey(id);
    public static string Name(string id) => Known[id].Label;
    public const string Extension = "浏览器网址采集拓展程序";
    public static string Folder => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Extension);

    public static string Installed(string id)
    {
        if (!Supports(id)) return null;
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData })
        {
            var path = Path.Combine(Environment.GetFolderPath(root), Known[id].Folder, id + ".exe");
            if (File.Exists(path)) return path;
        }
        foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
        {
            var path = (Microsoft.Win32.Registry.GetValue(hive + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" +
                id + ".exe", "", null) as string)?.Trim('"');
            if (path?.Length > 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
                File.Exists(path) && string.Equals(Path.GetFileName(path), id + ".exe", StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return null;
    }

    // 从客户端这一端的回环 TCP 连接核对进程。不同浏览器可使用相同扩展、相同标题，不能靠标题猜浏览器。
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(byte[] buffer, ref int size, bool sort, int family, int table, int reserved);

    public static string Sender(IPEndPoint peer, int serverPort)
    {
        int size = 0;
        GetExtendedTcpTable(null, ref size, false, 2, 5, 0);
        if (size < 4 || size > 16000000) return null;
        var buffer = new byte[size];
        if (GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0) != 0) return null;
        int port(int offset) => buffer[offset] * 256 + buffer[offset + 1];
        int loopback = BitConverter.ToInt32(IPAddress.Loopback.GetAddressBytes(), 0);
        // MIB_TCPROW_OWNER_PID，每行依次为状态、本端地址和端口、对端地址和端口、进程号。
        int count = BitConverter.ToInt32(buffer, 0);
        for (int row = 4; row + 24 <= size && count-- > 0; row += 24)
        {
            if (port(row + 8) != peer.Port || port(row + 16) != serverPort ||
                BitConverter.ToInt32(buffer, row + 4) != loopback || BitConverter.ToInt32(buffer, row + 12) != loopback)
                continue;
            try
            {
                using var process = Process.GetProcessById(BitConverter.ToInt32(buffer, row + 20));
                string name = process.ProcessName;
                return Supports(name) ? name : null;
            }
            catch (ArgumentException) { return null; }
        }
        return null;
    }
}
