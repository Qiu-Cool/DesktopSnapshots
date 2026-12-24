using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;

static class Adapters
{
    static string Folder(IntPtr top)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        var paths = new List<string>();
        foreach (dynamic window in shell.Windows())
        {
            try
            {
                if (Convert.ToInt64(window.HWND) == top.ToInt64())
                    paths.Add((string)window.Document.Folder.Self.Path);
            }
            catch
            {
            }
        }

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? paths[0] : null;
    }

    static bool Local(string path) => path != null && path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\' && path.IndexOf('"') < 0;
    internal static bool Allowed(string type, string path)
    {
        if (!Local(path))
            return false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return type switch
        {
            "Word" => new[]
            {
                ".doc",
                ".docx",
                ".docm"
            }.Contains(ext),
            "Excel" => new[]
            {
                ".xls",
                ".xlsx",
                ".xlsm",
                ".xlsb",
                ".csv"
            }.Contains(ext),
            "PPT" => new[]
            {
                ".ppt",
                ".pptx",
                ".pptm"
            }.Contains(ext),
            "PDF" => ext == ".pdf" && path.IndexOf(':', 2) < 0 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0,
            "文件夹" => true,
            _ => false
        };
    }

    internal static void RememberWindow(Item i, Process proc)
    {
        // 同一次运行的匹配提示，不用作启动参数或跨进程操作的句柄。
        try
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            i.WindowToken = Convert.ToBase64String(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                $"{proc.StartTime.ToFileTimeUtc()}/{i.Pid}/{i.H}")));
        }
        catch { }
    }

    public static bool Resolve(Item i, string exe, string cls, bool readPosition = true)
    {
        var kind = exe.ToLowerInvariant() switch
        {
            "winword" => "Word",
            "excel" => "Excel",
            "powerpnt" => "PPT",
            "explorer" => "文件夹",
            _ => null
        };
        if (kind != null)
        {
            if (kind == "文件夹" && cls != "CabinetWClass")
                return false;
            i.Type = kind;
            try
            {
                // Word 正等待用户处理模态框时，避免同步调用文档接口阻塞其他恢复项。
                i.WordBlocked = kind == "Word" && !Native.IsWindowEnabled(i.H);
                if (!i.WordBlocked)
                    i.Path = kind == "文件夹" ? Folder(i.H) : OfficeWindows.Resolve(i.H, kind,
                        readPosition ? w => OfficeWindows.ReadPosition(i, w) : null);
            }
            catch
            {
            }

            if (kind == "Word" && cls == "OpusApp" && !i.WordBlocked)
                i.WordRecoveryName = WordRecovery.RecoveryName(i.Path, Native.Title(i.H));
            if (!Allowed(kind, i.Path))
            {
                i.Type = "未识别";
                i.Path = kind + (kind == "文件夹" ? "（无法确定当前目录）" :
                    "（未取得本地路径，请先保存文件并退出编辑或对话框）");
            }

            return true;
        }

        if (new[]
        {
            "applicationframehost",
            "shellexperiencehost",
            "searchhost",
            "textinputhost",
            "startmenuexperiencehost",
            "systemsettings",
            "dwm",
            "lockapp"
        }.Contains(exe.ToLowerInvariant()))
            return false;
        if (exe.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase))
        {
            using var proc = Process.GetProcessById(i.Pid);
            if (proc.MainModule.FileName.IndexOf(@"\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                i.Type = "Codex";
                i.Path = "Codex";
                return true;
            }
        }

        if (exe.Equals(Foxit.App, StringComparison.OrdinalIgnoreCase) && cls == "classFoxitPhantom" &&
            Foxit.Current(i) is string pdf)
        {
            i.Type = "PDF";
            i.Path = pdf;
            return true;
        }
        i.Type = "应用";
        i.Path = exe;
        if (i.IsWeChat)
            return Native.WeChatMain(i.H);
        if (i.IsBrowser || i.IsYoudao)
            return cls == "Chrome_WidgetWin_1";
        return true;
    }

    internal static string YoudaoPath(string icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        string path = icon.Trim();
        if (path.EndsWith(",0", StringComparison.Ordinal)) path = path.Substring(0, path.Length - 2);
        path = path.Trim().Trim('"');
        if (!Local(path) || Path.GetFileName(path) != "有道云笔记.exe" || !File.Exists(path)) return null;
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.ProductName == "有道云笔记" && info.CompanyName == "网易公司" ? path : null;
    }

    // 快照只提供应用标识。启动文件始终由本机固定安装目录或安装登记确定。
    public static string Installed(Item item)
    {
        if (item.IsYoudao)
        {
            const string registration = @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\e0397fb9-ce0d-5ee5-8455-1e3dc75b4034";
            foreach (var hive in new[] { "HKEY_LOCAL_MACHINE", "HKEY_CURRENT_USER" })
            {
                var exe = YoudaoPath(Microsoft.Win32.Registry.GetValue(hive + registration, "DisplayIcon", null) as string);
                if (exe != null) return exe;
            }
            return null;
        }
        if (item.IsCockpit)
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Cockpit Tools", "cockpit-tools.exe");
        if (item.IsBrowser)
            return Browsers.Installed(item.Path);
        if (!item.IsWeChat)
            throw new Exception("未登记的应用");
        string id = item.Path.Equals("Weixin", StringComparison.OrdinalIgnoreCase) ? "Weixin" : "WeChat";
        string key = @"\SOFTWARE\Tencent\" + id;
        var folders = new List<string>();
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
            folders.Add(Path.Combine(Environment.GetFolderPath(root), "Tencent", id));
        foreach (var hive in new[] { "HKEY_CURRENT_USER", "HKEY_LOCAL_MACHINE" })
            if (Microsoft.Win32.Registry.GetValue(hive + key, "InstallPath", null) is string path && Local(path))
                folders.Add(path);
        return folders.Select(dir => Path.Combine(dir, id + ".exe")).FirstOrDefault(File.Exists);
    }

    public static string Arguments(Item item)
    {
        if (!item.IsBrowser)
            return "";
        if (!item.HasUrls)
            return "--new-window";
        if (!item.Urls.All(Plan.SafeUrl))
            throw new Exception("网址无效，已停止启动浏览器");
        var args = "--new-window " + string.Join(" ", item.Urls.Select(u => "\"" + u + "\""));
        if (args.Length > 31000)
            throw new Exception("网址总长度超限，请分窗口保存");
        return args;
    }

    // 普通程序立即发出启动请求。微信托盘的分步等待交给恢复调度器。
    public static IEnumerable<bool> Launch(Item i, System.Threading.CancellationToken stop = default)
    {
        void StartInstalled(string exe)
        {
            stop.ThrowIfCancellationRequested();
            if (!File.Exists(exe))
                throw new Exception("找不到" + i.Label + "安装文件，请先手动打开");
            if (i.IsBrowser) BrowserExtension.Prepare();
            Process.Start(new ProcessStartInfo(exe, Arguments(i)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
        }

        if (i.IsWeChat)
            return WeChat.OpenOrWake(WeChat.Running, () => Installed(i), () => WeChat.Reveal(stop), StartInstalled);
        if (i.IsYoudao || i.IsCockpit || i.IsBrowser)
        {
            StartInstalled(Installed(i));
            return Array.Empty<bool>();
        }

        if (i.Type == "Codex")
        {
            Process.Start("explorer.exe", @"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App");
            return Array.Empty<bool>();
        }

        if (!Allowed(i.Type, i.Path))
            throw new Exception("请先手动打开对应窗口，再重试");
        if (i.Type == "文件夹")
        {
            if (!Directory.Exists(i.Path))
                throw new Exception("文件夹不存在");
            stop.ThrowIfCancellationRequested();
            // 使用资源管理器“在新窗口中打开”，避免同目录被合并为已有窗口或标签页。
            try
            {
                Process.Start(new ProcessStartInfo(i.Path) { UseShellExecute = true, Verb = "opennewwindow" });
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1155)
            {
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    "/n,\"" + i.Path + "\"");
            }
            return Array.Empty<bool>();
        }

        if (i.Type == "PDF" && !Foxit.DefaultHandler())
            throw new Exception("请用福昕打开对应 PDF 后重试");
        if (!File.Exists(i.Path))
            throw new Exception("文件不存在或暂不可用");
        stop.ThrowIfCancellationRequested();
        Process.Start(new ProcessStartInfo(i.Path) { UseShellExecute = true, Verb = "open" });
        return Array.Empty<bool>();
    }
}
