using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Aria;

public partial class MainWindow : Window
{
    GeminiClient? _gemini;
    readonly List<(string role, string text)> _history = new();
    System.Windows.Forms.NotifyIcon? _tray;
    bool _quit, _busy, _loadingModels, _loadingVoices;
    IWake? _wake;
    bool _wakeOn = true;
    UpdateInfo? _update;
    string? _ttsModel;
    bool _speak = true;
    string _voice = "Kore";
    const string DefaultStyle = "sakin, güven veren, kısa ve net konuşan bir asistan";
    string _style = DefaultStyle;
    static readonly string[] Voices =
    {
        // genellikle kadın sesi olarak duyulanlar önce
        "Kore", "Zephyr", "Leda", "Aoede", "Callirrhoe", "Autonoe", "Despina", "Erinome", "Laomedeia", "Achernar",
        "Gacrux", "Pulcherrima", "Vindemiatrix", "Sulafat",
        "Puck", "Charon", "Fenrir", "Orus", "Enceladus", "Iapetus", "Umbriel", "Algieba", "Algenib", "Rasalgethi",
        "Alnilam", "Schedar", "Achird", "Zubenelgenubi", "Sadachbia", "Sadaltager"
    };

    public MainWindow()
    {
        InitializeComponent();
        InitVoiceUi();
        InitAgent();
        SetupTray();
        StartInfoTimers();
        Closing += OnClosing;
        Dispatcher.InvokeAsync(async () => { try { await StartupAsync(); } catch { } });
    }

    void SetState(AriaState s)
    {
        Glow.State = s;
        Bars.State = s;
    }

    // ---- Saat, sistem, ağ, hava durumu ----
    void StartInfoTimers()
    {
        var tr = new CultureInfo("tr-TR");
        int tick = 0;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            tick++;
            Perf.Hidden = !IsVisible;
            TickAgent(tick);
            if (!IsVisible || _gameMode) return;
            var now = DateTime.Now;
            TimeText.Text = now.ToString("HH:mm", tr);
            DateText.Text = now.ToString("d MMMM yyyy, dddd", tr);
            var cpu = SystemStats.Cpu();
            var (ramP, used, total) = SystemStats.Ram();
            PerfChart.Add(cpu, TempService.GpuLoad ?? 0, ramP);
            if (HomeLeft.Visibility == Visibility.Visible)
            {
                CpuGauge.Value = cpu;
                CpuPct.Text = $"%{cpu:0}";
                PerfText.Text = $"%{cpu:0}";
                Spark.Add(cpu);
                RamVal.Text = $"{used:0.0} GB / {total:0.0} GB";
            }
            UpdateSystemPage(cpu);
            UpdateMeasure(cpu);
            if (tick % 10 == 1) UpdateDisk();
            if (tick % 3 == 1) _ = UpdateTempsAsync();
            if (tick % 5 == 1) _ = UpdatePingAsync();
        };
        t.Start();

