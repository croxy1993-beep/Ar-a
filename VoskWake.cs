using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NAudio.Wave;
using Vosk;

namespace Aria;

public interface IWake : IDisposable
{
    /// <summary>"Aria" duyulunca tetiklenir. Parametre: aynı cümlede söylenen komut (yoksa boş).</summary>
    event Action<string>? Wake;
    /// <summary>Duyulan her cümle (hata ayıklama için).</summary>
    event Action<string>? Heard;
    string? Error { get; }
    double Level { get; }
    string Engine { get; }
    bool Running { get; }
    DateTime LastAudio { get; }
    void Resume();
    void Pause();
}

/// <summary>
/// Telefondaki gibi arka planda "Aria" bekler. Tamamen yerel (Vosk Türkçe modeli), internet sadece ilk kurulumda model indirmek için.
/// Sessizken tanıyıcıya ses verilmez, bu yüzden işlemciyi neredeyse hiç kullanmaz.
/// </summary>
public sealed class VoskWakeService : IWake
{
    const string ModelName = "vosk-model-small-tr-0.3";
    const string ModelUrl = "https://alphacephei.com/vosk/models/vosk-model-small-tr-0.3.zip";
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria", "models");

    Model? _model;
    VoskRecognizer? _rec;
    WaveInEvent? _wi;
    bool _running, _feeding;
    int _hang;
    double _floor = 200;

    public event Action<string>? Wake;
    public event Action<string>? Heard;
    public string? Error { get; private set; }
    public double Level { get; private set; }
    public bool Running => _running;
    public DateTime LastAudio { get; private set; } = DateTime.Now;
    /// <summary>0 düşük, 1 normal, 2 yüksek hassasiyet.</summary>
    public static int Sensitivity = 1;
    public string Engine => "Vosk (Türkçe, yerel)";

    public async Task<bool> InitAsync(Action<string> status)
    {
        try
        {
            var path = Path.Combine(Dir, ModelName);
            if (!Directory.Exists(Path.Combine(path, "am"))) await DownloadAsync(status);
            global::Vosk.Vosk.SetLogLevel(-1);
            _model = await Task.Run(() => new Model(path));
            _rec = new VoskRecognizer(_model, 16000.0f);
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
    }

    static async Task DownloadAsync(Action<string> status)
    {
        Directory.CreateDirectory(Dir);
        var zip = Path.Combine(Path.GetTempPath(), "aria-vosk.zip");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        using (var res = await http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            res.EnsureSuccessStatusCode();
            long total = res.Content.Headers.ContentLength ?? 0;
            using var src = await res.Content.ReadAsStreamAsync();
            using var dst = File.Create(zip);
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
                    if (p != last) { last = p; status($"Ses tanıma modeli indiriliyor %{p}"); }
                }
            }
        }
        status("Ses tanıma modeli açılıyor…");
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, Dir, true));
        try { File.Delete(zip); } catch { }
    }

    public void Resume()
    {
        if (_running || _model is null) return;
        try
        {
            _rec?.Dispose();
            _rec = new VoskRecognizer(_model, 16000.0f);
            _feeding = false; _hang = 0;
            _wi = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
            _wi.DataAvailable += OnData;
            _wi.RecordingStopped += (_, e) => { if (_running && e.Exception != null) { Error = e.Exception.Message; _running = false; } };
            _wi.StartRecording();
            _running = true;
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public void Pause()
    {
        if (!_running) return;
        _running = false;
        try { _wi?.StopRecording(); } catch { }
        try { _wi?.Dispose(); } catch { }
        _wi = null;
    }

    void OnData(object? s, WaveInEventArgs e)
    {
        if (!_running || _rec is null) return;
        double sum = 0;
        int n = e.BytesRecorded / 2;
        for (int i = 0; i < n; i++) { short v = BitConverter.ToInt16(e.Buffer, i * 2); sum += (double)v * v; }
        double rms = n > 0 ? Math.Sqrt(sum / n) : 0;
        Level = rms;
        LastAudio = DateTime.Now;
        double thr = Sensitivity switch { 0 => Math.Max(700, _floor * 4), 2 => Math.Max(300, _floor * 2), _ => Math.Max(450, _floor * 3) };
        bool loud = rms > thr;
        if (!loud) _floor = _floor * 0.98 + rms * 0.02;
        if (loud) _hang = 10;

        if (_hang > 0)
        {
            if (!loud) _hang--;
            _feeding = true;
            if (_rec.AcceptWaveform(e.Buffer, e.BytesRecorded)) Handle(_rec.Result());
        }
        else if (_feeding)
        {
            _feeding = false;
            Handle(_rec.FinalResult());
        }
    }

    void Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
            text = text.Trim();
            if (text.Length == 0) return;
            Heard?.Invoke(text);
            var tok = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < Math.Min(2, tok.Length); i++)
            {
                if (IsWake(tok[i]))
                {
                    Wake?.Invoke(string.Join(' ', tok, i + 1, tok.Length - i - 1));
                    return;
                }
                if (tok[i] == "ar" && i + 1 < tok.Length && tok[i + 1] == "ya")
                {
                    Wake?.Invoke(string.Join(' ', tok, i + 2, tok.Length - i - 2));
                    return;
                }
            }
        }
        catch { }
    }

    static string Norm(string s) => s.ToLowerInvariant().Replace('ı', 'i').Replace('ö', 'o').Replace('ü', 'u').Replace('ş', 's').Replace('ç', 'c').Replace('ğ', 'g');

    static bool IsWake(string token)
    {
        var t = Norm(token);
        if (t is "arya" or "aria" or "ariya" or "harya" or "haria" or "aryah") return true;
        return (t.StartsWith("arya") || t.StartsWith("aria")) && t.Length <= 7;
    }

    public void Dispose()
    {
        Pause();
        try { _rec?.Dispose(); } catch { }
        try { _model?.Dispose(); } catch { }
    }
}
