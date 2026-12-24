using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;

// 真实测试仅由显式命令触发，使用独立进程和临时样本。无桌面切换操作。
static class MoveCheck
{
    sealed class Fixture : Form
    {
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x00040000;
                return p;
            }
        }
    }

    public static string Window()
    {
        var area = SystemInformation.VirtualScreen;
        using var f = new Fixture
        {
            Text = "桌面快照 · 临时验证",
            StartPosition = FormStartPosition.Manual,
            Location = new Point(area.Right - 1, area.Top + 32),
            Size = new Size(320, 180),
            BackColor = Color.Teal
        };
        f.Controls.Add(new Label { Text = "窗口画面测试", AutoSize = true, Left = 15, Top = 24, ForeColor = Color.White });
        using var t = new System.Windows.Forms.Timer
        {
            Interval = 25000
        };
        t.Tick += (s, e) => f.Close();
        t.Start();
        Application.Run(f);
        return "临时窗口已退出";
    }

    public static string Run()
    {
        var d = new Desktops();
        Guid start = d.Active;
        var others = d.Ids.Where(x => x != start).ToList();
        if (others.Count != 1)
            throw new Exception("需要至少两个现有桌面。");
        var before = Native.GetForegroundWindow();
        using var child = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--fixture") { UseShellExecute = false, CreateNoWindow = true });
        try
        {
            IntPtr h = IntPtr.Zero;
            for (int k = 0; k < 40; k++)
            {
                Thread.Sleep(125);
                child.Refresh();
                h = Native.Order().FirstOrDefault(w => Native.Pid(w) == child.Id && Native.Class(w).StartsWith("WindowsForms10.Window.") && Native.Visible(w));
                if (h != IntPtr.Zero)
                    break;
            }

            Thread.Sleep(500);
            if (h == IntPtr.Zero || Native.Pid(h) != child.Id || d.Of(h) != start)
                throw new Exception("未找到独立测试窗口");
            int moves = 0, pictures = 0;
            void Verify()
            {
                if (d.Active != start || Native.GetForegroundWindow() != before)
                    throw new Exception("前台发生变化，中止验证。");
            }

            foreach (var target in others)
            {
                for (int k = 0; k < 3; k++)
                {
                    foreach (var dest in new[]
                    {
                        target,
                        start
                    }

                    )
                    {
                        Verify();
                        if (child.HasExited || child.Id != Native.Pid(h))
                            throw new Exception("测试窗口已退出。");
                        d.Place(new Item { H = h, Pid = child.Id }, dest, () => !child.HasExited && Native.Pid(h) == child.Id, default);
                        Thread.Sleep(250);
                        Verify();
                        if (d.Of(h) != dest)
                            throw new Exception("回读桌面不符。");
                        moves++;
                        var i = new Item
                        {
                            H = h,
                            Pid = child.Id,
                            Desktop = dest,
                            Number = Array.IndexOf(d.Ids, dest) + 1
                        };
                        Native.Read(i);
                        var test = Previews.Render(new[] { i }, i.Rect, Previews.Timed);
                        if (test.Image != null)
                            pictures++;
                    }
                }
            }

            return $"仅操作独立测试窗口。桌面数 {d.Ids.Length}，移动成功 {moves} 次，非空截图 {pictures} 次，前台及当前桌面未变。";
        }
        finally
        {
            if (!child.HasExited)
            {
                child.CloseMainWindow();
                if (!child.WaitForExit(1200) && !child.HasExited)
                    child.Kill();
            }
        }
    }
}
