using System;
using System.Collections.Generic;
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
