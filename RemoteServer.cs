using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aria;

/// <summary>
/// Telefondan kontrol: aynı Wi-Fi ağındaki telefon, QR kodla açtığı sayfadan Aria'ya yazar.
/// Sadece yerel ağdan (özel IP) bağlantı kabul eder, her istek gizli anahtar ister. İnternete açılmaz.
/// </summary>
public sealed class RemoteServer : IDisposable
{
    TcpListener? _listener;
    CancellationTokenSource? _cts;
    readonly Dictionary<string, (DateTime start, int count)> _rate = new();

    public int Port { get; private set; }
    public string Token { get; set; } = "";
    public bool IsRunning => _listener != null;
    public DateTime LastRequest { get; private set; } = DateTime.MinValue;
    public Func<string, Task<string>>? Ask;
    public Func<string, Task<string>>? Command;
    public Func<string>? Status;

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    public static string LocalIp()
    {
        var all = new List<string>();
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = n.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var u in props.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork) all.Add(u.Address.ToString());
            }
        }
        catch { }
        return all.FirstOrDefault(a => a.StartsWith("192.168.") || a.StartsWith("10.") || IsPrivate172(a)) ?? all.FirstOrDefault() ?? "127.0.0.1";
    }

    static bool IsPrivate172(string a)
    {
        var p = a.Split('.');
        return p.Length == 4 && p[0] == "172" && int.TryParse(p[1], out var s) && s >= 16 && s <= 31;
    }

    static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    public bool Start(int preferred = 8765)
    {
        if (_listener != null) return true;
        for (int p = preferred; p < preferred + 10; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                _listener = l;
                Port = p;
                _cts = new CancellationTokenSource();
                _ = AcceptLoop(l, _cts.Token);
                return true;
            }
            catch { }
        }
        return false;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();

    async Task AcceptLoop(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(c));
        }
    }

    sealed class Req
    {
        public string Method = "", Path = "", Query = "", Body = "";
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    }

    static async Task<Req?> ReadAsync(NetworkStream s)
    {
        var buf = new List<byte>();
        var one = new byte[1024];
        int headerEnd = -1;
        while (headerEnd < 0 && buf.Count < 16384)
        {
            int n = await s.ReadAsync(one, 0, one.Length);
            if (n <= 0) return null;
            for (int i = 0; i < n; i++) buf.Add(one[i]);
            var arr = buf.ToArray();
            for (int i = 3; i < arr.Length; i++)
                if (arr[i - 3] == 13 && arr[i - 2] == 10 && arr[i - 1] == 13 && arr[i] == 10) { headerEnd = i + 1; break; }
        }
        if (headerEnd < 0) return null;
        var head = Encoding.UTF8.GetString(buf.GetRange(0, headerEnd).ToArray());
        var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var r = new Req { Method = first[0] };
        var target = first[1];
        int q = target.IndexOf('?');
        r.Path = q < 0 ? target : target[..q];
        r.Query = q < 0 ? "" : target[(q + 1)..];
        foreach (var l in lines.Skip(1))
        {
            int c = l.IndexOf(':');
            if (c > 0) r.Headers[l[..c].Trim()] = l[(c + 1)..].Trim();
        }
        int len = r.Headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var v) ? Math.Min(v, 16384) : 0;
        var body = buf.Skip(headerEnd).ToList();
        while (body.Count < len)
        {
            int n = await s.ReadAsync(one, 0, one.Length);
            if (n <= 0) break;
            for (int i = 0; i < n; i++) body.Add(one[i]);
        }
        r.Body = Encoding.UTF8.GetString(body.Take(len).ToArray());
        return r;
    }

    static async Task WriteAsync(NetworkStream s, int code, string type, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var reason = code switch { 200 => "OK", 401 => "Unauthorized", 404 => "Not Found", 429 => "Too Many Requests", _ => "Error" };
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        var h = Encoding.ASCII.GetBytes(head);
        await s.WriteAsync(h, 0, h.Length);
        await s.WriteAsync(bytes, 0, bytes.Length);
    }

    static string Json(object o) => JsonSerializer.Serialize(o);

    bool TooMany(string ip)
    {
        lock (_rate)
        {
            var now = DateTime.Now;
            if (!_rate.TryGetValue(ip, out var e) || (now - e.start).TotalSeconds > 10) e = (now, 0);
            e.count++;
            _rate[ip] = e;
            return e.count > 40;
        }
    }

    async Task HandleAsync(TcpClient c)
    {
        using (c)
        {
            try
            {
                c.ReceiveTimeout = 8000; c.SendTimeout = 8000;
                var ip = ((IPEndPoint)c.Client.RemoteEndPoint!).Address;
                if (!IsPrivate(ip)) return;
                var s = c.GetStream();
                var req = await ReadAsync(s);
                if (req is null) return;
                if (TooMany(ip.ToString())) { await WriteAsync(s, 429, "application/json", Json(new { error = "çok hızlı" })); return; }

                if (req.Method == "GET" && (req.Path == "/" || req.Path == "/index.html"))
                {
                    await WriteAsync(s, 200, "text/html; charset=utf-8", RemotePage.Html);
                    return;
                }

                req.Headers.TryGetValue("X-Aria-Token", out var tok);
                var qs = req.Query.Split('&').Select(p => p.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                tok ??= qs.TryGetValue("t", out var qt) ? qt : "";
                if (Token.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tok ?? ""), Encoding.UTF8.GetBytes(Token)))
                {
                    await Task.Delay(400);
                    await WriteAsync(s, 401, "application/json", Json(new { error = "yetkisiz" }));
                    return;
                }
                LastRequest = DateTime.Now;

                if (req.Path == "/api/status")
                {
                    await WriteAsync(s, 200, "application/json", Json(new { name = "Aria", status = Status?.Invoke() ?? "" }));
                    return;
                }
                if (req.Method == "POST" && req.Path == "/api/ask" && Ask != null)
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    if (text.Trim().Length == 0) { await WriteAsync(s, 200, "application/json", Json(new { reply = "" })); return; }
                    var reply = await Ask(text.Trim());
                    await WriteAsync(s, 200, "application/json", Json(new { reply }));
                    return;
                }
                if (req.Method == "POST" && req.Path == "/api/cmd" && Command != null)
                {
                    using var doc = JsonDocument.Parse(req.Body);
                    var cmd = doc.RootElement.TryGetProperty("cmd", out var t) ? t.GetString() ?? "" : "";
                    var result = await Command(cmd);
                    await WriteAsync(s, 200, "application/json", Json(new { result }));
                    return;
                }
                await WriteAsync(s, 404, "application/json", Json(new { error = "yok" }));
            }
            catch { }
        }
    }
}

