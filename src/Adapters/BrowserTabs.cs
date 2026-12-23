using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;

static class BrowserTabs
{
    [DataContract]
    internal class Group
    {
        [DataMember] public string title;
        [DataMember] public string[] urls;
        [DataMember] public int total;
        [DataMember] public int left, top, width, height;
        [DataMember] public string state;
        public string Browser;
    }

    // 采集限时接收。安装向导保持同一个监听，直到连接或用户取消。
    internal static Group[] Receive(CancellationToken stop = default, IEnumerable<string> requested = null, HashSet<string> heard = null,
        bool continuous = false, Action onListening = null, int port = 48736)
    {
        using var mac = new HMACSHA256(BrowserExtension.Prepare());
        string Sign(string text) => Convert.ToBase64String(mac.ComputeHash(Encoding.UTF8.GetBytes(text)));
        var server = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        var clock = Stopwatch.StartNew();
        var pending = new Dictionary<string, (string Browser, string Origin)>();
        var waiting = new HashSet<string>(requested ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var results = new List<Group>();
        try
        {
            server.Start(4);
            onListening?.Invoke();
            while (!stop.IsCancellationRequested)
            {
                if (clock.ElapsedMilliseconds >= 4500)
                {
                    if (!continuous) break;
                    // 到期仅清除旧的配对请求，避免反复释放、绑定独占端口。
                    pending.Clear();
                    clock.Restart();
                }
                if (!server.Pending())
                {
                    stop.WaitHandle.WaitOne(20);
                    continue;
                }
                using var client = server.AcceptTcpClient();
                client.ReceiveTimeout = client.SendTimeout = 650;
                try
                {
                    using var stream = new BufferedStream(client.GetStream());
                    var headers = Headers(stream);
                    if (headers == null || !headers.TryGetValue("Origin", out var source) ||
                        !source.StartsWith("chrome-extension://", StringComparison.Ordinal))
                        continue;
                    var browser = Browsers.Sender((IPEndPoint)client.Client.RemoteEndPoint, port);
                    if (browser == null) continue;
                    if (waiting.Count > 0 && !waiting.Contains(browser))
                    {
                        if (headers.ContainsKey("X-Nonce")) heard?.Add(browser);
                        continue;
                    }
                    void Reply(string data)
                    {
                        var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nCache-Control: no-store\r\nContent-Length: " +
                            data.Length + "\r\n\r\n" + data);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                    if (headers.TryGetValue("X-Nonce", out var challenge) && challenge.Length == 32)
                    {
                        if (pending.Count >= 128) continue;
                        heard?.Add(browser);
                        pending[challenge] = (browser, source);
                        Reply(Sign("read:" + challenge));
                        continue;
                    }
                    if (!headers.TryGetValue("X-Reply-Nonce", out var nonce))
                    {
                        // 兼容已运行的 1.0 扩展，只接受唯一的待答请求。
                        var legacy = pending.Where(p => p.Value == (browser, source)).ToArray();
                        if (legacy.Length != 1) continue;
                        nonce = legacy[0].Key;
                    }
                    if (!pending.TryGetValue(nonce, out var from) || from != (browser, source) ||
                        !headers.TryGetValue("X-Signature", out var signature) ||
                        !headers.TryGetValue("Content-Length", out var size) || !int.TryParse(size, out var length) ||
                        length < 2 || length > 2000000)
                        continue;
                    var body = new byte[length];
                    int pos = 0;
                    while (pos < length && clock.ElapsedMilliseconds < 4500)
                    {
                        int n = stream.Read(body, pos, length - pos);
                        if (n == 0)
                            break;
                        pos += n;
                    }
                    if (pos != length || signature != Sign(nonce + Encoding.UTF8.GetString(body)))
                        continue;
                    Reply("");
                    using var data = new MemoryStream(body);
                    pending.Remove(nonce);
                    var groups = (Group[])new DataContractJsonSerializer(typeof(Group[])).ReadObject(data);
                    if (groups == null || (continuous && groups.Length == 0) || groups.Any(g => g?.urls == null)) continue;
                    foreach (var g in groups) g.Browser = browser;
                    results.AddRange(groups);
                    waiting.Remove(browser);
                    if (waiting.Count == 0) break;
                }
                catch (SerializationException) { /* 单个来源的错误不影响其他浏览器。 */ }
                catch (IOException) { /* 浏览器取消请求或预连接断开，仍在时限内则继续。 */ }
            }
            return results.Count > 0 ? results.ToArray() : null;
        }
        finally { server.Stop(); }
    }

    // 扩展固定使用短连接和定长 POST。拒绝分块、重复字段及超长头部。
    static Dictionary<string, string> Headers(Stream stream)
    {
        var raw = new StringBuilder();
        var clock = Stopwatch.StartNew();
        while (raw.Length < 16384 && clock.ElapsedMilliseconds < 700)
        {
            int c = stream.ReadByte();
            if (c < 0)
                return null;
            raw.Append((char)c);
            int n = raw.Length;
            if (n < 4 || c != '\n' || raw[n - 2] != '\r' || raw[n - 3] != '\n' || raw[n - 4] != '\r')
                continue;
            var lines = raw.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 || lines[0] != "POST / HTTP/1.1")
                return null;
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int split = line.IndexOf(':');
                if (split <= 0)
                    return null;
                var name = line.Substring(0, split);
                if (result.ContainsKey(name))
                    return null;
                result.Add(name, line.Substring(split + 1).Trim());
            }
            return result.ContainsKey("Transfer-Encoding") ? null : result;
        }
        return null;
    }

    // 活动页标题可能带浏览器后缀、方向符或通知数。不靠窗口枚举顺序分配网址。
    static string Title(string value) => (value ?? "").Trim().Trim('\u200e', '\u200f', '\u202a', '\u202c').Trim();

    static bool MatchTitle(string name, Group g)
    {
        var page = Title(g.title);
        if (page.Length == 0) return false;
        return name == page || (name.StartsWith(page, StringComparison.Ordinal) && name.Length > page.Length &&
            (char.IsWhiteSpace(name[page.Length]) || "-–—|".Contains(name[page.Length])));
    }

    static bool SameBounds(Item item, Group group)
    {
        if (group.state == "minimized") return item.Mode == "最小化";
        if (item.Mode == "最小化" || group.width <= 0 || group.height <= 0 || item.Rect.Width < 1) return false;
        double scale = Native.Scale(item.H);
        var r = item.Rect;
        bool Near(int px, int dip) => Math.Abs(px - dip * scale) <= 10;
        return Near(r.Left, group.left) && Near(r.Top, group.top) &&
            Near(r.Width, group.width) && Near(r.Height, group.height);
    }

    internal static void Assign(Item[] windows, Group[] groups, Func<IntPtr, string> title, HashSet<string> heard = null)
    {
        var names = windows.ToDictionary(i => i, i => Title(title(i.H)));
        foreach (var byBrowser in windows.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
        {
            var own = (groups ?? Array.Empty<Group>()).Where(g =>
                string.Equals(g.Browser, byBrowser.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            var matches = new Dictionary<Item, Group>();
            foreach (var i in byBrowser)
            {
                i.Urls = null;
                i.WebNotice = heard?.Contains(i.Path) == true ? "未连接，请重新加载本目录的扩展" : "未连接，暂未收到扩展响应。请确认当前账号已启用扩展，再重新检测";
                if (own.Length == 0)
                {
                    var other = heard?.FirstOrDefault(id => Browsers.Supports(id) && !id.Equals(i.Path, StringComparison.OrdinalIgnoreCase));
                    if (other != null && !heard.Contains(i.Path))
                        i.WebNotice = "未连接，检测到 " + Browsers.Name(other) + " 的扩展。请在 " + i.Label + " 当前账号下检查扩展是否启用";
                    continue;
                }
                i.WebNotice = "无法区分窗口，请切换到不同标题的标签页后重新检测";
                var found = own.Where(g => MatchTitle(names[i], g)).ToArray();
                if (found.Length > 1)
                {
                    var longest = found.Max(g => Title(g.title).Length);
                    found = found.Where(g => Title(g.title).Length == longest).ToArray();
                }
                // 跨桌面最大化时标题和矩形可能完全一致。仅当整批窗口连标签顺序和总数都相同，
                // 且窗口数量双向吻合时，共用这份内容。不给不同网址的同标题窗口猜顺序。
                if (found.Length > 1 && found[0].urls.Length > 0 &&
                    found.All(g => g.total == found[0].total && g.urls.SequenceEqual(found[0].urls)) &&
                    byBrowser.Count(x => MatchTitle(names[x], found[0])) == found.Length &&
                    byBrowser.Where(x => MatchTitle(names[x], found[0])).All(x =>
                        own.Where(g => MatchTitle(names[x], g)).SequenceEqual(found)))
                {
                    matches.Add(i, new Group { urls = found[0].urls, total = found[0].total });
                    continue;
                }
                if (found.Length != 1 || byBrowser.Count(x => MatchTitle(names[x], found[0])) != 1)
                {
                    // 同名页只接受双向唯一的窗口位置，重叠、隐私窗口及信息不足时不猜测。
                    var candidates = found.Length == 0 ? own.Where(g => string.IsNullOrWhiteSpace(g.title)) : found.AsEnumerable();
                    found = candidates.Where(g => SameBounds(i, g)).ToArray();
                    if (found.Length != 1 || byBrowser.Count(x => SameBounds(x, found[0])) != 1) continue;
                }
                matches.Add(i, found[0]);
            }
            foreach (var match in matches)
            {
                var i = match.Key;
                var group = match.Value;
                if (matches.Values.Count(g => g == group) != 1) continue;
                i.Urls = group.urls.Where(Plan.SafeUrl).ToArray();
                int skipped = group.total - i.Urls.Length;
                i.WebNotice = (i.HasUrls ? i.Urls.Length + " 个网址" : "没有可保存的 HTTP(S) 网页") +
                    (skipped > 0 ? "，跳过 " + skipped + " 个标签" : "");
            }
        }
    }

    public static void Read(IEnumerable<Item> list, CancellationToken stop = default)
    {
        var windows = list.Where(i => i.IsBrowser).ToArray();
        if (windows.Length == 0)
            return;
        Group[] groups = null;
        try
        {
            var heard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            groups = Receive(stop, windows.Select(i => i.Path), heard);
            Assign(windows, groups, Native.Title, heard);
        }
        catch (Exception ex)
        {
            // 端口占用、扩展未配对或数据损坏时仍可保存布局。
            foreach (var i in windows)
            {
                i.Urls = null;
                i.WebNotice = ex is SocketException ? "连接端口被占用，请稍后重新检测" : "未连接，请检查扩展文件后重新检测";
            }
        }
    }
}
