using System;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading.Tasks;

namespace Aria;

/// <summary>Windows'un kendi sesi. İnternet ve kota gerektirmez; Gemini sesi kotaya takılınca yedek olarak kullanılır.</summary>
public static class LocalVoice
{
    static SpeechSynthesizer? _s;

    static SpeechSynthesizer Get()
    {
        if (_s != null) return _s;
        var s = new SpeechSynthesizer();
        try
        {
            var voices = s.GetInstalledVoices().Where(x => x.Enabled).ToList();
            var v = voices.FirstOrDefault(x => x.VoiceInfo.Culture.Name.StartsWith("tr") && x.VoiceInfo.Gender == VoiceGender.Female)
                    ?? voices.FirstOrDefault(x => x.VoiceInfo.Culture.Name.StartsWith("tr"))
                    ?? voices.FirstOrDefault(x => x.VoiceInfo.Gender == VoiceGender.Female);
            if (v != null) s.SelectVoice(v.VoiceInfo.Name);
        }
        catch { }
        _s = s;
        return s;
    }

    public static Task SpeakAsync(string text)
    {
        var tcs = new TaskCompletionSource();
        var s = Get();
        EventHandler<SpeakCompletedEventArgs>? h = null;
        h = (_, _) => { s.SpeakCompleted -= h; tcs.TrySetResult(); };
        s.SpeakCompleted += h;
        s.SpeakAsync(text);
        return tcs.Task;
    }

    public static void Stop()
    {
        try { _s?.SpeakAsyncCancelAll(); } catch { }
    }
}
