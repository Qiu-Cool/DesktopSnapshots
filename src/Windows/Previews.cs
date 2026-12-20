using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Threading;
using System.Runtime.InteropServices;

static class Previews
{
    [DllImport("user32")]
    static extern IntPtr GetWindowDC(IntPtr h);
    [DllImport("user32")]
    static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32")]
    static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr source, int left, int top, int operation);

    // 只读该窗口的绘图表面，不能用屏幕相同坐标代替后台窗口。
    static bool CopySurface(Item item, IntPtr dc)
    {
        var source = GetWindowDC(item.H);
        if (source == IntPtr.Zero) return false;
        try { return BitBlt(dc, 0, 0, item.Rect.Width, item.Rect.Height, source, 0, 0, 0x00CC0020); }
        finally { ReleaseDC(item.H, source); }
    }

    static Bitmap Capture(Item item, uint flags)
    {
        if (!Native.Valid(item))
            return null;
        var r = item.Rect;
        if (r.Width < 1 || r.Height < 1 || (long)r.Width * r.Height > 24000000)
            return null;
        var pic = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
        bool ok = false;
        try
        {
            using (var g = Graphics.FromImage(pic))
            {
                var dc = g.GetHdc();
                try
                {
                    ok = flags == uint.MaxValue ? CopySurface(item, dc) : Native.PrintWindow(item.H, dc, flags);
                }
                finally
                {
                    g.ReleaseHdc(dc);
                }
            }

            if (ok && Native.Valid(item) && Native.Visible(item.H)) return pic;
        }
        catch { }
        pic.Dispose();
        return null;
    }

    internal static Bitmap Best(Item i, bool keepFlat, Func<uint, Bitmap> read)
    {
        // 微信 Qt 常规绘制可取到内容，Chromium 优先请求完整渲染。
        Bitmap flat = null;
        foreach (uint flag in i.IsWeChat ? new uint[] { 0, 2, uint.MaxValue } : new uint[] { 2, 0, uint.MaxValue })
        {
            var pic = read(flag);
            if (pic == null) continue;
            if (HasContent(pic))
            {
                flat?.Dispose();
                return pic;
            }
            if (keepFlat && (flat == null || pic.GetPixel(pic.Width / 2, pic.Height / 2).GetBrightness() > 0.05f))
            {
                flat?.Dispose();
                flat = pic;
            }
            else pic.Dispose();
        }
        return flat;
    }

    public static Bitmap Timed(Item i) => Timed(i, false);

    static Bitmap Timed(Item i, bool keepFlat)
    {
        var task = Task.Run(() => Best(i, keepFlat, flags => Capture(i, flags)));
        if (task.Wait(1800))
            return task.Result;
        task.ContinueWith(t =>
        {
            if (t.Status == TaskStatus.RanToCompletion)
                t.Result?.Dispose();
        });
        return null;
    }

    internal static bool HasContent(Bitmap pic)
    {
        // 只采样内区，忽略圆角、阴影、标题栏和边框，避免把灰色外壳判作已加载。
        var baseline = pic.GetPixel(pic.Width / 2, pic.Height / 2);
        int different = 0;
        for (int y = 6; y < 39; y++)
            for (int x = 2; x < 63; x++)
            {
                var c = pic.GetPixel(x * pic.Width / 64, y * pic.Height / 40);
                if (Math.Abs(c.R - baseline.R) + Math.Abs(c.G - baseline.G) + Math.Abs(c.B - baseline.B) > 30 &&
                    ++different >= 8)
                    return true;
            }
        return false;
    }

    public static bool? WeChatBlank(Item item)
    {
        using var pic = Timed(item, true);
        if (pic == null)
            return null;
        if (HasContent(pic))
            return false;
        // 全黑也可能是受保护窗口，不据此重复启动微信。
        return pic.GetPixel(pic.Width / 2, pic.Height / 2).GetBrightness() < 0.05f ? (bool?)null : true;
    }

    public static bool? WaitForWeChat(Item item, CancellationToken stop)
    {
        for (int n = 0; n < 5 && !stop.IsCancellationRequested; n++)
        {
            var blank = WeChatBlank(item);
            if (blank == false)
                return true;
            if (!Native.Valid(item)) return false;
            if (blank == null && n >= 1) return null;
            Native.RefreshWeChat(item);
            if (stop.WaitHandle.WaitOne(350))
                break;
        }
        return false;
    }

    [DllImport("dwmapi")]
    static extern int DwmFlush();

    static byte[] Encode(Bitmap pic)
    {
        using var buf = new MemoryStream();
        pic.Save(buf, ImageFormat.Png);
        return buf.ToArray();
    }

    internal static void Remember(Item item, Bitmap pic)
    {
        double scale = Math.Min(1, Math.Min(960d / pic.Width, 640d / pic.Height));
        using var small = new Bitmap(Math.Max(1, (int)(pic.Width * scale)), Math.Max(1, (int)(pic.Height * scale)));
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(pic, 0, 0, small.Width, small.Height);
        }
        item.Thumbnail = Convert.ToBase64String(Encode(small));
    }

    static Bitmap Single(Item i)
    {
        var pic = Timed(i);
        if (pic == null && (i.IsWeChat || i.Type == "Codex"))
        {
            Thread.Sleep(140);
            pic = Timed(i);
        }
        if (pic != null)
        {
            try { Remember(i, pic); }
            catch (ExternalException) { /* 单窗缩略图编码失败仍可合成桌面。 */ }
        }
        return pic;
    }

    public static void Fill(Snapshot s, bool full, Guid active, Action<bool> hideTool, bool visitAll = false)
    {
        var bounds = SystemInformation.VirtualScreen;
        if (!full)
        {
            foreach (var group in s.Groups)
                s.Images.Add(Render(group, bounds, Single));
            return;
        }

        if ((long)bounds.Width * bounds.Height > 48000000)
            throw new Exception("屏幕范围过大，请改用仅截所选窗口");
        var d = new Desktops();
        using var screen = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        hideTool(true);
        try
        {
            if (d.Active != active) throw new Exception("当前桌面已切换，请重新保存");
            using var visit = visitAll ? new DesktopVisit(() => d.Active, d.SwitchTo) : null;
            void Shoot(Guid expected)
            {
                Thread.Sleep(220);
                DwmFlush();
                if (d.Active != expected) throw new Exception("当前桌面已切换，请重新保存");
                using var g = Graphics.FromImage(screen);
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                if (d.Active != expected) throw new Exception("当前桌面已切换，请重新保存");
            }
            if (!visitAll) Shoot(active);
            foreach (var group in s.Groups.OrderByDescending(g => g.Key == active))
            {
                if (!visitAll && group.Key != active) continue;
                if (visitAll)
                {
                    visit.Enter(group.Key);
                    Shoot(group.Key);
                }
                s.Images.Add(new Preview { Desktop = group.Key, Full = true, Individual = true, Image = Encode(screen) });
                foreach (var i in group.Where(i => i.Mode != "最小化"))
                    Single(i)?.Dispose();
            }
        }
        finally { hideTool(false); }
        if (visitAll) return;

        var bars = Native.Order().Where(h => Native.Visible(h) &&
            (Native.Class(h) == "Shell_TrayWnd" || Native.Class(h) == "Shell_SecondaryTrayWnd"))
            .Select(h => Rectangle.Intersect(Native.Bounds(h), bounds))
            .Where(r => r.Width > 0 && r.Height > 0).ToArray();
        using var background = s.Groups.Any(g => g.Key != active) ? Background(bounds) : null;
        foreach (var group in s.Groups.Where(g => g.Key != active))
            s.Images.Add(Render(group, bounds, Single, screen, bars, background));
    }

    static Bitmap Background(Rectangle bounds)
    {
        foreach (var h in Native.Order())
        {
            if (!Native.Visible(h) || Native.Bounds(h) != bounds ||
                (Native.Class(h) != "Progman" && Native.Class(h) != "WorkerW"))
                continue;
            var pic = Timed(new Item { H = h, Pid = Native.Pid(h), Rect = bounds });
            if (pic != null)
                return pic;
        }
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            using var wallpaper = Image.FromFile(path);
            return new Bitmap(wallpaper, bounds.Size);
        }
        catch { return null; }
    }

    public static Preview Render(IEnumerable<Item> items, Rectangle bounds, Func<Item, Bitmap> source,
        Bitmap screen = null, Rectangle[] bars = null, Bitmap background = null)
    {
        var all = items.OrderByDescending(i => i.Z).ToArray();
        int count = 0, missing = 0;
        var result = new Preview
        {
            Desktop = all[0].Desktop, Full = screen != null, Composite = screen != null, Individual = true
        };
        double scale = screen != null ? 1d : Math.Min(1120d / bounds.Width, 700d / bounds.Height);
        using var output = new Bitmap((int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale));
        using (var g = Graphics.FromImage(output))
        {
            g.Clear(Color.FromArgb(226, 234, 238));
            if (background != null)
                g.DrawImageUnscaled(background, Point.Empty);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            foreach (var i in all)
            {
                if (i.Mode == "最小化")
                    continue;

                try
                {
                    using var pic = source(i);
                    if (pic == null || (i.IsWeChat && !HasContent(pic)))
                    {
                        missing++;
                        continue;
                    }

                    var r = i.Rect;
                    g.DrawImage(pic, (int)Math.Round((r.X - bounds.X) * scale), (int)Math.Round((r.Y - bounds.Y) * scale), (int)Math.Round(r.Width * scale), (int)Math.Round(r.Height * scale));
                    count++;
                }
                catch
                {
                    missing++;
                }
            }
            if (screen != null)
                foreach (var bar in bars)
                {
                    var r = bar;
                    r.Offset(-bounds.X, -bounds.Y);
                    g.DrawImage(screen, r, r, GraphicsUnit.Pixel);
                }
        }

        if (count > 0 || screen != null)
            result.Image = Encode(output);
        result.Note = missing > 0 ? "缺少 " + missing + " 扇窗口画面" : null;
        return result;
    }
}
