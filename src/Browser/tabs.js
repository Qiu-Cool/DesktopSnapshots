importScripts("pair.js");

const endpoint = "http://127.0.0.1:48736/";
const encode = text => new TextEncoder().encode(text);
const base64 = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes)));
const key = crypto.subtle.importKey("raw", Uint8Array.from(atob(pairKey), c => c.charCodeAt(0)),
    {name: "HMAC", hash: "SHA-256"}, false, ["sign"]);
async function sign(text) {
    return base64(await crypto.subtle.sign("HMAC", await key, encode(text)));
}

function address(tab) {
    try {
        const u = new URL(tab.pendingUrl || tab.url);
        if (["https:", "http:"].includes(u.protocol) && !u.username && !u.password) return u.href;
    } catch {}
    return null;
}

// 本地程序必须先证明持有同一把配对密钥。未通过验证时不枚举标签页。
let busy = false;
async function collect() {
    if (busy) return;
    busy = true;
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 2200);
    const options = {signal: controller.signal, cache: "no-store", redirect: "error", credentials: "omit"};
    try {
        const nonce = base64(crypto.getRandomValues(new Uint8Array(24)));
        const reply = await fetch(endpoint, {...options, method: "POST", headers: {"X-Nonce": nonce}});
        if (!reply.ok || await reply.text() !== await sign("read:" + nonce)) return;
        const all = await chrome.windows.getAll({populate: true, windowTypes: ["normal"]});
        const body = JSON.stringify(all.filter(w => !w.incognito).map(w => ({
            left: w.left, top: w.top, width: w.width, height: w.height, state: w.state,
            title: w.tabs.find(t => t.active)?.title || "",
            urls: w.tabs.map(address).filter(Boolean),
            total: w.tabs.length
        })));
        await fetch(endpoint, {...options, method: "POST", body,
            headers: {"X-Reply-Nonce": nonce, "X-Signature": await sign(nonce + body)}});
    } catch {
        // 桌面快照平时不监听端口。禁止输出网址或请求详情。
    } finally {
        clearTimeout(timer);
        busy = false;
    }
}
chrome.runtime.onStartup.addListener(collect);
chrome.alarms.onAlarm.addListener(collect);
// 扩展休眠后，浏览器失去焦点或切换标签时立即恢复检测。
chrome.windows.onFocusChanged.addListener(collect);
chrome.tabs.onActivated.addListener(collect);
chrome.alarms.create("检查连接", {periodInMinutes: 1});
setInterval(collect, 1000);
setInterval(() => chrome.runtime.getPlatformInfo(() => {}), 20000);
collect();
