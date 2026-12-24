using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using NAudio.Wave;

namespace Aria;

/// <summary>Araç kullanan asistan, hatırlatıcılar, oyun modu, kısayollar, ayarlar paneli.</summary>
public partial class MainWindow
{
    ToolRunner? _tools;
    readonly ToolHost _toolHost = new();
    readonly SemaphoreSlim _speakGate = new(1, 1);
    bool _gameMode, _gameManual, _gameAuto, _autoGame = true, _continuous = true, _clipWatch = true;
    bool _stopSpeak;
    float[]? _env;
    DateTime _envStart;
    int _mouth; // 0 yok, 1 ses eğrisi, 2 yapay (Windows sesi)
    System.Media.SoundPlayer? _player;
    string _lastClip = "";
    DateTime _lastWatchdog = DateTime.MinValue;
    IntPtr _hwnd;
    HwndSource? _src;
    WaveInEvent? _mwi;
    MemoryStream? _mms;

    // ---------------- başlangıç ----------------
    void InitAgent()
    {
        _continuous = Prefs.GetBool("continuous", true);
        _autoGame = Prefs.GetBool("autogame", true);
        _clipWatch = Prefs.GetBool("clipwatch", true);
        Perf.Anim = Prefs.GetBool("anim", true);
        ApplyPerfMode(int.TryParse(Prefs.Get("perfmode"), out var pmode) ? pmode : 0);
        Topmost = Prefs.GetBool("topmost", false);
        foreach (var c in Stores.Chat.All().TakeLast(20)) _history.Add((c.Role == "user" ? "user" : "model", c.Text));

        _toolHost.Gemini = () => _gemini;
        _toolHost.Confirm = ConfirmAsync;
        _toolHost.GetClipboard = GetClipboardAsync;
        _toolHost.SetClipboard = SetClipboardAsync;
        _toolHost.CaptureScreen = CaptureScreenAsync;
        _toolHost.ReadAloud = t => Dispatcher.InvokeAsync(() => SpeakAsync(t, true, 6000)).Task.Unwrap();
        _toolHost.SetGameMode = on => Dispatcher.Invoke(() => SetGameMode(on, true));
        _toolHost.SystemSummary = () =>
        {
            var (p, used, total) = SystemStats.Ram();
            return $"İşlemci yüzde {SystemStats.Cpu():0}, bellek yüzde {p} ({used:0.0}/{total:0.0} GB).";
        };
        _toolHost.WeatherSummary = async () =>
        {
            var w = await InfoService.GetWeatherAsync();
            return w is null ? "Hava durumu alınamadı." : $"{w.City}: {w.Temp:0}°C, {w.Desc}, en yüksek {w.Max:0}, en düşük {w.Min:0}.";
        };
        _toolHost.Meeting = MeetingAsync;
        _toolHost.Plugin = (name, start) => Dispatcher.Invoke(() => PluginControl(name, start));
        _tools = new ToolRunner(_toolHost);
        RegisterHotkeys();
        InitWakeExtras();
        InitRemote();
        SideVersion.Text = "ARIA v" + Updater.Current.ToString(3);

        // Avatarın dudak hareketi: çalan sesin seviyesini avatara aktarır
        var at = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        at.Tick += (_, _) =>
        {
            if (!IsVisible || HomeGrid.Visibility != Visibility.Visible) return;
            double target = 0;
            if (_mouth == 1 && _env != null)
            {
                int idx = (int)((DateTime.Now - _envStart).TotalMilliseconds / 40);
                target = idx >= 0 && idx < _env.Length ? _env[idx] : 0;
            }
            else if (_mouth == 2)
            {
                double t = Environment.TickCount64 / 1000.0;
                target = 0.35 + 0.35 * Math.Abs(Math.Sin(t * 9)) * Math.Abs(Math.Sin(t * 3.1));
            }
            Avatar.Level = target;
        };
        at.Start();
    }

    async Task<(string said, string reply)> RunAgentAsync(string userText, byte[]? audio)
    {
        var g = _gemini ?? throw new InvalidOperationException("Gemini bağlı değil.");
        var past = _history.Skip(Math.Max(0, _history.Count - 24)).ToList();
        return await g.AgentAsync(past, userText, audio, PromptBuilder.Build(), (n, a) => _tools!.CallAsync(n, a));
    }

