using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Aria;

public sealed record UpdateInfo(string Tag, Version Ver, string Url, bool Newer);

/// <summary>GitHub Releases'tan en son sürümü kontrol eder, yeni varsa indirip sessizce kurar.</summary>
public static class Updater
{
    const string Repo = "croxy1993-beep/Ar-a";
    static readonly HttpClient Http = Make();

    static HttpClient Make()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Aria-Updater");
        return h;
    }

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
            var r = doc.RootElement;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
            string? url = null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) url = a.GetProperty("browser_download_url").GetString();
            }
            return url is null ? null : new UpdateInfo(tag, ver, url, ver > Current);
        }
        catch { return null; }
    }

    public static async Task DownloadAndRunAsync(UpdateInfo info)
    {
        var path = Path.Combine(Path.GetTempPath(), "Aria-Setup.exe");
        using (var s = await Http.GetStreamAsync(info.Url))
        using (var f = File.Create(path))
            await s.CopyToAsync(f);
        Process.Start(new ProcessStartInfo(path, "/SILENT /NORESTART") { UseShellExecute = true });
    }
}