public static class RemotePage
{
    public const string Html = """
<!doctype html>
<html lang="tr"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="theme-color" content="#0A0211"><title>Aria</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#0A0211 radial-gradient(circle at 50% -10%,#2F104F,#0A0211 60%);color:#F3EAFF;font-family:system-ui,Segoe UI,sans-serif;min-height:100vh;display:flex;flex-direction:column}
header{padding:18px 18px 8px;display:flex;align-items:center;gap:12px}
.logo{width:40px;height:40px;border-radius:12px;background:linear-gradient(135deg,#8A3DFF,#6A5FFF);display:grid;place-items:center;font-weight:700;color:#0E041F}
h1{font-size:19px;margin:0;letter-spacing:4px}small{color:#B58FE8;display:block;letter-spacing:1px;font-size:11px}
#st{margin-left:auto;font-size:12px;color:#6A5FFF}
#log{flex:1;overflow:auto;padding:10px 16px;display:flex;flex-direction:column;gap:8px}
.b{max-width:86%;padding:10px 14px;border-radius:14px;font-size:15px;line-height:1.4;white-space:pre-wrap;word-break:break-word}
.me{align-self:flex-end;background:#2b6BFF55;border:1px solid #3d8BFF66}.ai{align-self:flex-start;background:#04651099;border:1px solid #3d7BFF44}
.grid{display:grid;grid-template-columns:repeat(4,1fr);gap:8px;padding:6px 16px}
.grid button{background:#2F0E50;border:1px solid #3d7BFF55;color:#E1CFFF;padding:11px 4px;border-radius:12px;font-size:12.5px}
.grid button:active{background:#952BFF}
form{display:flex;gap:8px;padding:8px 16px calc(14px + env(safe-area-inset-bottom))}
input{flex:1;background:#1F0A30;border:1px solid #3d7BFF66;color:#F3EAFF;border-radius:22px;padding:13px 16px;font-size:16px;outline:none}
form button{background:linear-gradient(90deg,#6A5FFF,#8A3DFF);border:0;border-radius:22px;padding:0 20px;font-weight:700;color:#0E041F}
</style></head><body>
<header><div class="logo">A</div><div><h1>ARIA</h1><small>TELEFON KONTROLÜ</small></div><span id="st">bağlanıyor…</span></header>
<div id="log"></div>
<div class="grid">
<button data-c="play_pause">⏯ Müzik</button><button data-c="next">⏭ Sonraki</button><button data-c="volume_down">🔉 Ses −</button><button data-c="volume_up">🔊 Ses +</button>
<button data-c="mute">🔇 Sessiz</button><button data-c="plugin_start:Marx">⚡ Marx</button><button data-c="game_on">🎮 Oyun</button><button data-c="lock">🔒 Kilitle</button>
</div>
<form id="f"><input id="q" placeholder="Aria'ya yaz…" autocomplete="off"><button>Gönder</button></form>
<script>
const p=new URLSearchParams(location.search);let t=p.get('t')||localStorage.getItem('t')||'';if(p.get('t'))localStorage.setItem('t',t);
const log=document.getElementById('log'),st=document.getElementById('st');
function add(c,x){const d=document.createElement('div');d.className='b '+c;d.textContent=x;log.appendChild(d);log.scrollTop=log.scrollHeight;return d}
async function api(path,body){const r=await fetch(path,{method:body?'POST':'GET',headers:{'X-Aria-Token':t,'Content-Type':'application/json'},body:body?JSON.stringify(body):undefined});
if(r.status==401)throw new Error('Yetkisiz. Bilgisayardaki QR kodu yeniden okut.');if(!r.ok)throw new Error('Hata '+r.status);return r.json()}
api('/api/status').then(j=>{st.textContent='● bağlı';add('ai','Merhaba, ben Aria. '+(j.status||''))}).catch(e=>{st.textContent='● bağlı değil';add('ai',e.message)});
document.getElementById('f').onsubmit=async e=>{e.preventDefault();const q=document.getElementById('q');const v=q.value.trim();if(!v)return;q.value='';add('me',v);const w=add('ai','…');
try{const j=await api('/api/ask',{text:v});w.textContent=j.reply||'(cevap yok)'}catch(x){w.textContent=x.message}};
document.querySelectorAll('[data-c]').forEach(b=>b.onclick=async()=>{try{const j=await api('/api/cmd',{cmd:b.dataset.c});add('ai',j.result||'Tamam.')}catch(x){add('ai',x.message)}});
</script></body></html>
""";
}
