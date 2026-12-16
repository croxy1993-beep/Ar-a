using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Aria;

public static class AppPaths
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria");
    public static string Of(string name) { Directory.CreateDirectory(Dir); return Path.Combine(Dir, name); }
}

/// <summary>Basit ayarlar (anahtar=değer). Hepsi yalnızca bu bilgisayarda durur.</summary>
public static class Prefs
{
    static readonly object L = new();
    public static string? Get(string key)
    {
        lock (L)
        {
            try
            {
                var p = AppPaths.Of("settings.txt");
                if (!File.Exists(p)) return null;
                foreach (var l in File.ReadAllLines(p))
                {
                    int i = l.IndexOf('=');
                    if (i > 0 && l[..i] == key) return l[(i + 1)..];
                }
            }
            catch { }
            return null;
        }
    }

    public static void Set(string key, string value)
    {
        lock (L)
        {
            try
            {
                var p = AppPaths.Of("settings.txt");
                var lines = File.Exists(p) ? new List<string>(File.ReadAllLines(p)) : new List<string>();
                lines.RemoveAll(l => l.StartsWith(key + "="));
                lines.Add(key + "=" + value.Replace("\r", " ").Replace("\n", " "));
                File.WriteAllLines(p, lines);
            }
            catch { }
        }
    }

    public static bool GetBool(string key, bool def) { var v = Get(key); return v is null ? def : v == "1"; }
    public static void SetBool(string key, bool v) => Set(key, v ? "1" : "0");
}

public sealed class JsonStore<T>
{
    readonly string _path;
    readonly object _l = new();
    List<T> _items = new();

    public JsonStore(string file)
    {
        _path = AppPaths.Of(file);
        try { if (File.Exists(_path)) _items = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(_path)) ?? new(); }
        catch { _items = new(); }
    }

    void Save() { try { File.WriteAllText(_path, JsonSerializer.Serialize(_items)); } catch { } }
    public List<T> All() { lock (_l) return new List<T>(_items); }
    public int Count { get { lock (_l) return _items.Count; } }

    public void Add(T x, int max = 2000)
    {
        lock (_l)
        {
            _items.Add(x);
            if (_items.Count > max) _items.RemoveRange(0, _items.Count - max);
            Save();
        }
    }

    public int RemoveAll(Predicate<T> p)
    {
        lock (_l) { int n = _items.RemoveAll(p); if (n > 0) Save(); return n; }
    }

    public void Mutate(Action<List<T>> f) { lock (_l) { f(_items); Save(); } }
    public void Clear() { lock (_l) { _items.Clear(); Save(); } }
}

public class MemoryItem { public string Id { get; set; } = ""; public string Text { get; set; } = ""; public DateTime Created { get; set; } }
public class Reminder { public string Id { get; set; } = ""; public string Text { get; set; } = ""; public DateTime Due { get; set; } public bool Done { get; set; } }
public class RoutineItem { public string Name { get; set; } = ""; public string Steps { get; set; } = ""; }
public class JournalItem { public DateTime Date { get; set; } public string Note { get; set; } = ""; }
public class WatchItem { public string Id { get; set; } = ""; public string Query { get; set; } = ""; public string Condition { get; set; } = ""; public DateTime LastCheck { get; set; } }
public class ClipItem { public DateTime Time { get; set; } public string Text { get; set; } = ""; }
public class PluginItem
{
    public string Aliases { get; set; } = "";
    public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Path { get; set; } = ""; public string Args { get; set; } = ""; public bool IsAppId { get; set; } public bool AutoStart { get; set; } public bool CloseOnEnd { get; set; }

