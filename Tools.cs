using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

/// <summary>Arayüze ait işleri (onay penceresi, pano, ekran görüntüsü, seslendirme) araçlara bağlar.</summary>
public sealed class ToolHost
{
    public Func<string, Task<bool>> Confirm = _ => Task.FromResult(false);
    public Func<Task<string?>> GetClipboard = () => Task.FromResult<string?>(null);
    public Func<string, Task> SetClipboard = _ => Task.CompletedTask;
    public Func<Task<byte[]?>> CaptureScreen = () => Task.FromResult<byte[]?>(null);
    public Func<string, Task> ReadAloud = _ => Task.CompletedTask;
    public Action<bool> SetGameMode = _ => { };
    public Func<string> SystemSummary = () => "";
    public Func<Task<string>> WeatherSummary = () => Task.FromResult("");
    public Func<bool, Task<string>> Meeting = _ => Task.FromResult("");
    public Func<GeminiClient?> Gemini = () => null;
    public Func<string, bool, string> Plugin = (_, _) => "Eklenti sistemi hazır değil.";
}

public static class ToolDefs
{
    static Dictionary<string, object> P(string type, string desc) => new() { ["type"] = type, ["description"] = desc };

    static object Fn(string name, string desc, Dictionary<string, object>? props = null, params string[] req)
    {
        var d = new Dictionary<string, object> { ["name"] = name, ["description"] = desc };
        if (props is { Count: > 0 })
        {
            var par = new Dictionary<string, object> { ["type"] = "object", ["properties"] = props };
            if (req.Length > 0) par["required"] = req;
            d["parameters"] = par;
        }
        return d;
    }

    static Dictionary<string, object> A(params (string k, Dictionary<string, object> v)[] items)
    {
        var d = new Dictionary<string, object>();
        foreach (var (k, v) in items) d[k] = v;
        return d;
    }