        var weather = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        weather.Tick += async (_, _) => await LoadWeatherAsync();
        weather.Start();
        _ = LoadWeatherAsync();
    }

    static string Fmt(long bytes)
    {
        double gb = bytes / 1073741824.0;
        return gb >= 1000 ? $"{gb / 1024:0.#} TB" : $"{gb:0} GB";
    }

    void UpdateDisk()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            DiskVal.Text = $"{Fmt(d.TotalSize - d.AvailableFreeSpace)} / {Fmt(d.TotalSize)}";
        }
        catch { }
    }

    async Task UpdateTempsAsync()
    {
        var (c, g) = await Task.Run(() => TempService.Read());
        CpuTemp.Text = c is null ? "—" : $"{c:0}°C";
        GpuTemp.Text = g is null ? "—" : $"{g:0}°C";
    }

    async Task UpdatePingAsync()
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync("1.1.1.1", 1500);
            if (r.Status == IPStatus.Success)
            {
                NetText.Text = "Bağlı";
                PingText.Text = $"Ping: {r.RoundtripTime} ms";
                SetBars(r.RoundtripTime < 50 ? 4 : r.RoundtripTime < 100 ? 3 : r.RoundtripTime < 200 ? 2 : 1);
                return;
            }
        }
        catch { }
        NetText.Text = "Bağlantı yok";
        PingText.Text = "Ping: —";
        SetBars(0);
    }

    void SetBars(int n)
    {
        var bars = new[] { Bar1, Bar2, Bar3, Bar4 };
        for (int i = 0; i < 4; i++) bars[i].Opacity = i < n ? 1 : 0.2;
    }

    async Task LoadWeatherAsync()
    {
        var w = await InfoService.GetWeatherAsync();
        if (w is null) { CityText.Text = "Alınamadı"; return; }
        CityText.Text = w.City;
        TempText.Text = $"{w.Temp:0}°C";
        WeatherDesc.Text = w.Desc;
        WeatherIcon.Text = w.Icon;
        HiLo.Text = $"↑ {w.Max:0}°C    ↓ {w.Min:0}°C";
    }

    // ---- İlk açılış: Gemini kontrolü ----
    async Task StartupAsync()
    {
        var key = ConfigStore.LoadKey();
        if (key is null) { ShowSetup(null); return; }
        await ConnectAsync(key, fromSetup: false);
    }

    async Task ConnectAsync(string key, bool fromSetup)
    {
        StatusText.Text = "Gemini kontrol ediliyor";
        SetState(AriaState.Thinking);
        var client = new GeminiClient(key);
        var (ok, message) = await client.CheckAsync();
        if (!ok) { ShowSetup(message); return; }

        if (fromSetup) ConfigStore.SaveKey(key);
        _gemini = client;
        SetupPanel.Visibility = Visibility.Collapsed;
        await LoadModelsAsync();
        SetState(AriaState.Idle);
        Input.Focus();
        _ = StartWakeAsync();
        _ = CheckUpdateAsync(manual: false);
        AskStartupOnce();
    }

    async Task LoadModelsAsync()
    {
        if (_gemini is null) return;
        try
        {
            var names = await _gemini.ListModelsAsync();
            _loadingModels = true;
            ModelList.ItemsSource = names;
            _gemini.Model = GeminiClient.PickDefault(names, ConfigStore.LoadModel());
            ModelList.SelectedItem = _gemini.Model;
            _gemini.Fallbacks = names.Where(n => n != _gemini.Model && n.Contains("flash")).Take(3).ToList();
            _loadingModels = false;
            try
            {
                _ttsModels = await _gemini.ListTtsModelsAsync();
                var savedTts = ConfigStore.Get("ttsmodel");
                _ttsModel = savedTts != null && _ttsModels.Contains(savedTts) ? savedTts : GeminiClient.PickTts(_ttsModels);
            }
            catch { _ttsModel = null; }
            ModelLabel.Text = _gemini.Model ?? "Model yok";
            StatusText.Text = "Sistem Çevrimiçi";
            ReplyText.Text = _gemini.Model is null
                ? "Bu anahtarla kullanılabilir model bulunamadı."
                : "Merhaba, ben Aria. Bir şey sor.";
        }
        catch (Exception ex)
        {
            _loadingModels = false;
            StatusText.Text = "Model listesi alınamadı";
            ReplyText.Text = ex.Message;
        }
    }

    void OnModelButton(object sender, RoutedEventArgs e)
    {
        ModelPopup.PlacementTarget = ModelBtn;
        ModelPopup.IsOpen = !ModelPopup.IsOpen;
    }

    void OnModelPicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingModels || _gemini is null || ModelList.SelectedItem is not string m) return;
        _gemini.Model = m;
        ConfigStore.SaveModel(m);
        ModelLabel.Text = m;
        ModelPopup.IsOpen = false;
    }

    void ShowSetup(string? error)
    {
        SetState(AriaState.Idle);
        StatusText.Text = "Bağlantı gerekli";
        SetupStatus.Text = error ?? "";
        SetupPanel.Visibility = Visibility.Visible;
        KeyBox.Focus();
    }

    async void OnConnect(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0) { SetupStatus.Text = "Önce API anahtarını yapıştır."; return; }
        SetupStatus.Text = "Kontrol ediliyor…";
        await ConnectAsync(key, fromSetup: true);
    }

    void OnKeyBoxKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnConnect(sender, e); }

    // ---- Sohbet ----
    void OnInputChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void OnInputKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnSend(sender, e); }

    async void OnSend(object sender, RoutedEventArgs e)
    {
        var typed = Input.Text.Trim();
        if (typed.Length == 0) return;
        Input.Clear();
        await AskTextAsync(typed, false);
    }

    async Task AskTextAsync(string text, bool forceSpeak)
    {
        if (_busy || _gemini is null) return;
        _busy = true;
        StatusText.Text = "Düşünüyor";
        SetState(AriaState.Thinking);
        string? spoken = null;
        try
        {
            var (_, reply) = await RunAgentAsync(text, null);
            RecordTurn(text, reply);
            ReplyText.Text = reply;
            spoken = reply;
            if (!IsVisible) _tray?.ShowBalloonTip(4000, "Aria", reply.Length > 200 ? reply[..200] : reply, System.Windows.Forms.ToolTipIcon.None);
        }
        catch (Exception ex)
        {
            ReplyText.Text = ex.Message;
        }
        finally
        {
            SetState(AriaState.Idle);
            StatusText.Text = "Sistem Çevrimiçi";
            _busy = false;
        }
        if (spoken != null) await SpeakAsync(spoken, forceSpeak);
    }

    // ---- Ses ----
    void InitVoiceUi()
    {
        _voice = ConfigStore.Get("voice") ?? "Kore";
        _style = ConfigStore.Get("style") ?? DefaultStyle;
        _speak = ConfigStore.Get("speak") != "0";
        _wakeOn = ConfigStore.Get("wake") != "0";
        _loadingVoices = true;
        WakeCheck.IsChecked = _wakeOn;
        StartupCheck.IsChecked = ConfigStore.Get("startup") == "1";
        VoiceList.ItemsSource = Voices;
        VoiceList.SelectedItem = _voice;
        StyleBox.Text = _style;
        SpeakCheck.IsChecked = _speak;
        _loadingVoices = false;
    }

    void OpenVoicePopup(UIElement target, PlacementMode mode)
    {
        ShowPage(PageId.Settings);
        SelectTab("Ses");
    }

    void OnVoiceButton(object sender, RoutedEventArgs e) => OpenVoicePopup(VoiceBtn, PlacementMode.Top);

    void OnSpeakToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _speak = SpeakCheck.IsChecked == true;
        ConfigStore.Set("speak", _speak ? "1" : "0");
    }

    void OnVoicePicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingVoices || VoiceList.SelectedItem is not string v) return;
        _voice = v;
        ConfigStore.Set("voice", v);
    }

    void OnStyleChanged(object sender, RoutedEventArgs e)
    {
        var s = StyleBox.Text.Trim();
        _style = s.Length == 0 ? DefaultStyle : s;
        ConfigStore.Set("style", _style);
    }

    async void OnPreview(object sender, RoutedEventArgs e)
    {
        OnStyleChanged(sender, e);
        await SpeakAsync($"Merhaba, ben Aria. Sesim böyle olacak. {_voice} sesiyle konuşuyorum.", force: true);
    }

    DateTime _ttsCooldown = DateTime.MinValue;
    string _lastTtsError = "";
    List<string> _ttsModels = new();
    bool _micAsked;

    async Task SpeakAsync(string text, bool force = false, int maxChars = 1500)
    {
        if (_gemini is null || (!_speak && !force)) return;
        _wake?.Pause(); // Aria kendi sesini "Aria" sanmasın
        _speaking = true;
        try
        {
            StatusText.Text = "Konuşuyor";
            SetState(AriaState.Speaking);
            string engine = Prefs.Get("engine") ?? "gemini";
            string piperVoice = Prefs.Get("pipervoice") ?? PiperVoice.Voices[0];
            bool done = false;

            if (engine == "gemini" && _ttsModel != null && DateTime.Now >= _ttsCooldown)
            {
                try
                {
                    await SpeakChunksAsync(text, maxChars, t => _gemini!.SynthesizeAsync(t, _ttsModel!, _voice, _style));
                    done = true;
                }
                catch (Exception ex)
                {
                    _lastTtsError = ex.Message + (GeminiClient.LastRawError.Length > 0 ? " | " + GeminiClient.LastRawError : "");
                    ActionLog.Add("gemini ses hatası: " + _lastTtsError);
                    _ttsCooldown = DateTime.Now.AddMinutes(ex.Message.Contains("kota") ? 10 : 2);
                }
            }

            // Aria'nın yerel sesi (kurulduysa): kotasız
            if (!done && engine != "windows" && PiperVoice.Installed(piperVoice))
            {
                try
                {
                    await SpeakChunksAsync(text, maxChars, t => PiperVoice.SynthAsync(t, piperVoice));
                    done = true;
                }
                catch (Exception ex) { ActionLog.Add("yerel ses hatası: " + ex.Message); }
            }

            if (!done) await LocalVoice.SpeakAsync(text.Length > maxChars ? text[..maxChars] : text);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ses çalınamadı";
            ActionLog.Add("ses hatası: " + ex.Message);
        }
        finally
        {
            SetState(AriaState.Idle);
            if (StatusText.Text == "Konuşuyor") StatusText.Text = "Sistem Çevrimiçi";
            _speaking = false;
            if (_wakeOn) _wake?.Resume();
        }
    }

    bool EnsureMicAccess()
    {
        if (MicPermission.NoDevice())
        {
            ReplyText.Text = "Mikrofon bulunamadı. Bir mikrofon tak ya da Windows ses ayarlarında seç.";
            return false;
        }
        if (MicPermission.IsBlocked())
        {
            if (!_micAsked)
            {
                _micAsked = true;
                var r = MessageBox.Show("Windows, Aria'nın mikrofonuna erişimi engelliyor.\n\nAyarlar açılsın mı? (Gizlilik > Mikrofon bölümünde 'Masaüstü uygulamalarının mikrofona erişmesine izin ver' açık olmalı.)",
                    "Aria · Mikrofon izni", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r == MessageBoxResult.Yes) MicPermission.OpenSettings();
            }
            ReplyText.Text = "Mikrofon izni kapalı. Windows Ayarları > Gizlilik > Mikrofon.";
            return false;
        }
        return true;
    }

    // ---- Mikrofon, "Aria" uyanma kelimesi ----
    DispatcherTimer? _heardTimer;
    string? _wakeError;
    string _lastHeard = "";

    void ShowHeard(string t)
    {
        _lastHeard = t;
        HeardText.Text = "Duydum: " + t;
        _heardTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _heardTimer.Stop();
        _heardTimer.Tick -= ClearHeard;
        _heardTimer.Tick += ClearHeard;
        _heardTimer.Start();
    }

    void ClearHeard(object? s, EventArgs e) { HeardText.Text = _wake != null && _wakeOn ? "Aria dinliyor" : ""; _heardTimer?.Stop(); }

    async Task StartWakeAsync()
    {
        if (!_wakeOn) return;
        if (!EnsureMicAccess()) { _wakeError = "Mikrofon izni kapalı ya da mikrofon bulunamadı."; return; }
        if (_wake is null)
        {
            IWake? w = null;
            string? err1 = null;
            var v = new VoskWakeService();
            if (await v.InitAsync(msg => Dispatcher.Invoke(() => StatusText.Text = msg))) w = v;
            else
            {
                err1 = v.Error;
                var sp = new SapiWakeService();
                if (sp.Init()) w = sp;
                else err1 += " / " + sp.Error;
            }
            StatusText.Text = "Sistem Çevrimiçi";
            if (w is null)
            {
                _wakeError = err1;
                ReplyText.Text = "Arka planda dinleme açılamadı: " + err1 + " Mikrofon düğmesi yine çalışır.";
                return;
            }
            w.Wake += cmd => Dispatcher.InvokeAsync(async () => await OnWakeAsync(cmd));
            w.Heard += t => Dispatcher.InvokeAsync(() => ShowHeard(t));
            _wake = w;
        }
        _wake.Resume();
        _wakeError = null;
        HeardText.Text = "Aria dinliyor";
        if (_tray != null) _tray.Text = "Aria · dinliyor";
    }

    async Task OnWakeAsync(string cmd)
    {
        if (_busy) return;
        cmd = cmd.Trim();
        if (cmd.Length >= 3) await AskTextAsync(cmd, true);
        else if (await VoiceTurnAsync()) await FollowUpsAsync();
    }

    void OnWakeToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _wakeOn = WakeCheck.IsChecked == true;
        ConfigStore.Set("wake", _wakeOn ? "1" : "0");
        if (_wakeOn) _ = StartWakeAsync(); else _wake?.Pause();
    }

    void OnStartupToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        bool on = StartupCheck.IsChecked == true;
        ConfigStore.Set("startup", on ? "1" : "0");
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (on) k?.SetValue("Aria", $"\"{Environment.ProcessPath}\" --tray");
            else k?.DeleteValue("Aria", false);
        }
        catch { }
    }

    /// <summary>"Aria" denince ya da mikrofon düğmesine basınca: dinle, Gemini'ye gönder, cevabı seslendir.</summary>
    async Task<bool> VoiceTurnAsync(bool followUp = false)
    {
        if (_busy || _gemini is null) return false;
        if (!EnsureMicAccess()) return false;
        _busy = true;
        bool got = false;
        try
        {
            _wake?.Pause();
            StatusText.Text = "Dinliyorum";
            SetState(AriaState.Listening);
            if (!followUp) { System.Media.SystemSounds.Asterisk.Play(); await Task.Delay(450); }
            var wav = await MicRecorder.RecordAsync(12, followUp ? 4000 : 5000);
            if (wav is null) return false;

            StatusText.Text = "Düşünüyor";
            SetState(AriaState.Thinking);
            var (said, reply) = await RunAgentAsync("", wav);
            if (string.IsNullOrWhiteSpace(reply)) return false;
            RecordTurn(string.IsNullOrWhiteSpace(said) ? "(sesli istek)" : said, reply);
            ReplyText.Text = reply;
            if (!IsVisible) _tray?.ShowBalloonTip(4000, "Aria", reply.Length > 200 ? reply[..200] : reply, System.Windows.Forms.ToolTipIcon.None);
            await SpeakAsync(reply, force: true);
            got = true;
        }
        catch (Exception ex)
        {
            ReplyText.Text = ex.Message;
        }
        finally
        {
            SetState(AriaState.Idle);
            StatusText.Text = "Sistem Çevrimiçi";
            _busy = false;
            if (_wakeOn) _wake?.Resume();
        }
        return got;
    }

    // ---- Güncelleme ----
    async Task CheckUpdateAsync(bool manual)
    {
        if (manual) { UpdateText.Text = "Kontrol ediliyor…"; UpdateBtn.Content = "Güncellemeyi denetle"; }
        var info = await Updater.CheckAsync();
        _update = info;
        if (info is null) { if (manual) UpdateText.Text = "Güncelleme bilgisi alınamadı."; return; }
        if (info.Newer)
        {
            UpdateText.Text = $"Yeni sürüm var: {info.Tag}";
            UpdateBtn.Content = "Güncelle";
            if (!manual) ReplyText.Text = $"Yeni sürüm var ({info.Tag}). Ayarlar'dan güncelleyebilirsin.";
        }
        else if (manual) UpdateText.Text = $"Güncelsin ({info.Tag}).";
    }

    async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_update?.Newer == true)
        {
            UpdateText.Text = "İndiriliyor, Aria yeniden başlayacak…";
            try
            {
                await Updater.DownloadAndRunAsync(_update);
                QuitApp();
            }
            catch (Exception ex) { UpdateText.Text = "Güncelleme başarısız: " + ex.Message; }
            return;
        }
        await CheckUpdateAsync(manual: true);
    }

    // ---- Menü ve hızlı erişim ----
    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    async void OnMic(object sender, RoutedEventArgs e) { if (await VoiceTurnAsync()) await FollowUpsAsync(); }

    void OnQuickSearch(object sender, RoutedEventArgs e)
    {
        var q = Input.Text.Trim();
        Open(q.Length == 0 ? "https://www.google.com" : "https://www.google.com/search?q=" + Uri.EscapeDataString(q));
    }

    void OnQuickFile(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog();
        if (dlg.ShowDialog() == true) Open(dlg.FileName);
    }

    void OnQuickApps(object sender, RoutedEventArgs e) => Open("shell:AppsFolder");
    void OnQuickSettings(object sender, RoutedEventArgs e) => Open("ms-settings:");

    // ---- Pencere ve sistem tepsisi ----
    void SetupTray()
    {
        System.Drawing.Icon icon = System.Drawing.SystemIcons.Application;
        try
        {
            var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/aria.ico"));
            if (s != null) icon = new System.Drawing.Icon(s.Stream);
        }
        catch { }
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon, Text = "Aria", Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip()
        };
        _tray.ContextMenuStrip.Items.Add("Aria'yı aç", null, (_, _) => ShowFromTray());
        _tray.ContextMenuStrip.Items.Add("Çıkış", null, (_, _) => QuitApp());
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    void ShowFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }
    void OnHide(object sender, RoutedEventArgs e) => Hide();
    void OnMax(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_quit) return;
        e.Cancel = true;
        Hide();
    }

    void QuitApp()
    {
        _quit = true;
        UnregisterHotkeys();
        _wake?.Dispose();
        TempService.Close();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
