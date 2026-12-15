using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace Aria;

/// <summary>
/// Aria'nın yerel sesi (Piper, açık kaynak). İnternet ve kota gerektirmez, sadece ilk kurulumda
/// ses motoru ile Türkçe ses modeli indirilir.
/// </summary>
public static class PiperVoice
{
    public static readonly string[] Voices = { "fettah", "fahrettin", "dfki" };

    const string ZipUrl = "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip";
    const string VoiceBase = "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/tr/tr_TR/";

    static string Root => Path.Combine(AppPaths.Dir, "piper");
    static string Exe => Path.Combine(Root, "piper", "piper.exe");
    static string ModelPath(string v) => Path.Combine(Root, "voices", $"tr_TR-{v}-medium.onnx");

    public static bool Installed(string voice)
        => File.Exists(Exe) && File.Exists(ModelPath(voice)) && File.Exists(ModelPath(voice) + ".json");

    static async Task DownloadAsync(string url, string dest, string label, Action<string> status)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        res.EnsureSuccessStatusCode();
        long total = res.Content.Headers.ContentLength ?? 0;
        using var src = await res.Content.ReadAsStreamAsync();
        using var dst = File.Create(dest);
        var buf = new byte[81920];
        long done = 0;
        int n, last = -1;
        while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            await dst.WriteAsync(buf, 0, n);
            done += n;
            if (total > 0)
            {
                int p = (int)(done * 100 / total);
                if (p != last) { last = p; status($"{label} indiriliyor %{p}"); }
            }
        }
    }

    /// <summary>Ses motorunu ve seçilen sesi (yoksa) indirir.</summary>
    public static async Task EnsureAsync(string voice, Action<string> status)
    {
        if (!File.Exists(Exe))
        {
            var zip = Path.Combine(Path.GetTempPath(), "aria-piper.zip");
            await DownloadAsync(ZipUrl, zip, "Aria ses motoru", status);
            status("Ses motoru açılıyor…");
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, Root, true));
            try { File.Delete(zip); } catch { }
        }
        var model = ModelPath(voice);
        if (!File.Exists(model)) await DownloadAsync($"{VoiceBase}{voice}/medium/tr_TR-{voice}-medium.onnx", model, "Ses modeli", status);
        if (!File.Exists(model + ".json")) await DownloadAsync($"{VoiceBase}{voice}/medium/tr_TR-{voice}-medium.onnx.json", model + ".json", "Ses ayarı", status);
        status("Hazır.");
    }

    /// <summary>Metni sese çevirir, çalınabilir WAV verisi döndürür.</summary>
    public static async Task<byte[]> SynthAsync(string text, string voice)
    {
        if (!Installed(voice)) throw new InvalidOperationException("Yerel ses kurulu değil.");
        var tmp = Path.Combine(Path.GetTempPath(), "aria-" + Guid.NewGuid().ToString("N") + ".wav");
        var psi = new ProcessStartInfo(Exe, $"--model \"{ModelPath(voice)}\" --output_file \"{tmp}\" --quiet")
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(Exe)!
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Ses motoru başlatılamadı.");
        var err = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteLineAsync(text.Replace('\n', ' ').Replace('\r', ' '));
        p.StandardInput.Close();
        if (!p.WaitForExit(40000)) { try { p.Kill(); } catch { } throw new InvalidOperationException("Ses üretimi zaman aşımına uğradı."); }
        if (!File.Exists(tmp)) throw new InvalidOperationException("Ses üretilemedi: " + await err);
        var bytes = await File.ReadAllBytesAsync(tmp);
        try { File.Delete(tmp); } catch { }
        return bytes;
    }
}
