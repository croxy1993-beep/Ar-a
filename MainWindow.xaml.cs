using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Aria;

public partial class MainWindow : Window
{
    GeminiClient? _gemini;
    readonly List<(string role, string text)> _history = new();
    System.Windows.Forms.NotifyIcon? _tray;
    bool _quit, _busy, _loadingModels, _loadingVoices;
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
    const double BarWidth = 190;

    public MainWindow()
    {
        InitializeComponent();
        InitVoiceUi();
        SetupTray();
        StartInfoTimers();
        Closing += OnClosing;
        Loaded += async (_, _) => await StartupAsync();
    }

    // ---- Zaman, sistem, hava durumu ----
    void StartInfoTimers()
    {
        var tr = new CultureInfo("tr-TR");
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) =>
        {
            var now = DateTime.Now;
            TimeText.Text = now.ToString("HH:mm", tr);
            DateText.Text = now.ToString("dddd, d MMMM", tr);
            var cpu = SystemStats.Cpu();
            CpuText.Text = $"%{cpu:0}";
            CpuBar.Width = BarWidth * cpu / 100;
            var (p, used, total) = SystemStats.Ram();
            RamText.Text = $"%{p}";
            RamBar.Width = BarWidth * p / 100;
            RamDetail.Text = $"{used:0.0} / {total:0.0} GB";
        };
        clock.Start();

        var weather = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        weather.Tick += async (_, _) => await LoadWeatherAsync();
        weather.Start();
        Loaded += async (_, _) => await LoadWeatherAsync();
    }

    async Task LoadWeatherAsync()
    {
        var w = await InfoService.GetWeatherAsync();
        if (w is null) { CityText.Text = "Hava durumu alınamadı"; return; }
        CityText.Text = w.City;
        TempText.Text = $"{w.Temp:0}°";
        WeatherDesc.Text = w.Desc;
        WeatherDetail.Text = $"Hissedilen {w.Feels:0}°\nNem %{w.Humidity}\nRüzgâr {w.Wind:0} km/s";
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
        Ribbon.State = AriaState.Thinking;
        var client = new GeminiClient(key);
        var (ok, message) = await client.CheckAsync();
        if (!ok) { ShowSetup(message); return; }

        if (fromSetup) ConfigStore.SaveKey(key);
        _gemini = client;
        SetupPanel.Visibility = Visibility.Collapsed;
        await LoadModelsAsync();
        Ribbon.State = AriaState.Idle;
        Input.Focus();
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
            StatusText.Text = "Hazır";
            ReplyText.Text = _gemini.Model is null
                ? "Bu anahtarla kullanılabilir model bulunamadı."
                : "Gemini bağlantısı çalışıyor. Bir şey yaz, Aria cevaplasın.";
        }
        catch (Exception ex)
        {
            _loadingModels = false;
            StatusText.Text = "Model listesi alınamadı";
            ReplyText.Text = ex.Message;
        }
    }

    void OnModelButton(object sender, RoutedEventArgs e) => ModelPopup.IsOpen = !ModelPopup.IsOpen;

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
        Ribbon.State = AriaState.Idle;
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
        Ribbon.State = AriaState.Thinking;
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
            Ribbon.State = AriaState.Idle;
            StatusText.Text = "Hazır";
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
        _loadingVoices = true;
        VoiceList.ItemsSource = Voices;
        VoiceList.SelectedItem = _voice;
        StyleBox.Text = _style;
        SpeakCheck.IsChecked = _speak;
        _loadingVoices = false;
    }

    void OnVoiceButton(object sender, RoutedEventArgs e) => VoicePopup.IsOpen = !VoicePopup.IsOpen;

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
        try
        {
            StatusText.Text = "Konuşuyor";
            Ribbon.State = AriaState.Speaking;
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
            Ribbon.State = AriaState.Idle;
            if (StatusText.Text == "Konuşuyor") StatusText.Text = "Hazır";
        }
    }

    // ---- Arka planda çalışma (sistem tepsisi) ----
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

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_quit) return;
        e.Cancel = true;
        Hide();
    }

    void QuitApp()
    {
        _quit = true;
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