    public static readonly object[] All =
    {
        Fn("open_app", "Bilgisayarda bir uygulamayı açar (Chrome, Discord, Spotify, Not Defteri, Steam gibi).", A(("name", P("string", "Uygulamanın adı"))), "name"),
        Fn("list_installed_apps", "Bilgisayarda kurulu uygulamaları listeler (Başlat menüsündeki tüm uygulamalar). Bir uygulamanın tam adını bilmiyorsan önce bunu kullan.", A(("query", P("string", "Ada göre filtre (isteğe bağlı)")))),
        Fn("list_open_windows", "Şu an açık olan pencereleri ve programları listeler."),
        Fn("list_desktop_items", "Masaüstündeki dosya, klasör ve kısayolların adlarını listeler."),
        Fn("list_plugins", "Aria'ya bağlı eklentileri (Marx gibi) ve oyunda otomatik başlayıp başlamadıklarını listeler."),
        Fn("run_plugin", "Bir eklentiyi (ör. Marx) başlatır.", A(("name", P("string", "Eklenti adı"))), "name"),
        Fn("stop_plugin", "Aria'nın başlattığı bir eklentiyi kapatır.", A(("name", P("string", "Eklenti adı"))), "name"),
        Fn("close_app", "Çalışan bir uygulamayı kapatır. Kullanıcıdan onay ister.", A(("name", P("string", "Uygulamanın adı"))), "name"),
        Fn("open_url", "Tarayıcıda bir web adresi açar.", A(("url", P("string", "http veya https ile başlayan adres"))), "url"),
        Fn("open_path", "Var olan bir dosyayı ya da klasörü açar.", A(("path", P("string", "Tam yol"))), "path"),
        Fn("search_web", "İnternette güncel bilgi arar (haber, maç, fiyat, hava, yeni sürüm) ve özetler.", A(("query", P("string", "Aranacak soru"))), "query"),
        Fn("look_at_screen", "Ekranın görüntüsünü alıp bakar ve soruyu cevaplar. Ekrandaki yazıyı çevirmek, hata mesajını açıklamak, oyunda yardım için de kullanılır.", A(("question", P("string", "Ekran hakkında soru ya da istek"))), "question"),
        Fn("media_control", "Müzik ve ses kontrolü: play_pause, next, previous, stop, mute, volume_up, volume_down.", A(("action", P("string", "play_pause | next | previous | stop | mute | volume_up | volume_down"))), "action"),
        Fn("set_volume", "Ses seviyesini yüzde olarak ayarlar.", A(("level", P("number", "0 ile 100 arası"))), "level"),
        Fn("add_reminder", "Hatırlatıcı ya da zamanlayıcı kurar. minutes ya da at'ten birini ver.", A(("text", P("string", "Hatırlatılacak şey")), ("minutes", P("number", "Kaç dakika sonra")), ("at", P("string", "Saat (HH:mm) ya da tarih saat"))), "text"),
        Fn("list_reminders", "Bekleyen hatırlatıcıları ve zamanlayıcıları listeler."),
        Fn("cancel_reminder", "Bir hatırlatıcıyı iptal eder.", A(("id", P("string", "Hatırlatıcı numarası, 'all' hepsi"))), "id"),
        Fn("remember", "Kullanıcı hakkında kalıcı bir bilgiyi hafızaya kaydeder.", A(("fact", P("string", "Kaydedilecek bilgi"))), "fact"),
        Fn("forget", "Hafızadan, verilen metni içeren kayıtları siler.", A(("contains", P("string", "Silinecek kaydın içerdiği metin"))), "contains"),
        Fn("list_memory", "Hafızadaki her şeyi listeler."),
        Fn("get_clipboard", "Panodaki metni okur."),
        Fn("set_clipboard", "Panoya metin koyar.", A(("text", P("string", "Metin"))), "text"),
        Fn("clipboard_history", "Son kopyalanan metinlerde arama yapar.", A(("query", P("string", "Aranacak kelime, boş olursa son kayıtlar")))),
        Fn("type_text", "Metni şu an açık olan pencereye yazar (dikte).", A(("text", P("string", "Yazılacak metin"))), "text"),
        Fn("read_aloud", "Uzun bir metni sesli okur. source 'clipboard' ise panodakini okur.", A(("source", P("string", "'clipboard' ya da okunacak metin"))), "source"),
        Fn("find_files", "Masaüstü, Belgeler, İndirilenler, Resimler gibi klasörlerde dosya arar.", A(("query", P("string", "Dosya adında geçen kelimeler")), ("days", P("number", "Son kaç gün içinde değişmiş (isteğe bağlı)")), ("folder", P("string", "Belirli klasör yolu (isteğe bağlı)"))), "query"),
        Fn("big_files", "Bir klasördeki en büyük dosyaları listeler (disk temizliği için).", A(("folder", P("string", "Klasör yolu, boşsa İndirilenler")), ("min_mb", P("number", "En az kaç MB, varsayılan 100")))),
        Fn("delete_file", "Bir dosyayı geri dönüşüm kutusuna gönderir. Kullanıcıdan onay ister.", A(("path", P("string", "Dosyanın tam yolu"))), "path"),
        Fn("system_info", "İşlemci, bellek, disk ve en çok kaynak kullanan programları verir."),
        Fn("save_routine", "Bir rutini kaydeder. Adı söylenince adımlar uygulanır.", A(("name", P("string", "Rutin adı")), ("steps", P("string", "Adımlar, düz Türkçe"))), "name", "steps"),
        Fn("list_routines", "Kayıtlı rutinleri listeler."),
        Fn("delete_routine", "Bir rutini siler.", A(("name", P("string", "Rutin adı"))), "name"),
        Fn("log_day", "Günlüğe bugünle ilgili bir not ekler.", A(("note", P("string", "Not"))), "note"),
        Fn("get_journal", "Son günlerin günlük notlarını getirir (haftalık özet için).", A(("days", P("number", "Kaç gün, varsayılan 7")))),
        Fn("search_history", "Eski konuşmalarda arama yapar.", A(("query", P("string", "Aranacak kelime"))), "query"),
        Fn("set_persona", "Konuşma tarzını değiştirir: Dengeli, Samimi, Ciddi, Esprili, Kısa ve net, Öğretmen gibi.", A(("style", P("string", "Tarz adı"))), "style"),
        Fn("set_translate_mode", "Çeviri modunu açar ya da kapatır. language 'off' ise kapatır.", A(("language", P("string", "Hedef dil ya da off"))), "language"),
        Fn("game_mode", "Oyun modunu açar ya da kapatır (animasyonlar ve arka plan işleri azalır).", A(("on", P("boolean", "true açar, false kapatır"))), "on"),
        Fn("meeting_recording", "Toplantı/ders kaydını başlatır ya da durdurup özetler.", A(("action", P("string", "start | stop"))), "action"),
        Fn("add_watch", "Bir şeyi takip eder ve koşul olunca haber verir (ör. dolar 40 olunca).", A(("query", P("string", "Neyi takip edeceği")), ("condition", P("string", "Haber verme koşulu"))), "query", "condition"),
        Fn("list_watches", "Takip listesini gösterir."),
        Fn("remove_watch", "Bir takibi kaldırır.", A(("id", P("string", "Takip numarası"))), "id"),
        Fn("daily_briefing", "Günün özetini toplar: hava, hatırlatıcılar, bilgisayar durumu."),
        Fn("get_action_log", "Aria'nın bilgisayarda son yaptığı işlerin kaydını verir.", A(("count", P("number", "Kaç satır, varsayılan 15"))))
    };
}