    void RecordTurn(string user, string reply)
    {
        _history.Add(("user", user));
        _history.Add(("model", reply));
        if (_history.Count > 60) _history.RemoveRange(0, _history.Count - 60);
        Stores.Chat.Add(new ChatItem { Time = DateTime.Now, Role = "user", Text = user }, 1000);
        Stores.Chat.Add(new ChatItem { Time = DateTime.Now, Role = "model", Text = reply }, 1000);
        if (_page == PageId.Assistant) RefreshChat();
    }

    async Task FollowUpsAsync()
    {
        for (int i = 0; i < 3 && _continuous; i++)
            if (!await VoiceTurnAsync(true)) break;
    }

    // ---------------- arayüze bağlı araç işleri ----------------
    Task<bool> ConfirmAsync(string message)
        => Task.FromResult(MessageBox.Show(message, "Aria onayı", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);

    Task<string?> GetClipboardAsync()
    {
        for (int i = 0; i < 4; i++)
        {
            try { return Task.FromResult(Clipboard.ContainsText() ? Clipboard.GetText() : null); }
            catch { Thread.Sleep(40); }
        }
        return Task.FromResult<string?>(null);
    }

    Task SetClipboardAsync(string text)
    {
        for (int i = 0; i < 4; i++)
        {
            try { Clipboard.SetDataObject(text, true); break; }
            catch { Thread.Sleep(40); }
        }
        return Task.CompletedTask;
    }

    async Task<byte[]?> CaptureScreenAsync()
    {
        // Aria'nın kendi penceresi görüntüye girmesin
        bool wasVisible = IsVisible;
        if (wasVisible) { Hide(); await Task.Delay(400); }
        try
        {
            return await Task.Run<byte[]?>(() =>
            {
                var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
                int w = Math.Min(1600, b.Width);
                int h = Math.Max(1, b.Height * w / b.Width);
                using var small = new System.Drawing.Bitmap(bmp, w, h);
                using var ms = new MemoryStream();
                small.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
                return ms.ToArray();
            });
        }
        finally
        {
            if (wasVisible) Show();
        }
    }

    // ---------------- seslendirme (parça parça, ilk cümle hemen) ----------------
    static List<string> Chunks(string text)
    {
        if (text.Trim().Length <= 450) return new List<string> { text.Trim() }; // tek istek = daha az kota
        var res = new List<string>();
        var cur = new StringBuilder();
        foreach (var s0 in Regex.Split(text.Trim(), @"(?<=[\.\!\?…])\s+|\n+"))
        {
            var s = s0.Trim();
            if (s.Length == 0) continue;
            int max = res.Count == 0 ? 160 : 350;
            if (cur.Length > 0 && cur.Length + s.Length > max) { res.Add(cur.ToString()); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(s);
        }
        if (cur.Length > 0) res.Add(cur.ToString());
        return res;
    }

    async Task SpeakChunksAsync(string text, int maxChars, Func<string, Task<byte[]>> synth)
    {
        if (text.Length > maxChars) text = text[..maxChars];
        var chunks = Chunks(text);
        if (chunks.Count == 0) return;
        await _speakGate.WaitAsync();
        try
        {
            _stopSpeak = false;
            var next = synth(chunks[0]);
            for (int i = 0; i < chunks.Count; i++)
            {
                var wav = await next;
                if (i + 1 < chunks.Count) next = synth(chunks[i + 1]);
                if (_stopSpeak) break;
                _env = WavEnvelope.Compute(wav);
                _envStart = DateTime.Now;
                _mouth = 1;
                await Task.Run(() =>
                {
                    using var ms = new MemoryStream(wav);
                    using var p = new System.Media.SoundPlayer(ms);
                    _player = p;
                    try { p.PlaySync(); } finally { _player = null; }
                });
                _mouth = 0;
                if (_stopSpeak) break;
            }
        }
        finally { _speakGate.Release(); }
    }

    void StopSpeaking()
    {
        _stopSpeak = true;
        try { _player?.Stop(); } catch { }
        LocalVoice.Stop();
    }

    // ---------------- her saniye çalışan işler ----------------
    void TickAgent(int tick)
    {
        _cpuNow = SystemStats.Cpu();
        UpdateRemoteBanner();
        var now = DateTime.Now;
        var due = Stores.Reminders.All().Where(r => !r.Done && r.Due <= now).ToList();
        if (due.Count > 0)
        {
            Stores.Reminders.Mutate(l => { foreach (var r in l) if (!r.Done && r.Due <= now) r.Done = true; });
            foreach (var r in due) _ = NotifyAsync("Hatırlatma: " + r.Text, !_gameMode);
        }
        if (PageSettings.Visibility == Visibility.Visible && TabMikrofon.Visibility == Visibility.Visible) UpdateWakeStatus();
        if (tick % 2 == 0 && _clipWatch && !_gameMode) CheckClipboard();
        if (tick % 3 == 0) CheckGameMode();
        if (tick % 20 == 7) WakeWatchdog();
        if (tick % 60 == 5) Watchdog();
        if (tick % 120 == 10) _ = CheckWatchesAsync();
    }

    async Task NotifyAsync(string text, bool speak)
    {
        ReplyText.Text = text;
        _tray?.ShowBalloonTip(5000, "Aria", text.Length > 200 ? text[..200] : text, System.Windows.Forms.ToolTipIcon.None);
        if (speak && _gemini != null) await SpeakAsync(text, true);
    }

    void CheckClipboard()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            var t = Clipboard.GetText();
            if (t == _lastClip || t.Length < 4 || t.Length > 3000) return;
            _lastClip = t;
            if (LooksSecret(t)) return;
            Stores.Clips.Add(new ClipItem { Time = DateTime.Now, Text = t }, 300);
        }
        catch { }
    }

