using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Threading;
using System.Runtime.InteropServices;

[assembly: System.Reflection.AssemblyVersion("0.25.0.0")]
[assembly: System.Reflection.AssemblyProduct("桌面快照")]
[assembly: System.Reflection.AssemblyTitle("桌面快照")]

static class Program
{
    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint flags);
    [STAThread]
    static int Main(string[] args)
    {
        SetErrorMode(3);
        try
        {
            if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4)))
                Native.SetProcessDpiAwarenessContext(new IntPtr(-3));
        }
        catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }
        bool updating = args.Length == 1 && args[0] == "--updated";
        if (args.Length > 0 && !updating)
        {
            if (args.Length != 1 || !new[]
            {
                "--360-check",
                "--desktops",
                "--probe",
                "--preview-probe",
                "--tabs-check",
                "--auto-check",
                "--multi-check",
                "--office-check",
                "--startup-check",
                "--check",
                "--p1",
                "--fixture"
            }.Contains(args[0]))
                return 2;
            var dir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\.local\验证"));
            Directory.CreateDirectory(dir);
            var log = Path.Combine(dir, args[0].Substring(2) + ".txt");
            try
            {
                string result;
                if (args[0] == "--360-check")
                    result = BrowserProfile.Enabled360() ? "360 极速 X 配置中存在本目录已启用扩展记录，未测在线连接。" : "未确认本目录已启用记录，无法据此判断是否安装。";
                else if (args[0] == "--desktops")
                {
                    var d = new Desktops();
                    var local = new Desktops(true);
                    var id = local.Active;
                    if (d.Active != id || !d.Ids.Contains(id) || local.Ids.Single() != id)
                        throw new Exception("两种方式读取的当前桌面不一致");
                    result = d.Mode + "，桌面数 " + d.Ids.Length + "，兼容模式归属一致。";
                }
                else if (args[0] == "--probe" || args[0] == "--preview-probe")
                {
                    var d = new Desktops();
                    var items = MainView.ScanWorkspace(null).items;
                    result = d.Mode + "，实际桌面 " + d.Ids.Length + "，当前序号 " + (Array.IndexOf(d.Ids, d.Active) + 1) + "，可见候选总数 " + items.Count + "\n" + string.Join("\n", items.GroupBy(i => i.Number).Select(g => "桌面 " + g.Key + "　" + string.Join("，", g.GroupBy(i => i.IsBrowser || i.IsWeChat ? i.Label : i.Type).Select(b => b.Key + " " + b.Count()))));
                    if (args[0] == "--probe")
                    {
                        var local = new Desktops(true);
                        var subset = Native.Scan(local, readPosition: false);
                        if (subset.Any(i => i.Desktop != local.Ids.Single())) throw new Exception("兼容模式混入其他桌面");
                        result += "\n兼容模式仅当前桌面，候选 " + subset.Count + "，桌面序号 " + local.LocalNumber;
                    }
                    foreach (var id in new[] { "Weixin", "有道云笔记" }.Concat(Browsers.Ids))
                        result += "\n" + id + " 安装路径可用 " + File.Exists(Adapters.Installed(new Item { Type = "应用", Path = id }));
                    result += "\n微信进程存在 " + WeChat.Running() + "，托盘入口 " + WeChat.Owners().Length;
                    result += "，系统托盘按钮 " + WeChat.Owners().Count(h => WeChat.TrayButton(h));
                    result += "，隐藏主窗 " + WeChat.Mains().Count(i => !Native.Visible(i.H));
                    result += "\n可确认福昕 PDF " + items.Count(i => i.Type == "PDF") + "，默认福昕关联 " + Foxit.DefaultHandler();
                    result += "\n可定位 Word " + items.Count(i => i.WordPage > 0) + "，Excel " + items.Count(i => i.SheetName != null);
                    result += "\n可定位幻灯片 " + items.Count(i => i.Type == "PPT" && i.SlideId > 0 && i.SlideNumber > 0);
                    if (args[0] == "--preview-probe")
                        foreach (var i in items.Where(i => i.IsWeChat || i.Type == "Codex"))
                        {
                            if (i.IsWeChat && i.Mode != "最小化")
                            {
                                var blank = Previews.WeChatBlank(i);
                                result += "\n微信 " + i.Mode + (blank == true ? " 检出空框" : blank == false ? " 有内容" : " 取图未能核验");
                                continue;
                            }
                            using var pic = i.Mode == "最小化" ? null : Previews.Timed(i);
                            result += "\n" + i.Label + " " + i.Mode + " 可取图 " + (pic != null);
                        }
                }
                else
                    result = Checks.Run(args[0], dir);
                File.WriteAllText(log, result);
                return 0;
            }
            catch (Exception e)
            {
                File.WriteAllText(log, e.ToString());
                return 1;
            }
        }

        try
        {
            using var single = new Mutex(true, @"Local\DesktopSnapshots-9D41D", out var first);
            if (!first)
            {
                if (updating) return 3;
                MessageBox.Show("工具已在运行，请使用原窗口。", "桌面快照");
                return 0;
            }

            var app = new Application();
            var home = AppDomain.CurrentDomain.BaseDirectory;
            var store = Store.OpenFolder(home, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopSnapshots"));
            try { BrowserExtension.Prepare(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            { store.PairingFailed(ex.Message); }
            var view = new MainView(store);
            view.PrepareStartup(updating);
            if (updating)
            {
                view.ShowActivated = false;
                view.WindowState = WindowState.Minimized;
            }
            return app.Run(view);
        }
        catch (Exception e)
        {
            if (!updating) MessageBox.Show(e.Message + "\n请将程序完整解压到有写入权限的文件夹。", "桌面快照");
            return 1;
        }
    }

}
