using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

public sealed class GeminiClient
{
    const string Base = "https://generativelanguage.googleapis.com/v1beta";
    const string SystemPrompt =
        "Sen Aria'sın, kullanıcının Windows bilgisayarındaki sesli asistan. Türkçe konuş, kısa ve net cevap ver.";
    static readonly string[] Skip = { "tts", "image", "audio", "live", "embedding", "aqa", "imagen", "veo", "robotics", "computer-use", "native" };

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(40) };
    readonly string _key;

    /// <summary>Kullanılan model. Sabit değil: hesaptaki model listesinden seçilir.</summary>
    public string? Model { get; set; }

    public GeminiClient(string key) => _key = key;

    HttpRequestMessage Req(HttpMethod m, string url)
    {
        var r = new HttpRequestMessage(m, url);
        r.Headers.Add("x-goog-api-key", _key);
        return r;
    }

    public async Task<(bool ok, string message)> CheckAsync()
    {
        try
        {
            using var res = await _http.SendAsync(Req(HttpMethod.Get, $"{Base}/models"));
            if (res.IsSuccessStatusCode) return (true, "Gemini bağlantısı çalışıyor.");
            return (false, (int)res.StatusCode switch
            {
                400 or 401 or 403 => "API anahtarı geçersiz ya da yetkisiz. Anahtarı kontrol et.",
                429 => "Gemini kotası dolmuş. Biraz sonra tekrar dene.",
                var c => $"Gemini hata döndürdü ({c})."
            });
        }
        catch { return (false, "Gemini'ye ulaşılamadı. İnternet bağlantını kontrol et."); }
    }

    /// <summary>Anahtarın kullanabildiği sohbet modellerini listeler (yeniden eskiye).</summary>
    public async Task<List<string>> ListModelsAsync()
    {
        using var res = await _http.SendAsync(Req(HttpMethod.Get, $"{Base}/models?pageSize=200"));
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Model listesi alınamadı ({(int)res.StatusCode}).");
        using var doc = JsonDocument.Parse(json);
        var names = new List<string>();
        foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
        {
            if (!m.TryGetProperty("supportedGenerationMethods", out var methods)) continue;
            if (!methods.EnumerateArray().Any(x => x.GetString() == "generateContent")) continue;
            var n = (m.GetProperty("name").GetString() ?? "").Replace("models/", "");
            if (!n.StartsWith("gemini") || Skip.Any(s => n.Contains(s))) continue;
            names.Add(n);
        }
        return names.OrderByDescending(n => n).ToList();
    }

    /// <summary>Kayıtlı model listede varsa onu, yoksa en yeni "flash" modelini seçer.</summary>
    public static string? PickDefault(List<string> names, string? saved)
    {
        if (saved != null && names.Contains(saved)) return saved;
        return names.FirstOrDefault(n => n.Contains("flash") && !n.Contains("lite") && !n.Contains("exp") && !n.Contains("preview"))
               ?? names.FirstOrDefault(n => n.Contains("flash"))
               ?? names.FirstOrDefault();
    }

    /// <summary>Anahtarın kullanabildiği ses (TTS) modelleri.</summary>
    public async Task<List<string>> ListTtsModelsAsync()
    {
        using var res = await _http.SendAsync(Req(HttpMethod.Get, $"{Base}/models?pageSize=200"));
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Model listesi alınamadı ({(int)res.StatusCode}).");
        using var doc = JsonDocument.Parse(json);
        var names = new List<string>();
        foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
        {
            var n = (m.GetProperty("name").GetString() ?? "").Replace("models/", "");
            if (n.Contains("tts")) names.Add(n);
        }
        return names.OrderByDescending(n => n).ToList();
    }

    public static string? PickTts(List<string> n) =>
        n.FirstOrDefault(x => x.Contains("flash-tts") && !x.Contains("preview") && !x.Contains("lite"))
        ?? n.FirstOrDefault(x => x.Contains("flash") && !x.Contains("preview"))
        ?? n.FirstOrDefault();

    /// <summary>Metni seçilen sesle okur ve çalınabilir WAV verisi döndürür.</summary>
    public async Task<byte[]> SynthesizeAsync(string text, string model, string voice, string style)
    {
        // 1. yeni model biçimi (stil ayrı alanda), 2. eski model biçimi (stil cümlenin içinde)
        var bodies = new[]
        {
            JsonSerializer.Serialize(new
            {
                contents = new[] { new { role = "user", parts = new[] { new { text = text, speech_metadata = new { style = style } } } } },
                generationConfig = new { responseModalities = new[] { "AUDIO" }, speechConfig = new { voiceConfig = new { voice = voice } } }
            }),
            JsonSerializer.Serialize(new
            {
                contents = new[] { new { parts = new[] { new { text = $"Şu cümleyi {style} bir ses tonuyla söyle: {text}" } } } },
                generationConfig = new { responseModalities = new[] { "AUDIO" }, speechConfig = new { voiceConfig = new { prebuiltVoiceConfig = new { voiceName = voice } } } }
            })
        };

        string lastError = "";
        foreach (var body in bodies)
        {
            using var req = Req(HttpMethod.Post, $"{Base}/models/{model}:generateContent");
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await _http.SendAsync(req);
            var json = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                LastRawError = $"{(int)res.StatusCode}: {(json.Length > 300 ? json[..300] : json)}";
                lastError = Friendly((int)res.StatusCode, json);
                continue;
            }
            using var doc = JsonDocument.Parse(json);
            try
            {
                var inline = doc.RootElement.GetProperty("candidates")[0].GetProperty("content")
                                .GetProperty("parts")[0].GetProperty("inlineData");
                var data = Convert.FromBase64String(inline.GetProperty("data").GetString() ?? "");
                if (data.Length > 4 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F') return data;
                var mime = inline.TryGetProperty("mimeType", out var mt) ? mt.GetString() ?? "" : "";
                var rm = Regex.Match(mime, @"rate=(\d+)");
                return PcmToWav(data, rm.Success ? int.Parse(rm.Groups[1].Value) : 24000);
            }
            catch { lastError = "Ses verisi okunamadı."; }
        }
        throw new InvalidOperationException(lastError);
    }

    public static byte[] PcmToWav(byte[] pcm, int rate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + pcm.Length);
        w.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2);
        w.Write((short)2); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }

    /// <summary>Sesli isteği Gemini'ye gönderir; hem ne dendiğini hem cevabı alır.</summary>
    public async Task<(string transcript, string reply)> AskAudioAsync(IReadOnlyList<(string role, string text)> history, byte[] wav)
    {
        var model = Model ?? throw new InvalidOperationException("Kullanılabilir model bulunamadı.");
        var contents = new List<object>();
        foreach (var h in history) contents.Add(new { role = h.role, parts = new[] { new { text = h.text } } });
        contents.Add(new
        {
            role = "user",
            parts = new object[]
            {
                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } },
                new { text = "Bu ses kaydı kullanıcının sesli isteği. Önce ne dediğini yaz, sonra cevap ver. Sadece şu JSON'u döndür: {\"transcript\":\"...\",\"reply\":\"...\"}. Ses boşsa ya da anlaşılmıyorsa reply boş olsun." }
            }
        });
        var body = new
        {
            system_instruction = new { parts = new[] { new { text = SystemPrompt } } },
            contents,
            generationConfig = new { responseMimeType = "application/json" }
        };
        using var req = Req(HttpMethod.Post, $"{Base}/models/{model}:generateContent");
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            var s = json.Length > 220 ? json[..220] : json;
            throw new InvalidOperationException($"Gemini hata döndürdü ({(int)res.StatusCode}, {model}). {s}");
        }
        using var doc = JsonDocument.Parse(json);
        string text;
        try
        {
            text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content")
                      .GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        }
        catch { return ("", ""); }
        try
        {
            using var j = JsonDocument.Parse(text);
            var tr = j.RootElement.TryGetProperty("transcript", out var t) ? t.GetString() ?? "" : "";
            var rp = j.RootElement.TryGetProperty("reply", out var r) ? r.GetString() ?? "" : "";
            return (tr, rp);
        }
        catch { return ("", text); }
    }

    public static string LastRawError = "";

    public static string Friendly(int code, string json) => code switch
    {
        429 => "Gemini kotası doldu (ücretsiz sınır). Biraz bekle ya da başka bir model seç.",
        400 or 401 or 403 => "API anahtarı ya da istek sorunu. Anahtarı kontrol et.",
        404 => "Model bulunamadı.",
        >= 500 => "Gemini şu an yanıt vermiyor, biraz sonra tekrar dene.",
        _ => $"Gemini hata döndürdü ({code}). {(json.Length > 100 ? json[..100] : json)}"
    };

    /// <summary>Ana model hata verirse (kota, geçici hata) sırayla bunları dener.</summary>
    public List<string> Fallbacks { get; set; } = new();

    async Task<JsonElement> GenerateAsync(object body)
    {
        var models = new List<string>();
        if (Model != null) models.Add(Model);
        models.AddRange(Fallbacks.Where(f => f != Model));
        if (models.Count == 0) throw new InvalidOperationException("Kullanılabilir model bulunamadı.");
        var payload = JsonSerializer.Serialize(body);
        string last = "";
        foreach (var m in models)
        {
            using var req = Req(HttpMethod.Post, $"{Base}/models/{m}:generateContent");
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var res = await _http.SendAsync(req);
            var json = await res.Content.ReadAsStringAsync();
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            int c = (int)res.StatusCode;
            last = Friendly(c, json) + $" ({m})";
            if (c is 404 or 429 or 500 or 502 or 503 or 504) continue;
            break;
        }
        throw new InvalidOperationException(last);
    }

    static string TextOf(JsonElement root)
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var p in root.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts").EnumerateArray())
                if (p.TryGetProperty("text", out var t) && !(p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                    sb.Append(t.GetString());
            return sb.ToString();
        }
        catch { return ""; }
    }

    /// <summary>Araçsız tek seferlik istek: ekran, ses ya da internet destekli.</summary>
    public async Task<string> SimpleAsync(string prompt, byte[]? image = null, byte[]? audio = null, bool grounded = false)
    {
        var parts = new List<object>();
        if (image != null) parts.Add(new { inline_data = new { mime_type = "image/jpeg", data = Convert.ToBase64String(image) } });
        if (audio != null) parts.Add(new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(audio) } });
        parts.Add(new { text = prompt });
        var body = new Dictionary<string, object>
        {
            ["system_instruction"] = new { parts = new[] { new { text = "Sen Aria'sın. Türkçe, kısa ve net cevap ver. Cevap sesli okunacak, madde işareti ve emoji kullanma." } } },
            ["contents"] = new[] { new { role = "user", parts } }
        };
        if (grounded) body["tools"] = new object[] { new { google_search = new { } } };
        var text = TextOf(await GenerateAsync(body));
        return text.Length == 0 ? "Cevap alamadım." : text.Trim();
    }

    /// <summary>
    /// Araç kullanabilen asistan döngüsü. Model bir araç isterse çalıştırır, sonucu geri verir, nihai cevaba kadar tekrarlar.
    /// Sesli istekte (audio varsa) cevabın ilk satırı "DUYDUM: ..." olur.
    /// </summary>
    public async Task<(string said, string reply)> AgentAsync(
        IReadOnlyList<(string role, string text)> history, string userText, byte[]? audio,
        string systemPrompt, Func<string, JsonElement, Task<string>> callTool)
    {
        var contents = new List<object>();
        foreach (var h in history) contents.Add(new { role = h.role, parts = new[] { new { text = h.text } } });

        var userParts = new List<object>();
        if (audio != null)
        {
            userParts.Add(new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(audio) } });
            userParts.Add(new { text = "Bu ses kaydı kullanıcının sesli isteği. Cevabının İLK satırına sadece şunu yaz: DUYDUM: <kullanıcının dediği>. Sonraki satırlardan itibaren isteği yerine getir ve cevap ver. Ses boşsa ya da anlaşılmıyorsa sadece 'DUYDUM:' yaz." });
        }
        else userParts.Add(new { text = userText });
        contents.Add(new { role = "user", parts = userParts });

        for (int step = 0; step < 6; step++)
        {
            var body = new Dictionary<string, object>
            {
                ["system_instruction"] = new { parts = new[] { new { text = systemPrompt } } },
                ["contents"] = contents,
                ["tools"] = new object[] { new { function_declarations = ToolDefs.All } }
            };
            var root = await GenerateAsync(body);

            JsonElement content;
            try { content = root.GetProperty("candidates")[0].GetProperty("content"); }
            catch { return ("", "Gemini bu istek için cevap üretmedi."); }

            var calls = new List<(string name, JsonElement args)>();
            if (content.TryGetProperty("parts", out var parts))
                foreach (var p in parts.EnumerateArray())
                    if (p.TryGetProperty("functionCall", out var fc))
                        calls.Add((fc.GetProperty("name").GetString() ?? "", fc.TryGetProperty("args", out var ar) ? ar : default));

            if (calls.Count == 0)
            {
                var text = TextOf(root).Trim();
                string said = "";
                if (text.StartsWith("DUYDUM:", StringComparison.OrdinalIgnoreCase))
                {
                    int nl = text.IndexOf('\n');
                    said = (nl < 0 ? text[7..] : text[7..nl]).Trim();
                    text = nl < 0 ? "" : text[(nl + 1)..].Trim();
                }
                return (said, text);
            }

            contents.Add(content); // modelin kendi turu olduğu gibi geri gider (düşünce imzaları dahil)
            var responses = new List<object>();
            foreach (var (name, args) in calls)
            {
                var result = await callTool(name, args);
                responses.Add(new { functionResponse = new { name, response = new { result } } });
            }
            contents.Add(new { role = "user", parts = responses });
        }
        return ("", "Bu işi tamamlayamadım, çok fazla adım gerekti.");
    }

    public async Task<string> AskAsync(IReadOnlyList<(string role, string text)> history)
    {
        var model = Model ?? throw new InvalidOperationException("Kullanılabilir model bulunamadı. Üstten model seç.");
        var body = new
        {
            system_instruction = new { parts = new[] { new { text = SystemPrompt } } },
            contents = history.Select(h => new { role = h.role, parts = new[] { new { text = h.text } } })
        };
        using var req = Req(HttpMethod.Post, $"{Base}/models/{model}:generateContent");
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            var s = json.Length > 220 ? json[..220] : json;
            throw new InvalidOperationException($"Gemini hata döndürdü ({(int)res.StatusCode}, {model}). {s}");
        }
        using var doc = JsonDocument.Parse(json);
        try
        {
            return doc.RootElement.GetProperty("candidates")[0].GetProperty("content")
                      .GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        }
        catch { return "Gemini bu istek için cevap üretmedi."; }
    }
}
