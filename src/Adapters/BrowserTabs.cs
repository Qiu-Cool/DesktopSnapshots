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
        public string Browser;
    }

    // 仅在新建、保存及恢复浏览器窗口时短暂接收。只绑定回环地址，不依赖管理员的 HTTP 地址预留。
    internal static Group[] Receive(CancellationToken stop = default, IEnumerable<string> requested = null)
    {
        var file = Path.Combine(Browsers.Folder, "pair.js");
        var key = Convert.FromBase64String(File.ReadAllText(file).Split('\'')[1]);
        using var mac = new HMACSHA256(key);
        string Sign(string text) => Convert.ToBase64String(mac.ComputeHash(Encoding.UTF8.GetBytes(text)));
        var server = new TcpListener(IPAddress.Loopback, 48736) { ExclusiveAddressUse = true };
        var clock = Stopwatch.StartNew();
        var pending = new Dictionary<string, (string Browser, string Origin)>();
        var waiting = new HashSet<string>(requested ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var results = new List<Group>();
        try
        {
            server.Start(4);
            while (!stop.IsCancellationRequested && clock.ElapsedMilliseconds < 3500)
            {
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
                    var browser = Browsers.Sender((IPEndPoint)client.Client.RemoteEndPoint, 48736);
                    if (browser == null || (waiting.Count > 0 && !waiting.Contains(browser))) continue;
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
                    while (pos < length && clock.ElapsedMilliseconds < 3500)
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
                    if (groups == null || groups.Any(g => g?.urls == null)) continue;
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

    internal static void Assign(Item[] windows, Group[] groups, Func<IntPtr, string> title)
    {
        var names = windows.ToDictionary(i => i, i => title(i.H));
        foreach (var i in windows)
        {
            i.Urls = null;
            i.WebNotice = "未连接，仅保存窗口";
            var own = groups?.Where(g => string.Equals(g.Browser, i.Path, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (own == null || own.Length == 0) continue;
            i.WebNotice = "无法区分标签页，仅保存窗口";
            bool Matches(string name, Group g) => !string.IsNullOrEmpty(g.title) &&
                (name == g.title || name.StartsWith(g.title + " ", StringComparison.Ordinal));
            var found = own.Where(g => Matches(names[i], g)).ToArray();
            if (found.Length != 1 || names.Count(n => i.Same(n.Key) && Matches(n.Value, found[0])) != 1)
                continue;
            var group = found[0];
            i.Urls = group.urls.Where(Plan.SafeUrl).ToArray();
            int skipped = group.total - i.Urls.Length;
            i.WebNotice = (i.HasUrls ? i.Urls.Length + " 个网址" : "无可保存网址，仅窗口") +
                (skipped > 0 ? "，跳过 " + skipped + " 个标签" : "");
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
            groups = Receive(stop, windows.Select(i => i.Path));
            Assign(windows, groups, Native.Title);
        }
        catch (Exception)
        {
            // 端口占用、扩展未配对或数据损坏时仍可保存布局。
            foreach (var i in windows)
            {
                i.Urls = null;
                i.WebNotice = "未连接，仅保存窗口";
            }
        }
    }
}