    static bool LooksSecret(string t)
        => !t.Contains(' ') && t.Length is >= 8 and <= 64 && t.Any(char.IsDigit) && t.Any(char.IsLetter)
           && (t.Any(char.IsUpper) || t.Any(c => !char.IsLetterOrDigit(c)));

    // ---------------- oyun modu ----------------
    static readonly string[] NotGames = { "explorer", "Aria", "SearchHost", "ShellExperienceHost", "StartMenuExperienceHost", "LockApp", "TextInputHost" };

    void CheckGameMode()
    {
        if (!_autoGame || _gameManual) return;
        bool full = false;
        var fg = Native.Foreground();
        if (fg is { } f && !NotGames.Contains(f.process))
        {
            var r = f.rect;
            var scr = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            full = (r.Right - r.Left) >= scr.Bounds.Width && (r.Bottom - r.Top) >= scr.Bounds.Height;
        }
        if (full != _gameAuto) { _gameAuto = full; SetGameMode(full, false); }
    }

    void SetGameMode(bool on, bool manual)
    {
        if (manual) _gameManual = on;
        _gameMode = on;
        Perf.Low = on;
        if (StatusText.Text is "Sistem Çevrimiçi" or "Oyun modu") StatusText.Text = on ? "Oyun modu" : "Sistem Çevrimiçi";
        OnGameChanged(on);
    }