    static string Fold(string s)
    {
        s = s.ToLowerInvariant().Replace("x", "ks").Replace('ı', 'i').Replace('ö', 'o').Replace('ü', 'u').Replace('ş', 's').Replace('ç', 'c').Replace('ğ', 'g');
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    static int Lev(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    /// <summary>Ses tanıma adı yanlış yazsa bile (Marx, Marks, Maks) eklentiyi bulur.</summary>
    public bool Matches(string query)
    {
        var q = Fold(query);
        if (q.Length < 2) return false;
        var names = new List<string> { Name };
        names.AddRange(Aliases.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var n in names)
        {
            var f = Fold(n);
            if (f.Length < 2) continue;
            if (f == q || f.Contains(q) || q.Contains(f)) return true;
            if (Lev(f, q) <= 1) return true;
        }
        return false;
    }
}
public class ChatItem { public DateTime Time { get; set; } public string Role { get; set; } = ""; public string Text { get; set; } = ""; }

public static class Stores
{
    public static readonly JsonStore<MemoryItem> Memory = new("memory.json");
    public static readonly JsonStore<Reminder> Reminders = new("reminders.json");
    public static readonly JsonStore<RoutineItem> Routines = new("routines.json");
    public static readonly JsonStore<JournalItem> Journal = new("journal.json");
    public static readonly JsonStore<WatchItem> Watches = new("watches.json");
    public static readonly JsonStore<ClipItem> Clips = new("clips.json");
    public static readonly JsonStore<ChatItem> Chat = new("history.json");
    public static readonly JsonStore<PluginItem> Plugins = new("plugins.json");
    public static string NewId() => Guid.NewGuid().ToString("N")[..6];
}

/// <summary>Aria'nın bilgisayarında yaptığı her şey buraya yazılır.</summary>
public static class ActionLog
{
    static readonly object L = new();
    public static string PathOf => AppPaths.Of("actions.log");

    public static void Add(string line)
    {
        lock (L) { try { File.AppendAllText(PathOf, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\n"); } catch { } }
    }

    public static string Tail(int n)
    {
        lock (L)
        {
            try
            {
                if (!File.Exists(PathOf)) return "Kayıt yok.";
                var lines = File.ReadAllLines(PathOf);
                return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - n)));
            }
            catch { return "Okunamadı."; }
        }
    }

    public static void Clear() { lock (L) { try { File.Delete(PathOf); } catch { } } }
}

public static class PromptBuilder
{
    public static readonly string[] Personas = { "Dengeli", "Samimi", "Ciddi", "Esprili", "Kısa ve net", "Öğretmen gibi" };

    static string PersonaLine(string p) => p switch
    {
        "Samimi" => "Samimi, sıcak ve arkadaşça konuş.",
        "Ciddi" => "Ciddi, profesyonel ve resmi konuş.",
        "Esprili" => "Hafif esprili ve eğlenceli konuş ama bilgiyi doğru ver.",
        "Kısa ve net" => "En fazla bir iki cümleyle cevap ver.",
        "Öğretmen gibi" => "Öğretmen gibi, sabırlı ve adım adım anlat.",
        _ => ""
    };

    public static string Build()
    {
        var sb = new StringBuilder();
        sb.Append("Sen Aria'sın, kullanıcının Windows bilgisayarındaki sesli asistan. Türkçe konuş, kısa ve net cevap ver. ");
        sb.Append(PersonaLine(Prefs.Get("persona") ?? "Dengeli")).Append(' ');
        sb.Append("Bilgisayarda bir şey yapman istenirse araçları kullan, aracı çağırmadan yaptım deme. ");
        sb.Append("Bir uygulama açarken adından emin değilsen önce list_installed_apps ile bak. Masaüstünde ne olduğu sorulursa list_desktop_items, açık programlar sorulursa list_open_windows kullan. ");
        sb.Append("Güncel bilgi gerekirse search_web aracını kullan. Ekranda ne olduğu sorulursa look_at_screen kullan. ");
        sb.Append("Kullanıcı hakkında kalıcı bir şey söylerse (adı, sevdikleri, alışkanlıkları) remember ile kaydet. ");
        sb.Append("Cevabın sesli okunacak, bu yüzden madde işareti, emoji ve uzun listeler kullanma. ");
        sb.Append($"Şu an: {DateTime.Now:dddd, d MMMM yyyy HH:mm}. ");

        var mem = Stores.Memory.All();
        if (mem.Count > 0)
        {
            sb.Append("\nKullanıcı hakkında bildiklerin:\n");
            foreach (var m in mem.Skip(Math.Max(0, mem.Count - 80))) sb.Append("- ").Append(m.Text).Append('\n');
        }
        var rt = Stores.Routines.All();
        if (rt.Count > 0)
        {
            sb.Append("\nKullanıcının rutinleri (adı söylenince adımları araçlarla sırayla uygula):\n");
            foreach (var r in rt) sb.Append("- ").Append(r.Name).Append(": ").Append(r.Steps).Append('\n');
        }
        var plugs = Stores.Plugins.All();
        if (plugs.Count > 0)
        {
            sb.Append("\nKullanıcının eklentileri (adlar ses tanımada yanlış duyulabilir, araç çağırırken doğru adı kullan): ");
            sb.Append(string.Join("; ", plugs.Select(p => p.Aliases.Length > 0 ? $"{p.Name} (ayrıca: {p.Aliases})" : p.Name))).Append('\n');
        }
        var tr = Prefs.Get("translate");
        if (!string.IsNullOrWhiteSpace(tr))
            sb.Append($"\nÇEVİRİ MODU AÇIK: Kullanıcının söylediği her şeyi {tr} diline çevir ve sadece çeviriyi yaz. Başka açıklama ekleme, araç kullanma.");
        return sb.ToString();
    }
}