public sealed class ToolRunner
{
    readonly ToolHost _h;
    /// <summary>Telefondan gelen isteklerde tehlikeli araçlar kapalıdır.</summary>
    public bool Remote;
    static readonly HashSet<string> RemoteBlocked = new() { "delete_file", "close_app", "type_text", "get_clipboard", "set_clipboard", "clipboard_history", "read_aloud" };
    public ToolRunner(ToolHost host) => _h = host;

    static readonly string[] Protected =
    {
        "explorer", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "system", "smss", "dwm",
        "fontdrvhost", "aria", "idle", "registry", "taskhostw", "sihost", "ctfmon"
    };

    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "chrome", ["google chrome"] = "chrome", ["edge"] = "msedge", ["microsoft edge"] = "msedge", ["firefox"] = "firefox",
        ["not defteri"] = "notepad", ["notepad"] = "notepad", ["hesap makinesi"] = "calc", ["calculator"] = "calc",
        ["görev yöneticisi"] = "taskmgr", ["task manager"] = "taskmgr", ["paint"] = "mspaint", ["dosya gezgini"] = "explorer",
        ["explorer"] = "explorer", ["ayarlar"] = "ms-settings:", ["windows ayarları"] = "ms-settings:", ["cmd"] = "cmd",
        ["komut istemi"] = "cmd", ["powershell"] = "powershell", ["steam"] = "steam://open/main", ["spotify"] = "spotify:"
    };

    static string S(JsonElement a, string k)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty(k, out var v)) return "";
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString();
    }

    static double? N(JsonElement a, string k)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty(k, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    static bool B(JsonElement a, string k, bool def)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty(k, out var v)) return def;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => v.ToString().Equals("true", StringComparison.OrdinalIgnoreCase)
        };
    }

    static string Norm(string s) => s.ToLowerInvariant().Replace('ı', 'i').Replace('ö', 'o').Replace('ü', 'u').Replace('ş', 's').Replace('ç', 'c').Replace('ğ', 'g').Trim();

    public async Task<string> CallAsync(string name, JsonElement a)
    {
        string result;
        try { result = await DispatchAsync(name, a); }
        catch (Exception ex) { result = "Hata: " + ex.Message; }
        ActionLog.Add($"{name}({Short(a.ToString())}) -> {Short(result)}");
        return result;
    }

    static string Short(string s) { s = s.Replace("\n", " "); return s.Length > 140 ? s[..140] + "…" : s; }

    async Task<string> DispatchAsync(string name, JsonElement a)
    {
        if (Remote && RemoteBlocked.Contains(name)) return "Bu işlem güvenlik için telefondan yapılamaz.";
        switch (name)
        {
            case "open_app": return await OpenAppAsync(S(a, "name"));
            case "list_plugins":
            {
                var l = Stores.Plugins.All();
                return l.Count == 0 ? "Eklenti yok." : string.Join("\n", l.Select(p => $"{p.Name} (oyunda otomatik başlat: {(p.AutoStart ? "evet" : "hayır")})"));
            }
            case "run_plugin": return _h.Plugin(S(a, "name"), true);
            case "stop_plugin": return _h.Plugin(S(a, "name"), false);
            case "list_installed_apps": return await ListAppsAsync(S(a, "query"));
            case "list_open_windows": return ListWindows();
            case "list_desktop_items": return ListDesktop();
            case "close_app": return await CloseAppAsync(S(a, "name"));
            case "open_url":
            {
                var u = S(a, "url");
                if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")) return "Geçersiz adres.";
                Shell(u);
                return "Açıldı.";
            }
            case "open_path":
            {
                var p = S(a, "path");
                if (!File.Exists(p) && !Directory.Exists(p)) return "Yol bulunamadı.";
                Shell(p);
                return "Açıldı.";
            }
            case "search_web":
            {
                var g = _h.Gemini() ?? throw new InvalidOperationException("Gemini bağlı değil.");
                return await g.SimpleAsync(S(a, "query") + "\n\nGüncel kaynaklara bakarak kısa ve net cevap ver.", grounded: true);
            }
            case "look_at_screen":
            {
                var g = _h.Gemini() ?? throw new InvalidOperationException("Gemini bağlı değil.");
                var img = await _h.CaptureScreen();
                if (img is null) return "Ekran görüntüsü alınamadı.";
                return await g.SimpleAsync(S(a, "question"), image: img);
            }
            case "media_control": await Native.MediaAsync(S(a, "action")); return "Tamam.";
            case "set_volume": await Native.SetVolumeAsync((int)(N(a, "level") ?? 30)); return "Ses ayarlandı.";
            case "add_reminder": return AddReminder(S(a, "text"), N(a, "minutes"), S(a, "at"));
            case "list_reminders":
            {
                var l = Stores.Reminders.All().Where(r => !r.Done).OrderBy(r => r.Due).ToList();
                return l.Count == 0 ? "Bekleyen hatırlatıcı yok." : string.Join("\n", l.Select(r => $"{r.Id}: {r.Text} ({r.Due:dd.MM HH:mm})"));
            }
            case "cancel_reminder":
            {
                var id = S(a, "id");
                int n = Stores.Reminders.RemoveAll(r => id == "all" || r.Id == id);
                return n + " hatırlatıcı iptal edildi.";
            }
            case "remember":
            {
                var f = S(a, "fact");
                if (f.Length == 0) return "Boş bilgi.";
                Stores.Memory.Add(new MemoryItem { Id = Stores.NewId(), Text = f, Created = DateTime.Now }, 500);
                return "Kaydettim.";
            }
            case "forget":
            {
                var c = S(a, "contains").ToLowerInvariant();
                if (c.Length < 2) return "Neyi unutayım?";
                return Stores.Memory.RemoveAll(m => m.Text.ToLowerInvariant().Contains(c)) + " kayıt silindi.";
            }
            case "list_memory":
            {
                var l = Stores.Memory.All();
                return l.Count == 0 ? "Hafıza boş." : string.Join("\n", l.Select(m => "- " + m.Text));
            }
            case "get_clipboard": return await _h.GetClipboard() ?? "Pano boş.";
            case "set_clipboard": await _h.SetClipboard(S(a, "text")); return "Panoya koydum.";
            case "clipboard_history":
            {
                var q = S(a, "query").ToLowerInvariant();
                var l = Stores.Clips.All().Where(c => q.Length == 0 || c.Text.ToLowerInvariant().Contains(q)).TakeLast(8).ToList();
                return l.Count == 0 ? "Bulunamadı." : string.Join("\n", l.Select(c => $"[{c.Time:dd.MM HH:mm}] {Short(c.Text)}"));
            }
            case "type_text":
            {
                await _h.SetClipboard(S(a, "text"));
                await Task.Delay(120);
                await Native.CtrlAsync(0x56);
                return "Yazdım.";
            }
            case "read_aloud":
            {
                var src = S(a, "source");
                var text = src.Equals("clipboard", StringComparison.OrdinalIgnoreCase) ? (await _h.GetClipboard() ?? "") : src;
                if (text.Trim().Length == 0) return "Okunacak metin yok.";
                _ = _h.ReadAloud(text);
                return "Okuyorum.";
            }
            case "find_files": return await Task.Run(() => FindFiles(S(a, "query"), N(a, "days"), S(a, "folder")));
            case "big_files": return await Task.Run(() => BigFiles(S(a, "folder"), N(a, "min_mb") ?? 100));
            case "delete_file": return await DeleteFileAsync(S(a, "path"));
            case "system_info": return SystemInfo();
            case "save_routine":
            {
                var n = S(a, "name"); var s = S(a, "steps");
                if (n.Length == 0 || s.Length == 0) return "Ad ve adımlar gerekli.";
                Stores.Routines.RemoveAll(r => Norm(r.Name) == Norm(n));
                Stores.Routines.Add(new RoutineItem { Name = n, Steps = s }, 100);
                return "Rutin kaydedildi.";
            }
            case "list_routines":
            {
                var l = Stores.Routines.All();
                return l.Count == 0 ? "Rutin yok." : string.Join("\n", l.Select(r => $"{r.Name}: {r.Steps}"));
            }
            case "delete_routine": return Stores.Routines.RemoveAll(r => Norm(r.Name) == Norm(S(a, "name"))) + " rutin silindi.";
            case "log_day":
                Stores.Journal.Add(new JournalItem { Date = DateTime.Now, Note = S(a, "note") }, 2000);
                return "Günlüğe ekledim.";
            case "get_journal":
            {
                int days = (int)(N(a, "days") ?? 7);
                var l = Stores.Journal.All().Where(j => j.Date >= DateTime.Now.AddDays(-days)).ToList();
                return l.Count == 0 ? "Günlükte kayıt yok." : string.Join("\n", l.Select(j => $"{j.Date:dd.MM}: {j.Note}"));
            }
            case "search_history":
            {
                var q = S(a, "query").ToLowerInvariant();
                var l = Stores.Chat.All().Where(c => c.Text.ToLowerInvariant().Contains(q)).TakeLast(8).ToList();
                return l.Count == 0 ? "Bulunamadı." : string.Join("\n", l.Select(c => $"[{c.Time:dd.MM HH:mm}] {(c.Role == "user" ? "Sen" : "Aria")}: {Short(c.Text)}"));
            }
            case "set_persona":
            {
                var st = PromptBuilder.Personas.FirstOrDefault(p => Norm(p) == Norm(S(a, "style")));
                if (st is null) return "Seçenekler: " + string.Join(", ", PromptBuilder.Personas);
                Prefs.Set("persona", st);
                return st + " tarzına geçtim.";
            }
            case "set_translate_mode":
            {
                var lang = S(a, "language");
                if (lang.Length == 0 || lang.Equals("off", StringComparison.OrdinalIgnoreCase)) { Prefs.Set("translate", ""); return "Çeviri modu kapandı."; }
                Prefs.Set("translate", lang);
                return "Çeviri modu açık: " + lang;
            }
            case "game_mode": _h.SetGameMode(B(a, "on", true)); return "Tamam.";
            case "meeting_recording": return await _h.Meeting(S(a, "action") == "start");
            case "add_watch":
            {
                if (Stores.Watches.Count >= 5) return "En fazla 5 takip tutabilirim.";
                var id = Stores.NewId();
                Stores.Watches.Add(new WatchItem { Id = id, Query = S(a, "query"), Condition = S(a, "condition"), LastCheck = DateTime.MinValue }, 20);
                return "Takibe aldım, numara " + id + ". Yarım saatte bir bakarım.";
            }
            case "list_watches":
            {
                var l = Stores.Watches.All();
                return l.Count == 0 ? "Takip yok." : string.Join("\n", l.Select(w => $"{w.Id}: {w.Query} ({w.Condition})"));
            }
            case "remove_watch": return Stores.Watches.RemoveAll(w => w.Id == S(a, "id")) + " takip kaldırıldı.";
            case "daily_briefing":
            {
                var sb = new StringBuilder();
                sb.AppendLine(await _h.WeatherSummary());
                var rem = Stores.Reminders.All().Where(r => !r.Done && r.Due.Date == DateTime.Today).OrderBy(r => r.Due).ToList();
                sb.AppendLine(rem.Count == 0 ? "Bugün hatırlatıcı yok." : "Bugünkü hatırlatıcılar: " + string.Join("; ", rem.Select(r => $"{r.Due:HH:mm} {r.Text}")));
                sb.AppendLine(_h.SystemSummary());
                return sb.ToString();
            }
            case "get_action_log": return ActionLog.Tail((int)(N(a, "count") ?? 15));
            default: return "Bilinmeyen araç: " + name;
        }
    }

    // ---- uygulamalar ----
    static void Shell(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    public static Task<List<(string name, string id)>> InstalledAppsAsync() => StartAppsAsync();

    static List<(string name, string id)>? _startApps;

    /// <summary>Başlat menüsündeki tüm uygulamalar (Microsoft Store ve klasik programlar dahil).</summary>
    static async Task<List<(string name, string id)>> StartAppsAsync()
    {
        if (_startApps != null) return _startApps;
        var list = new List<(string name, string id)>();
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | ConvertTo-Json -Compress\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } }
            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;
            IEnumerable<JsonElement> items = root.ValueKind == JsonValueKind.Array ? (IEnumerable<JsonElement>)root.EnumerateArray() : new[] { root };
            foreach (var it in items)
            {
                var n = it.TryGetProperty("Name", out var nv) ? nv.GetString() ?? "" : "";
                var id = it.TryGetProperty("AppID", out var iv) ? iv.GetString() ?? "" : "";
                if (n.Length > 0 && id.Length > 0) list.Add((n, id));
            }
        }
        catch { }
        _startApps = list;
        return list;
    }

    static int Score(string candidate, string query)
    {
        var c = Norm(candidate);
        var q = Norm(query);
        if (c == q) return 100;
        if (c.StartsWith(q)) return 80;
        if (c.Contains(q)) return 60;
        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 1 && tokens.All(c.Contains)) return 40;
        return 0;
    }

    static IEnumerable<string> DesktopShortcuts()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        foreach (var r in roots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(r); } catch { continue; }
            foreach (var f in files) yield return f;
        }
    }

    static async Task<string> OpenAppAsync(string name)
    {
        if (name.Length == 0) return "Hangi uygulama?";
        if (Known.TryGetValue(name, out var k)) { Shell(k); return $"{name} açıldı."; }

        // 1) Başlat menüsündeki uygulamalar (Store dahil)
        var apps = await StartAppsAsync();
        var best = apps.Select(a => (a.name, a.id, s: Score(a.name, name))).Where(x => x.s > 0)
                       .OrderByDescending(x => x.s).ThenBy(x => x.name.Length).FirstOrDefault();
        if (best.name != null)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + best.id) { UseShellExecute = true });
            return best.name + " açıldı.";
        }

        // 2) Masaüstü kısayolları (oyunlar, FiveM, Riot gibi)
        var desk = DesktopShortcuts().Select(f => (f, s: Score(Path.GetFileNameWithoutExtension(f), name))).Where(x => x.s > 0)
                                     .OrderByDescending(x => x.s).FirstOrDefault();
        if (desk.f != null) { Shell(desk.f); return Path.GetFileNameWithoutExtension(desk.f) + " açıldı."; }

        // 3) Başlat menüsü kısayol dosyaları
        var q = Norm(name);
        var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) };
        string? lnk = null;
        foreach (var r in roots.Where(Directory.Exists))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(r, "*.lnk", SearchOption.AllDirectories))
                {
                    var n = Norm(Path.GetFileNameWithoutExtension(f));
                    if (n.Contains(q) && (lnk is null || n.Length < Norm(Path.GetFileNameWithoutExtension(lnk)).Length)) lnk = f;
                }
            }
            catch { }
        }
        if (lnk != null) { Shell(lnk); return Path.GetFileNameWithoutExtension(lnk) + " açıldı."; }

        try { Shell(name); return $"{name} açılmaya çalışıldı."; }
        catch
        {
            var near = apps.Where(a => Norm(a.name).Contains(q.Length >= 3 ? q[..3] : q)).Select(a => a.name).Take(6).ToList();
            return $"'{name}' adında bir uygulama bulamadım." + (near.Count > 0 ? " Benzer olanlar: " + string.Join(", ", near) : "");
        }
    }

    static async Task<string> ListAppsAsync(string query)
    {
        var apps = await StartAppsAsync();
        var q = Norm(query);
        var names = apps.Select(a => a.name).Distinct().Where(n => q.Length == 0 || Norm(n).Contains(q)).OrderBy(n => n).Take(60).ToList();
        return names.Count == 0 ? "Eşleşen uygulama bulunamadı." : string.Join(", ", names);
    }

    static string ListWindows()
    {
        var l = Process.GetProcesses()
            .Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0 && p.Id != Environment.ProcessId; } catch { return false; } })
            .Select(p => $"{p.ProcessName}: {p.MainWindowTitle}").Take(30).ToList();
        return l.Count == 0 ? "Açık pencere görünmüyor." : string.Join("\n", l);
    }

    static string ListDesktop()
    {
        var names = new List<string>();
        foreach (var r in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }.Where(Directory.Exists))
        {
            try
            {
                foreach (var e in Directory.EnumerateFileSystemEntries(r))
                {
                    var n = Path.GetFileName(e);
                    if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var ext = Path.GetExtension(n).ToLowerInvariant();
                    names.Add(ext is ".lnk" or ".url" ? Path.GetFileNameWithoutExtension(n) : n);
                }
            }
            catch { }
        }
        return names.Count == 0 ? "Masaüstü boş görünüyor." : string.Join(", ", names.Distinct().Take(80));
    }

    async Task<string> CloseAppAsync(string name)
    {
        var q = Norm(name);
        if (q.Length < 2) return "Hangi uygulama?";
        var procs = Process.GetProcesses()
            .Where(p => Norm(p.ProcessName).Contains(q) && !Protected.Contains(p.ProcessName.ToLowerInvariant()) && p.Id != Environment.ProcessId)
            .ToList();
        if (procs.Count == 0) return "Çalışan böyle bir uygulama yok.";
        var names = string.Join(", ", procs.Select(p => p.ProcessName).Distinct());
        if (!await _h.Confirm($"{names} kapatılsın mı?")) return "Kullanıcı onaylamadı.";
        foreach (var p in procs) { try { p.CloseMainWindow(); } catch { } }
        await Task.Delay(2000);
        foreach (var p in procs) { try { if (!p.HasExited) p.Kill(); } catch { } }
        return names + " kapatıldı.";
    }

    // ---- dosyalar ----
    static IEnumerable<string> UserRoots()
    {
        var list = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        };
        return list.Where(Directory.Exists).Distinct();
    }

    static string FindFiles(string query, double? days, string folder)
    {
        var tokens = Norm(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var roots = folder.Length > 0 && Directory.Exists(folder) ? new[] { folder } : UserRoots().ToArray();
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        var sw = Stopwatch.StartNew();
        var hits = new List<FileInfo>();
        foreach (var r in roots)
        {
            foreach (var f in Directory.EnumerateFiles(r, "*", opt))
            {
                if (sw.ElapsedMilliseconds > 5000) break;
                var fi = new FileInfo(f);
                var n = Norm(fi.Name);
                if (tokens.All(t => n.Contains(t)) && (days is null || fi.LastWriteTime >= DateTime.Now.AddDays(-days.Value))) hits.Add(fi);
            }
        }
        if (hits.Count == 0) return "Dosya bulunamadı.";
        return string.Join("\n", hits.OrderByDescending(h => h.LastWriteTime).Take(12)
            .Select(h => $"{h.FullName}  ({h.Length / 1048576.0:0.#} MB, {h.LastWriteTime:dd.MM.yyyy})"));
    }

    static string BigFiles(string folder, double minMb)
    {
        var root = folder.Length > 0 && Directory.Exists(folder) ? folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 5 };
        var sw = Stopwatch.StartNew();
        var hits = new List<FileInfo>();
        foreach (var f in Directory.EnumerateFiles(root, "*", opt))
        {
            if (sw.ElapsedMilliseconds > 6000) break;
            var fi = new FileInfo(f);
            if (fi.Length >= minMb * 1048576) hits.Add(fi);
        }
        if (hits.Count == 0) return $"{root} içinde {minMb:0} MB üstü dosya yok.";
        return string.Join("\n", hits.OrderByDescending(h => h.Length).Take(10)
            .Select(h => $"{h.FullName}  ({h.Length / 1073741824.0:0.00} GB, {h.LastWriteTime:dd.MM.yyyy})"));
    }

    async Task<string> DeleteFileAsync(string path)
    {
        if (!File.Exists(path)) return "Dosya bulunamadı.";
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.GetFullPath(path).StartsWith(profile, StringComparison.OrdinalIgnoreCase)) return "Sadece kullanıcı klasörlerindeki dosyaları silebilirim.";
        if (!await _h.Confirm($"Geri dönüşüm kutusuna gönderilsin mi?\n{path}")) return "Kullanıcı onaylamadı.";
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        return "Geri dönüşüm kutusuna gönderdim.";
    }

    string SystemInfo()
    {
        var sb = new StringBuilder();
        sb.AppendLine(_h.SystemSummary());
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            sb.AppendLine($"Disk {d.Name}: {(d.TotalSize - d.AvailableFreeSpace) / 1073741824.0:0} / {d.TotalSize / 1073741824.0:0} GB dolu");
        var top = Process.GetProcesses().OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0L; } }).Take(5);
        sb.AppendLine("En çok bellek kullananlar: " + string.Join(", ", top.Select(p => { try { return $"{p.ProcessName} {p.WorkingSet64 / 1048576} MB"; } catch { return p.ProcessName; } })));
        return sb.ToString();
    }

    // ---- hatırlatıcı ----
    static string AddReminder(string text, double? minutes, string at)
    {
        DateTime due;
        if (minutes is > 0) due = DateTime.Now.AddMinutes(minutes.Value);
        else if (at.Length > 0 && TimeSpan.TryParse(at, CultureInfo.InvariantCulture, out var ts) && at.Length <= 5)
        {
            due = DateTime.Today + ts;
            if (due <= DateTime.Now) due = due.AddDays(1);
        }
        else if (at.Length > 0 && DateTime.TryParse(at, new CultureInfo("tr-TR"), DateTimeStyles.None, out var dt)) due = dt;
        else return "Ne zaman hatırlatayım? Dakika ya da saat söyle.";
        var id = Stores.NewId();
        Stores.Reminders.Add(new Reminder { Id = id, Text = text, Due = due }, 300);
        return $"Tamam, {due:dd.MM HH:mm} için kurdum (numara {id}).";
    }
}