    // ---------------- sistem bekçisi ve takip listesi ----------------
    void Watchdog()
    {
        if ((DateTime.Now - _lastWatchdog).TotalMinutes < 60) return;
        string? msg = null;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            double used = 1.0 - (double)d.AvailableFreeSpace / d.TotalSize;
            if (used > 0.92) msg = $"Sistem diski yüzde {used * 100:0} dolu. İstersen büyük dosyalara bakalım.";
        }
        catch { }
        if (msg is null)
        {
            var (p, _, _) = SystemStats.Ram();
            if (p > 92) msg = $"Bellek yüzde {p} dolu, bilgisayar yavaşlayabilir.";
        }
        if (msg is null) return;
        _lastWatchdog = DateTime.Now;
        _ = NotifyAsync(msg, !_gameMode);
    }

    async Task CheckWatchesAsync()
    {
        if (_gemini is null || _gameMode) return;
        foreach (var w in Stores.Watches.All())
        {
            if ((DateTime.Now - w.LastCheck).TotalMinutes < 30) continue;
            Stores.Watches.Mutate(l => { var x = l.FirstOrDefault(i => i.Id == w.Id); if (x != null) x.LastCheck = DateTime.Now; });
            try
            {
                var ans = (await _gemini.SimpleAsync(
                    $"{w.Query}\nKoşul: {w.Condition}\nGüncel bilgiye bakarak koşul şu an gerçekleşiyor mu? Gerçekleşiyorsa 'EVET:' ile başlayıp kısaca değeri yaz, değilse sadece 'HAYIR' yaz.",
                    grounded: true)).Trim();
                if (ans.StartsWith("EVET", StringComparison.OrdinalIgnoreCase))
                {
                    Stores.Watches.RemoveAll(i => i.Id == w.Id);
                    await NotifyAsync("Takip uyarısı: " + ans.Replace("EVET:", "").Trim(), true);
                }
            }
            catch { }
        }
    }

    // ---------------- toplantı kaydı ----------------
    async Task<string> MeetingAsync(bool start)
    {
        if (start)
        {
            if (_mwi != null) return "Kayıt zaten sürüyor.";
            _wake?.Pause();
            _mms = new MemoryStream();
            _mwi = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 200 };
            _mwi.DataAvailable += (_, e) => { if (_mms != null && _mms.Length < 16000L * 2 * 60 * 6) _mms.Write(e.Buffer, 0, e.BytesRecorded); };
            _mwi.StartRecording();
            return "Kayda başladım. En fazla 6 dakika kaydederim. Bitirmek için 'kaydı bitir' de.";
        }
        if (_mwi is null || _mms is null) return "Aktif bir kayıt yok.";
        _mwi.StopRecording();
        _mwi.Dispose();
        _mwi = null;
        var pcm = _mms.ToArray();
        _mms = null;
        if (_wakeOn) _wake?.Resume();
        if (pcm.Length < 16000 * 2 * 3) return "Kayıt çok kısa.";
        var g = _gemini ?? throw new InvalidOperationException("Gemini bağlı değil.");
        return await g.SimpleAsync("Bu bir toplantı ya da ders kaydı. Ana noktaları, alınan kararları, yapılacakları ve geçen tarihleri özetle. Düz cümlelerle yaz.", audio: GeminiClient.PcmToWav(pcm, 16000));
    }

    // ---------------- kısayollar ----------------
    void RegisterHotkeys()
    {
        try
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            _src = HwndSource.FromHwnd(_hwnd);
            _src?.AddHook(WndProc);
            uint m = Native.MOD_CONTROL | Native.MOD_ALT;
            Native.RegisterHotKey(_hwnd, 1, m, 0x41); // A
            Native.RegisterHotKey(_hwnd, 2, m, 0x53); // S
            Native.RegisterHotKey(_hwnd, 3, m, 0x54); // T
            Native.RegisterHotKey(_hwnd, 4, m, 0x20); // Boşluk
            Native.RegisterHotKey(_hwnd, 5, m, 0x4B); // K: uzaktan erişimi hemen kes
        }
        catch { }
    }

    void UnregisterHotkeys()
    {
        try { for (int i = 1; i <= 5; i++) Native.UnregisterHotKey(_hwnd, i); } catch { }
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            handled = true;
            switch (wParam.ToInt32())
            {
                case 1: ShowFromTray(); Input.Focus(); break;
                case 2: StopSpeaking(); break;
                case 3: _ = SelectedTextAsync(); break;
                case 4: _ = VoiceHotkeyAsync(); break;
                case 5: RevokeRemote(); break;
            }
        }
        return IntPtr.Zero;
    }

    async Task VoiceHotkeyAsync()
    {
        if (await VoiceTurnAsync()) await FollowUpsAsync();
    }

    /// <summary>Seçili metni kopyalar, sesle verdiğin talimatı uygular, sonucu seçili metnin yerine yapıştırır.</summary>
    async Task SelectedTextAsync()
    {
        if (_busy || _gemini is null) return;
        _busy = true;
        try
        {
            _wake?.Pause();
            await Native.CtrlAsync(0x43); // Ctrl+C
            await Task.Delay(150);
            var sel = await GetClipboardAsync();
            if (string.IsNullOrWhiteSpace(sel)) { ReplyText.Text = "Önce bir metin seç."; return; }
            StatusText.Text = "Ne yapayım?";
            SetState(AriaState.Listening);
            System.Media.SystemSounds.Asterisk.Play();
            await Task.Delay(400);
            var wav = await MicRecorder.RecordAsync(10, 4000);
            if (wav is null) return;
            SetState(AriaState.Thinking);
            StatusText.Text = "Düşünüyor";
            var result = await _gemini.SimpleAsync(
                "Aşağıdaki metin üzerinde ses kaydındaki talimatı uygula (düzelt, kısalt, çevir, yeniden yaz gibi). Sadece sonuç metnini ver, açıklama ekleme.\n\nMETİN:\n" + sel,
                audio: wav);
            await SetClipboardAsync(result);
            await Task.Delay(100);
            await Native.CtrlAsync(0x56); // Ctrl+V
            ReplyText.Text = result;
            ActionLog.Add("selected_text -> " + (result.Length > 80 ? result[..80] + "…" : result));
        }
        catch (Exception ex) { ReplyText.Text = ex.Message; }
        finally
        {
            SetState(AriaState.Idle);
            StatusText.Text = "Sistem Çevrimiçi";
            _busy = false;
            if (_wakeOn) _wake?.Resume();
        }
    }

    // ---------------- ayarlar paneli ----------------
    void RefreshSettings()
    {
        _loadingVoices = true;
        var eng = Prefs.Get("engine") ?? "gemini";
        EngineWindows.IsChecked = eng == "windows";
        EnginePiper.IsChecked = eng == "piper";
        EngineGemini.IsChecked = eng != "windows" && eng != "piper";
        PiperList.ItemsSource = PiperVoice.Voices;
        PiperList.SelectedItem = Prefs.Get("pipervoice") ?? PiperVoice.Voices[0];
        PiperStatus.Text = PiperVoice.Installed(Prefs.Get("pipervoice") ?? PiperVoice.Voices[0]) ? "Yerel ses kurulu." : "Yerel ses henüz kurulu değil. 'Kur ve test et' düğmesine bas.";
        PersonaList.ItemsSource = PromptBuilder.Personas;
        PersonaList.SelectedItem = Prefs.Get("persona") ?? "Dengeli";
        ContinuousCheck.IsChecked = _continuous;
        AutoGameCheck.IsChecked = _autoGame;
        ClipCheck.IsChecked = _clipWatch;
        AnimCheck.IsChecked = Perf.Anim;
        TopmostCheck.IsChecked = Topmost;
        PowerPlanCheck.IsChecked = Prefs.GetBool("gamepower", false);
        var ws = Prefs.Get("wakesens") ?? "1";
        SensLow.IsChecked = ws == "0";
        SensHigh.IsChecked = ws == "2";
        SensNormal.IsChecked = ws != "0" && ws != "2";
        var pm = Prefs.Get("perfmode") ?? "0";
        PerfHigh.IsChecked = pm == "1";
        PerfQuality.IsChecked = pm == "2";
        PerfBalanced.IsChecked = pm != "1" && pm != "2";
        GameCheck.IsChecked = _gameMode;
        ApiStatus.Text = "";
        TtsList.ItemsSource = _ttsModels;
        TtsList.SelectedItem = _ttsModel;
        TtsStatus.Text = _lastTtsError.Length > 0 ? "Son Gemini ses hatası: " + _lastTtsError : "Model: " + (_ttsModel ?? "bulunamadı");
        MemoryList.ItemsSource = Stores.Memory.All();
        VersionText.Text = "Sürüm " + Updater.Current;
        _loadingVoices = false;
        RefreshPrivacy();
    }

    void UpdateWakeStatus()
    {
        if (!_wakeOn) { WakeStatus.Text = "Kapalı. Yukarıdaki 'Mikrofon Etkinleştir' düğmesini aç."; LevelBar.Width = 0; return; }
        if (_wake is null) { WakeStatus.Text = "Başlatılamadı: " + (_wakeError ?? "başlatılıyor…"); LevelBar.Width = 0; return; }
        WakeStatus.Text = $"Motor: {_wake.Engine} · dinliyor";
        LevelBar.Width = Math.Clamp(_wake.Level / 4000.0, 0, 1) * 300;
        HeardLast.Text = _lastHeard.Length == 0 ? "Henüz bir şey duymadım." : "Son duyduğum: " + _lastHeard;
    }

    void RefreshPrivacy()
        => PrivacyInfo.Text = $"Kayıtlı: {Stores.Memory.Count} hafıza notu, {Stores.Chat.Count} sohbet satırı, {Stores.Clips.Count} pano kaydı. Hepsi sadece bu bilgisayarda durur.";

    void OnTtsPicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingVoices || TtsList.SelectedItem is not string m) return;
        _ttsModel = m;
        Prefs.Set("ttsmodel", m);
        _ttsCooldown = DateTime.MinValue;
        TtsStatus.Text = "Model: " + m;
    }

    async void OnTtsTest(object sender, RoutedEventArgs e)
    {
        if (_gemini is null || _ttsModel is null) { TtsStatus.Text = "Ses modeli bulunamadı."; return; }
        TtsStatus.Text = "Deneniyor…";
        _ttsCooldown = DateTime.MinValue;
        _wake?.Pause();
        try
        {
            var wav = await _gemini.SynthesizeAsync("Merhaba, ben Aria. Gemini sesiyle konuşuyorum.", _ttsModel, _voice, _style);
            TtsStatus.Text = "Çalışıyor, çalınıyor…";
            await Task.Run(() =>
            {
                using var ms = new MemoryStream(wav);
                using var p = new System.Media.SoundPlayer(ms);
                p.PlaySync();
            });
            _lastTtsError = "";
            TtsStatus.Text = "Gemini sesi çalışıyor. Model: " + _ttsModel;
        }
        catch (Exception ex)
        {
            TtsStatus.Text = "Hata: " + ex.Message + (GeminiClient.LastRawError.Length > 0 ? "\n" + GeminiClient.LastRawError : "");
        }
        finally { if (_wakeOn) _wake?.Resume(); }
    }

    void OnPiperVoicePicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingVoices || PiperList.SelectedItem is not string v) return;
        Prefs.Set("pipervoice", v);
        PiperStatus.Text = PiperVoice.Installed(v) ? "Yerel ses kurulu." : "Bu ses henüz kurulu değil. 'Kur ve test et' düğmesine bas.";
    }

    async void OnPiperTest(object sender, RoutedEventArgs e)
    {
        var v = Prefs.Get("pipervoice") ?? PiperVoice.Voices[0];
        _wake?.Pause();
        try
        {
            await PiperVoice.EnsureAsync(v, s => Dispatcher.Invoke(() => PiperStatus.Text = s));
            PiperStatus.Text = "Çalınıyor…";
            var wav = await PiperVoice.SynthAsync("Merhaba, ben Aria. Yerel sesimle konuşuyorum, kota derdim yok.", v);
            await Task.Run(() =>
            {
                using var ms = new MemoryStream(wav);
                using var p = new System.Media.SoundPlayer(ms);
                p.PlaySync();
            });
            PiperStatus.Text = "Yerel ses çalışıyor.";
        }
        catch (Exception ex) { PiperStatus.Text = "Hata: " + ex.Message; }
        finally { if (_wakeOn) _wake?.Resume(); }
    }

    void OnEnginePicked(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Prefs.Set("engine", EngineWindows.IsChecked == true ? "windows" : EnginePiper.IsChecked == true ? "piper" : "gemini");
        _ttsCooldown = DateTime.MinValue;
    }

    void OnPersonaPicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingVoices || PersonaList.SelectedItem is not string p) return;
        Prefs.Set("persona", p);
    }

    void OnContinuousToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _continuous = ContinuousCheck.IsChecked == true;
        Prefs.SetBool("continuous", _continuous);
    }

    void OnAutoGameToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _autoGame = AutoGameCheck.IsChecked == true;
        Prefs.SetBool("autogame", _autoGame);
        if (!_autoGame && !_gameManual) SetGameMode(false, false);
    }

    void OnClipToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _clipWatch = ClipCheck.IsChecked == true;
        Prefs.SetBool("clipwatch", _clipWatch);
    }

    void OnMemoryDelete(object sender, RoutedEventArgs e)
    {
        if (MemoryList.SelectedItem is not MemoryItem m) return;
        Stores.Memory.RemoveAll(x => x.Id == m.Id);
        MemoryList.ItemsSource = Stores.Memory.All();
        RefreshPrivacy();
    }

    void OnClearHistory(object sender, RoutedEventArgs e)
    {
        Stores.Chat.Clear();
        _history.Clear();
        RefreshPrivacy();
    }

    void OnClearClips(object sender, RoutedEventArgs e)
    {
        Stores.Clips.Clear();
        RefreshPrivacy();
    }

    void OnOpenLog(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(ActionLog.PathOf)) File.WriteAllText(ActionLog.PathOf, "");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ActionLog.PathOf) { UseShellExecute = true });
        }
        catch { }
    }

    void OnWipeAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Hafıza, sohbet geçmişi, pano geçmişi, günlük, hatırlatıcılar, rutinler ve eylem günlüğü silinsin mi?", "Aria", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Stores.Memory.Clear(); Stores.Chat.Clear(); Stores.Clips.Clear(); Stores.Journal.Clear();
        Stores.Reminders.Clear(); Stores.Routines.Clear(); Stores.Watches.Clear();
        ActionLog.Clear();
        _history.Clear();
        MemoryList.ItemsSource = Stores.Memory.All();
        RefreshPrivacy();
    }
}
