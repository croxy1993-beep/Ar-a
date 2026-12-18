using System;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.Win32;
using NAudio.Wave;

namespace Aria;

/// <summary>Arka planda sürekli "Aria" kelimesini bekler. Windows'un kendi konuşma tanıması, internet ve API kullanmaz.</summary>
public sealed class SapiWakeService : IWake
{
    static readonly string[] WakeWords = { "aria", "arya", "hey aria", "hey arya", "hi aria" };
    // Başka sözleri "Aria" sanmasın diye tanıyıcıya şaşırtma kelimeler de veriyoruz.
    static readonly string[] Decoys =
    {
        "merhaba", "selam", "tamam", "evet", "hayir", "nasilsin", "tesekkurler", "simdi", "bugun", "oyun", "muzik", "ses",
        "ac", "kapat", "hello", "hey", "okay", "yes", "no", "what", "play", "stop", "music", "game", "open", "close",
        "thanks", "good", "one", "two", "three", "hi", "area", "maria", "aria's"
    };

    SpeechRecognitionEngine? _eng;
    bool _running;
    public event Action<string>? Wake;
    public event Action<string>? Heard;
    public string? Error { get; private set; }
    public double Level => 0;
    public bool Running => _running;
    public DateTime LastAudio => DateTime.Now;
    public string Engine => "Windows tanıma (yedek)";

    public bool Init()
    {
        try
        {
            var all = SpeechRecognitionEngine.InstalledRecognizers();
            var info = all.FirstOrDefault(r => r.Culture.Name == "tr-TR")
                       ?? all.FirstOrDefault(r => r.Culture.Name.StartsWith("en"))
                       ?? all.FirstOrDefault();
            if (info is null) { Error = "Windows konuşma tanıma bileşeni bulunamadı."; return false; }

            _eng = new SpeechRecognitionEngine(info);
            _eng.SetInputToDefaultAudioDevice();
            try { _eng.LoadGrammar(Build(info, true)); }
            catch { _eng.UnloadAllGrammars(); _eng.LoadGrammar(Build(info, false)); }
            _eng.SpeechRecognized += (_, e) =>
            {
                var t = e.Result.Text.Trim().ToLowerInvariant();
                Heard?.Invoke(t);
                if (WakeWords.Contains(t) && e.Result.Confidence >= 0.70f) Wake?.Invoke("");
            };
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
    }

    static Grammar Build(RecognizerInfo info, bool withDecoys)
    {
        var words = withDecoys ? WakeWords.Concat(Decoys).ToArray() : WakeWords;
        var gb = new GrammarBuilder { Culture = info.Culture };
        gb.Append(new Choices(words));
        return new Grammar(gb);
    }

    public void Resume()
    {
        if (_eng is null || _running) return;
        try { _eng.RecognizeAsync(RecognizeMode.Multiple); _running = true; }
        catch (Exception ex) { Error = ex.Message; }
    }

    public void Pause()
    {
        if (_eng is null || !_running) return;
        try { _eng.RecognizeAsyncCancel(); } catch { }
        _running = false;
    }

    public void Dispose()
    {
        Pause();
        try { _eng?.Dispose(); } catch { }
    }
}

/// <summary>Mikrofondan bir cümle kaydeder; konuşma bitince (sessizlikte) durur.</summary>
public static class MicRecorder
{
    public static async Task<byte[]?> RecordAsync(int maxSeconds = 12, int noSpeechMs = 5000)
    {
        var done = new TaskCompletionSource<bool>();
        var pcm = new MemoryStream();
        bool speech = false;
        int silentMs = 0, totalMs = 0, calib = 0;
        double floor = 0;

        using var wi = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 50 };
        wi.DataAvailable += (_, e) =>
        {
            double sum = 0;
            int n = e.BytesRecorded / 2;
            for (int i = 0; i < n; i++) { short v = BitConverter.ToInt16(e.Buffer, i * 2); sum += (double)v * v; }
            double rms = n > 0 ? Math.Sqrt(sum / n) : 0;
            pcm.Write(e.Buffer, 0, e.BytesRecorded);
            totalMs += 50;
            if (calib < 6) { floor = Math.Max(floor, rms); calib++; return; }
            double thr = Math.Max(500, floor * 2.5);
            if (rms > thr) { speech = true; silentMs = 0; }
            else if (speech) silentMs += 50;
            if (speech && silentMs >= 1200) done.TrySetResult(true);
            else if (!speech && totalMs >= noSpeechMs) done.TrySetResult(false);
            else if (totalMs >= maxSeconds * 1000) done.TrySetResult(speech);
        };
        wi.RecordingStopped += (_, _) => done.TrySetResult(speech);

        wi.StartRecording();
        bool ok = await done.Task;
        wi.StopRecording();
        return ok ? GeminiClient.PcmToWav(pcm.ToArray(), 16000) : null;
    }
}

/// <summary>Mikrofon izni: masaüstü uygulamaları için Windows izin penceresi göstermez, o yüzden durumu kendimiz kontrol ederiz.</summary>
public static class MicPermission
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public static bool NoDevice() => WaveInEvent.DeviceCount == 0;

    public static bool IsBlocked()
    {
        try
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var k = hive.OpenSubKey(Key);
                if (k?.GetValue("Value") as string == "Deny") return true;
            }
            using var np = Registry.CurrentUser.OpenSubKey(Key + @"\NonPackaged");
            var exe = Environment.ProcessPath?.Replace('\\', '#').ToLowerInvariant();
            if (np != null && exe != null)
                foreach (var n in np.GetSubKeyNames())
                    if (n.ToLowerInvariant() == exe)
                    {
                        using var a = np.OpenSubKey(n);
                        if (a?.GetValue("Value") as string == "Deny") return true;
                    }
        }
        catch { }
        return false;
    }

    public static void OpenSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true }); } catch { }
    }
}
