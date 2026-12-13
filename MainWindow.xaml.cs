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
    bool _quit, _busy, _loadingModels;
    const double BarWidth = 190;

    public MainWindow()
    {
        InitializeComponent();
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
        try
        {
            var reply = await _gemini.AskAsync(_history);
            _history.Add(("model", reply));
            ReplyText.Text = reply;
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
