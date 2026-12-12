using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Aria;

public partial class MainWindow : Window
{
    GeminiClient? _gemini;
    readonly List<(string role, string text)> _history = new();
    System.Windows.Forms.NotifyIcon? _tray;
    bool _quit;
    bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        SetupTray();
        Closing += OnClosing;
        Loaded += async (_, _) => await StartupAsync();
    }

    // ---- İlk açılış: Gemini kontrolü, sonra arayüz ----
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
        if (ok)
        {
            if (fromSetup) ConfigStore.SaveKey(key);
            _gemini = client;
            SetupPanel.Visibility = Visibility.Collapsed;
            StatusText.Text = "Hazır";
            ReplyText.Text = "Gemini bağlantısı çalışıyor. Bir şey yaz, Aria cevaplasın.";
            Ribbon.State = AriaState.Idle;
            Input.Focus();
        }
        else
        {
            ShowSetup(message);
        }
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

    void OnKeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnConnect(sender, e);
    }

    // ---- Sohbet ----
    void OnInputChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnSend(sender, e);
    }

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
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "Aria",
            Visible = true,
            ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip()
        };
        _tray.ContextMenuStrip.Items.Add("Aria'yı aç", null, (_, _) => ShowFromTray());
        _tray.ContextMenuStrip.Items.Add("Çıkış", null, (_, _) => QuitApp());
        _tray.DoubleClick += (_, _) => ShowFromTray();
    }

    void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    void OnHide(object sender, RoutedEventArgs e) => Hide();

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_quit) return;
        e.Cancel = true; // Kapatınca arka planda çalışmaya devam eder
        Hide();
    }

    void QuitApp()
    {
        _quit = true;
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
