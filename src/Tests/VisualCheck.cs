using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Controls;
using VisualTreeHelper = System.Windows.Media.VisualTreeHelper;
using System.Windows.Media.Imaging;

static class VisualCheck
{
    static Bitmap Fixture(Item item)
    {
        var b = new Bitmap(item.Rect.Width, item.Rect.Height);
        using var g = Graphics.FromImage(b);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.White);
        using var font = new Font("Microsoft YaHei UI", 15);
        using var title = new Font("Microsoft YaHei UI", 32, FontStyle.Bold);
        var accent = item.Type switch
        {
            "Excel" => Brushes.SeaGreen,
            "PPT" => Brushes.IndianRed,
            "Word" => Brushes.SteelBlue,
            _ => Brushes.DarkSlateGray
        };
        g.FillRectangle(accent, 0, 0, b.Width, 54);
        g.DrawString(item.Label + "    ·    示例", font, Brushes.White, 18, 12);
        g.DrawString("文件       开始       插入       视图       帮助", font, Brushes.DimGray, 20, 74);
        g.FillRectangle(Brushes.WhiteSmoke, 0, 122, b.Width, b.Height - 122);
        g.FillRectangle(Brushes.White, 26, 148, b.Width - 52, b.Height - 174);
        if (item.Type == "Excel")
        {
            for (int row = 0; row < 14; row++)
                for (int col = 0; col < 6; col++)
                {
                    int x = 26 + col * 145, y = 148 + row * 45;
                    g.DrawRectangle(Pens.LightGray, x, y, 145, 45);
                    g.DrawString(row == 0 ? new[] { "地区", "一季度", "二季度", "三季度", "四季度", "合计" }[col] : col == 0 ? "区域 " + row : (145 + row * 21 + col * 32).ToString(), font, row == 0 ? accent : Brushes.DimGray, x + 12, y + 6);
                }
        }
        else if (item.Type == "文件夹")
        {
            for (int row = 0; row < 6; row++)
            {
                g.FillRectangle(Brushes.Goldenrod, 58, 198 + row * 60, 32, 23);
                g.DrawString(new[] { "用户调研", "汇报材料", "会议记录", "渠道分析", "图表素材", "历史版本" }[row], font, Brushes.DimGray, 106, 192 + row * 60);
            }
        }
        else
        {
            g.DrawString(item.Type == "PPT" ? "季度经营回顾" : item.Label.Split('.')[0], title, accent, 65, 206);
            for (int k = 0; k < 7; k++)
            {
                if (item.Type == "PPT")
                    g.FillRectangle(accent, 80 + k * 101, 560 - 30 * k, 64, 120 + 30 * k);
                else
                    g.FillRectangle(Brushes.Gainsboro, 70, 326 + k * 50, Math.Max(24, b.Width - 170 - (k % 3) * 54), 10);
            }
        }

