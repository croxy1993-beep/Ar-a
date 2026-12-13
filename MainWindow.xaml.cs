using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
    WakeWordService? _wake;
    bool _wakeOn = true;
    UpdateInfo? _update;
    string? _ttsModel;
    bool _speak = true;
    string _voice = "Kore";
    const string DefaultStyle = "sakin, güven veren, kısa ve net konuşan bir asistan";
    string _style = DefaultStyle;
    static readonly string[] Voices =
    {
        "Kore", "Puck", "Zephyr", "Charon", "Fenrir", "Leda", "Orus", "Aoede", "Callirrhoe", "Autonoe",
        "Enceladus", "Iapetus", "Umbriel", "Algieba", "Despina", "Erinome", "Algenib", "Rasalgethi", "Laomedeia", "Achernar",
        "Alnilam", "Schedar", "Gacrux", "Pulcherrima", "Achird", "Zubenelgenubi", "Vindemiatrix", "Sadachbia", "Sadaltager", "Sulafat"
    };

    public MainWindow()
    {
        InitializeComponent();
        InitVoiceUi();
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
            var now = DateTime.Now;
            TimeText.Text = now.ToString("HH:mm", tr);
            DateText.Text = now.ToString("d MMMM yyyy, dddd", tr);
            var cpu = SystemStats.Cpu();
            CpuGauge.Value = cpu;
            CpuPct.Text = $"%{cpu:0}";
            PerfText.Text = $"%{cpu:0}";
            Spark.Add(cpu);
            var (_, used, total) = SystemStats.Ram();
            RamVal.Text = $"{used:0.0} GB / {total:0.0} GB";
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
        StartWake();
        _ = CheckUpdateAsync(manual: false);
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
            _loadingModels = false;
            try { _ttsModel = GeminiClient.PickTts(await _gemini.ListTtsModelsAsync()); } catch { _ttsModel = null; }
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
        var text = Input.Text.Trim();
        if (text.Length == 0 || _busy || _gemini is null) return;
        _busy = true;
        Input.Clear();
        _history.Add(("user", text));
        StatusText.Text = "Düşünüyor";
        SetState(AriaState.Thinking);
        string? spoken = null;
        try
        {
            var reply = await _gemini.AskAsync(_history);
            _history.Add(("model", reply));
            ReplyText.Text = reply;
            spoken = reply;
        }
        catch (Exception ex)
        {
            _history.RemoveAt(_history.Count - 1);
            ReplyText.Text = ex.Message;
        }
        finally
        {
            SetState(AriaState.Idle);
            StatusText.Text = "Sistem Çevrimiçi";
            _busy = false;
        }
        if (spoken != null) await SpeakAsync(spoken);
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
        VoicePopup.PlacementTarget = target;
        VoicePopup.Placement = mode;
        VoicePopup.IsOpen = !VoicePopup.IsOpen;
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

    async Task SpeakAsync(string text, bool force = false)
    {
        if (_gemini is null || (!_speak && !force)) return;
        if (_ttsModel is null) { StatusText.Text = "Ses modeli bulunamadı"; return; }
        _wake?.Pause(); // Aria kendi sesini "Aria" sanmasın
        try
        {
            StatusText.Text = "Konuşuyor";
            SetState(AriaState.Speaking);
            var part = text.Length > 450 ? text[..450] : text;
            var wav = await _gemini.SynthesizeAsync(part, _ttsModel, _voice, _style);
            await Task.Run(() =>
            {
                using var ms = new MemoryStream(wav);
                using var player = new System.Media.SoundPlayer(ms);
                player.PlaySync();
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ses üretilemedi";
            ReplyText.Text += "\n(" + ex.Message + ")";
        }
        finally
        {
            SetState(AriaState.Idle);
            if (StatusText.Text == "Konuşuyor") StatusText.Text = "Sistem Çevrimiçi";
            if (_wakeOn) _wake?.Resume();
        }
    }

    // ---- Mikrofon, "Aria" uyanma kelimesi ----
    void StartWake()
    {
        if (!_wakeOn) return;
        if (_wake is null)
        {
            var w = new WakeWordService();
            if (!w.Init())
            {
                ReplyText.Text = "Arka planda dinleme açılamadı: " + w.Error + " Mikrofon düğmesi yine çalışır.";
                return;
            }
            w.Wake += () => Dispatcher.InvokeAsync(async () => await VoiceTurnAsync());
            _wake = w;
        }
        _wake.Resume();
    }

    void OnWakeToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        _wakeOn = WakeCheck.IsChecked == true;
        ConfigStore.Set("wake", _wakeOn ? "1" : "0");
        if (_wakeOn) StartWake(); else _wake?.Pause();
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
    async Task VoiceTurnAsync()
    {
        if (_busy || _gemini is null) return;
        _busy = true;
        try
        {
            _wake?.Pause();
            StatusText.Text = "Dinliyorum";
            SetState(AriaState.Listening);
            System.Media.SystemSounds.Asterisk.Play();
            await Task.Delay(450);
            var wav = await MicRecorder.RecordAsync();
            if (wav is null) return;

            StatusText.Text = "Düşünüyor";
            SetState(AriaState.Thinking);
            var (said, reply) = await _gemini.AskAudioAsync(_history, wav);
            if (string.IsNullOrWhiteSpace(reply)) return;
            _history.Add(("user", string.IsNullOrWhiteSpace(said) ? "(sesli istek)" : said));
            _history.Add(("model", reply));
            ReplyText.Text = reply;
            if (!IsVisible) _tray?.ShowBalloonTip(4000, "Aria", reply.Length > 200 ? reply[..200] : reply, System.Windows.Forms.ToolTipIcon.None);
            await SpeakAsync(reply, force: true);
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

    void OnNavHome(object sender, RoutedEventArgs e) { }
    void OnNavAssistant(object sender, RoutedEventArgs e) => Input.Focus();
    void OnNavSystem(object sender, RoutedEventArgs e) => Open("taskmgr");
    void OnNavSettings(object sender, RoutedEventArgs e) => OpenVoicePopup((UIElement)sender, PlacementMode.Right);
    void OnNavAbout(object sender, RoutedEventArgs e) => ReplyText.Text = "Aria · Gemini ile çalışan kişisel asistanın.";
    async void OnMic(object sender, RoutedEventArgs e) => await VoiceTurnAsync();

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
        _wake?.Dispose();
        TempService.Close();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
