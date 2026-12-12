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

    /// <summary>Model adı değişirse sadece burası güncellenir.</summary>
    public string Model { get; set; } = "gemini-2.5-flash";

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    readonly string _key;

    public GeminiClient(string key) => _key = key;

    /// <summary>İlk açılış kontrolü: anahtar geçerli mi, Gemini'ye ulaşılıyor mu?</summary>
    public async Task<(bool ok, string message)> CheckAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{Base}/models");
            req.Headers.Add("x-goog-api-key", _key);
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode) return (true, "Gemini bağlantısı çalışıyor.");
            return (false, (int)res.StatusCode switch
            {
                400 or 401 or 403 => "API anahtarı geçersiz ya da yetkisiz. Anahtarı kontrol et.",
                429 => "Gemini kotası dolmuş. Biraz sonra tekrar dene.",
                var c => $"Gemini hata döndürdü ({c})."
            });
        }
        catch
        {
            return (false, "Gemini'ye ulaşılamadı. İnternet bağlantını kontrol et.");
        }
    }

    public async Task<string> AskAsync(IReadOnlyList<(string role, string text)> history)
    {
        var body = new
        {
            system_instruction = new { parts = new[] { new { text = SystemPrompt } } },
            contents = history.Select(h => new { role = h.role, parts = new[] { new { text = h.text } } })
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/models/{Model}:generateContent")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-goog-api-key", _key);
        using var res = await _http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Gemini hata döndürdü ({(int)res.StatusCode}).");

        using var doc = JsonDocument.Parse(json);
        try
        {
            return doc.RootElement.GetProperty("candidates")[0].GetProperty("content")
                      .GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        }
        catch
        {
            return "Gemini bu istek için cevap üretmedi.";
        }
    }
}