        g.DrawRectangle(Pens.Gray, 0, 0, b.Width - 1, b.Height - 1);
        return b;
    }

    static void CheckTags(System.Windows.DependencyObject root)
    {
        var found = new System.Collections.Generic.List<string>();
        void Visit(System.Windows.DependencyObject node)
        {
            if (node is Border b && b.Background?.ToString() == "#FFEFF1F2" && b.Child is TextBlock t)
            {
                if (t.Foreground.ToString() != "#FF096B61" || t.FontSize != 12 ||
                    b.ToolTip as string != t.Text || b.ActualWidth <= 12 ||
                    !(VisualTreeHelper.GetParent(b) is WrapPanel row) || !(row.Children[0] is TextBlock))
                    throw new Exception("窗口标签样式或位置不一致");
                found.Add(t.Text);
            }
            for (int n = 0; n < VisualTreeHelper.GetChildrenCount(node); n++)
                Visit(VisualTreeHelper.GetChild(node, n));
        }
        Visit(root);
        foreach (var tag in new[] { "第 23 页", "第 12 页", "各地区渠道季度汇总与年度销售明细",
            "进度统计 11.28 (2)", "仅窗口无网址", "无法存快照", "最小化", "无单窗图" })
            if (!found.Contains(tag)) throw new Exception("缺少窗口标签 " + tag);
    }

    public static void Run(string root, string dir)
    {
        var store = new Store(Path.Combine(dir, "界面"));
        var s = new Snapshot
        {
            Name = "季度汇报 · 演示"
        };
        Guid[] ids =
        {
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid()
        };
        void Add(int d, string type, string path, Rectangle r) => s.Items.Add(new Item { Desktop = ids[d - 1], Number = d, Type = type, Path = path, Mode = "普通", Z = s.Items.Count, Rect = r, Normal = r });
        Add(1, "Word", "访谈记录.docx", new Rectangle(810, 340, 715, 530));
        Add(1, "PPT", "季度汇报.pptx", new Rectangle(12, 56, 1110, 822));
        Add(2, "文件夹", @"D:\调研资料", new Rectangle(1020, 60, 525, 610));
        Add(2, "Excel", "渠道数据.xlsx", new Rectangle(12, 68, 1250, 815));
        Add(3, "Word", "项目备忘.docx", new Rectangle(330, 55, 930, 830));
        using (var paper = new Bitmap(1600, 900))
        {
            var area = new Rectangle(0, 0, 1600, 900);
            using (var g = Graphics.FromImage(paper))
            using (var sky = new System.Drawing.Drawing2D.LinearGradientBrush(area, Color.CornflowerBlue, Color.LightSkyBlue, 65f))
            using (var font = new Font("Microsoft YaHei UI", 24, GraphicsUnit.Pixel))
            {
                g.FillRectangle(sky, area);
                g.FillRectangle(Brushes.AliceBlue, 0, 0, 1600, 42);
                g.FillRectangle(Brushes.DodgerBlue, 12, 8, 26, 26);
                g.DrawString("开始", font, Brushes.DarkSlateGray, 48, 5);
                g.DrawString("11:36", font, Brushes.DarkSlateGray, 1490, 5);
            }
            foreach (var g in s.Groups)
                s.Images.Add(Previews.Render(g, area, Fixture, paper, new[] { new Rectangle(0, 0, 1600, 42) }, paper));
        }
        foreach (var item in s.Items)
        {
            using var frame = Fixture(item);
            Previews.Remember(item, frame);
            if (item.Type == "PPT") item.SlideNumber = 23;
            if (item.Type == "Word") item.WordPage = 12;
            if (item.Type == "Excel") item.SheetName = "各地区渠道季度汇总与年度销售明细";
        }

        Add(1, "Excel", "进度统计.xlsx", new Rectangle(0, 0, 800, 500));
        s.Items.Last().SheetName = "进度统计 11.28 (2)";
        Add(2, "应用", "chrome", new Rectangle(0, 0, 800, 500));
        Add(2, "应用", "WeChatAppEx", new Rectangle(0, 0, 800, 500));
        foreach (var item in s.Items.Skip(5))
        {
            using var frame = Fixture(item);
            Previews.Remember(item, frame);
        }
        Add(1, "PDF", "用户研究.pdf", new Rectangle(0, 0, 800, 500));
        s.Items.Last().Mode = "最小化";
        Add(3, "文件夹", @"D:\参考资料", new Rectangle(0, 0, 800, 500));
        store.Save(s);
        store.Configure(s.Id);
        var view = new MainView(store);
        var rootView = view.Surface;
        foreach (int width in new[]
        {
            1100,
            800
        }

        )
        {
            var size = new System.Windows.Size(width, 790);
            rootView.Measure(size);
            rootView.Arrange(new System.Windows.Rect(size));
            rootView.UpdateLayout();
            CheckTags(rootView);
            var selector = view.StartupSelector;
            if (selector.ActualHeight < 30 || selector.Text != s.Name)
                throw new Exception("启动快照选择框未完整显示");
            var bitmap = new RenderTargetBitmap(width, 790, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(rootView);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(root, "客户端-" + width + ".png"));
            png.Save(stream);
        }

        view.Close();
        StartupCheck.ColdEdit(store, s);
    }
}
