using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Aria;

/// <summary>Sayfalar: Ana Sayfa, Asistan, Sistem, Ayarlar, Hakkında.</summary>
public partial class MainWindow
{
    enum PageId { Home, Assistant, SystemInfo, Settings, About }
    PageId _page = PageId.Home;
    long _lastRx, _lastTx;
    DateTime _lastNet = DateTime.MinValue;
    readonly List<double> _down = new();
    bool _sysInfoLoaded;

    static Brush Hex(string s) => (Brush)new BrushConverter().ConvertFromString(s)!;

    void ShowPage(PageId p)
    {
        _page = p;
        PageAssistant.Visibility = p == PageId.Assistant ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = p == PageId.SystemInfo ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = p == PageId.Settings ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = p == PageId.About ? Visibility.Visible : Visibility.Collapsed;

        var navs = new[] { (NavHome, PageId.Home), (NavAssistant, PageId.Assistant), (NavSystem, PageId.SystemInfo), (NavSettings, PageId.Settings), (NavAbout, PageId.About) };
        foreach (var (btn, id) in navs)
        {
            btn.Background = id == p ? Hex("#403D8BFF") : Brushes.Transparent;
            btn.BorderBrush = id == p ? Hex("#A03D8BFF") : Brushes.Transparent;
        }

        switch (p)
        {
            case PageId.Assistant: RefreshChat(); break;
            case PageId.SystemInfo: LoadSysInfo(); break;
            case PageId.Settings:
                RefreshSettings();
                if (TabBtnGenel.IsChecked != true && TabBtnSes.IsChecked != true && TabBtnMik.IsChecked != true
                    && TabBtnGor.IsChecked != true && TabBtnPerf.IsChecked != true && TabBtnGiz.IsChecked != true)
                    TabBtnGenel.IsChecked = true;
                break;
            case PageId.About:
                VersionText.Text = Updater.Current.ToString();
                DevText.Text = Prefs.Get("developer") ?? "Umut Kısa";
                break;
        }
    }

    void OnNavHome(object sender, RoutedEventArgs e) => ShowPage(PageId.Home);
    void OnNavAssistant(object sender, RoutedEventArgs e) { ShowPage(PageId.Assistant); Input.Focus(); }
    void OnNavSystem(object sender, RoutedEventArgs e) => ShowPage(PageId.SystemInfo);
    void OnNavSettings(object sender, RoutedEventArgs e) => ShowPage(PageId.Settings);
    void OnNavAbout(object sender, RoutedEventArgs e) => ShowPage(PageId.About);
    void OnTaskMgr(object sender, RoutedEventArgs e) => Open("taskmgr");

    // ---- Ayarlar sekmeleri ----
    void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string key) return;
        TabGenel.Visibility = key == "Genel" ? Visibility.Visible : Visibility.Collapsed;
        TabSes.Visibility = key == "Ses" ? Visibility.Visible : Visibility.Collapsed;
        TabMikrofon.Visibility = key == "Mikrofon" ? Visibility.Visible : Visibility.Collapsed;
        TabGorunum.Visibility = key == "Görünüm" ? Visibility.Visible : Visibility.Collapsed;
        TabPerformans.Visibility = key == "Performans" ? Visibility.Visible : Visibility.Collapsed;
        TabGizlilik.Visibility = key == "Gizlilik" ? Visibility.Visible : Visibility.Collapsed;
    }

    void SelectTab(string key)
    {
        var rb = key switch { "Ses" => TabBtnSes, "Mikrofon" => TabBtnMik, "Görünüm" => TabBtnGor, "Performans" => TabBtnPerf, "Gizlilik" => TabBtnGiz, _ => TabBtnGenel };
        rb.IsChecked = true;
    }

    async void OnApiSave(object sender, RoutedEventArgs e)
    {
        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0) { ApiStatus.Text = "Önce API anahtarını yapıştır."; return; }
        ApiStatus.Text = "Kontrol ediliyor…";
        await ConnectAsync(key, fromSetup: true);
        ApiStatus.Text = _gemini is null ? "Bağlanılamadı." : "Kaydedildi, Gemini bağlantısı çalışıyor.";
        ApiKeyBox.Clear();
    }

    void OnAnimToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Perf.Anim = AnimCheck.IsChecked == true;
        Prefs.SetBool("anim", Perf.Anim);
    }

    void OnTopmostToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Topmost = TopmostCheck.IsChecked == true;
        Prefs.SetBool("topmost", Topmost);
    }

    void OnGameToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        SetGameMode(GameCheck.IsChecked == true, true);
    }

    void OnMicCheck(object sender, RoutedEventArgs e)
    {
        if (EnsureMicAccess())
            MessageBox.Show($"Mikrofon erişimi açık görünüyor ({NAudio.Wave.WaveInEvent.DeviceCount} giriş aygıtı bulundu).", "Aria", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ---- Asistan sayfası ----
    void RefreshChat()
    {
        var all = Stores.Chat.All();
        ChatList.ItemsSource = all.Skip(Math.Max(0, all.Count - 100)).ToList();
        if (ChatList.Items.Count > 0) ChatList.ScrollIntoView(ChatList.Items[ChatList.Items.Count - 1]);
    }

    // ---- Sistem sayfası ----
    static string RegStr(string path, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(path);
            return k?.GetValue(name)?.ToString() ?? "";
        }
        catch { return ""; }
    }

    void LoadSysInfo()
    {
        if (_sysInfoLoaded) return;
        _sysInfoLoaded = true;
        const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var name = RegStr(key, "ProductName");
        int.TryParse(RegStr(key, "CurrentBuild"), out var build);
        if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
        WinName.Text = name.Length > 0 ? name : "Windows";
        WinVer.Text = "Sürüm " + RegStr(key, "DisplayVersion");
        WinBuild.Text = $"Derleme: {build}.{RegStr(key, "UBR")}";
        SysCpu.Text = RegStr(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString").Trim();
        var (_, _, total) = SystemStats.Ram();
        SysRam.Text = $"{total:0} GB";
    }

    (double down, double up) NetSpeed()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = n.GetIPv4Statistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { }
        var now = DateTime.Now;
        double d = 0, u = 0;
        double dt = (now - _lastNet).TotalSeconds;
        if (_lastNet != DateTime.MinValue && dt > 0)
        {
            d = (rx - _lastRx) * 8 / 1e6 / dt;
            u = (tx - _lastTx) * 8 / 1e6 / dt;
        }
        _lastRx = rx; _lastTx = tx; _lastNet = now;
        return (Math.Max(0, d), Math.Max(0, u));
    }

    void UpdateSystemPage(double cpu)
    {
        if (PageSystem.Visibility != Visibility.Visible) return;
        var (ramPct, _, _) = SystemStats.Ram();
        double gpu = TempService.GpuLoad ?? 0;
        double diskPct = 0;
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            diskPct = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
        }
        catch { }

        RingCpu.Value = cpu; RingCpuText.Text = $"%{cpu:0}";
        RingGpu.Value = gpu; RingGpuText.Text = $"%{gpu:0}";
        RingRam.Value = ramPct; RingRamText.Text = $"%{ramPct}";
        RingDisk.Value = diskPct; RingDiskText.Text = $"%{diskPct:0}";
        CaseView.Load = cpu / 100.0;

        SysGpu.Text = TempService.GpuName ?? "—";
        if (SysCpu.Text.Length == 0 && TempService.CpuName != null) SysCpu.Text = TempService.CpuName;
        SysTempCpu.Text = TempService.LastCpu is { } c ? $"{c:0}°C" : "—";
        SysTempGpu.Text = TempService.LastGpu is { } g ? $"{g:0}°C" : "—";

        var (down, up) = NetSpeed();
        NetDown.Text = $"{down:0.0} Mbps";
        NetUp.Text = $"{up:0.0} Mbps";
        _down.Add(down);
        if (_down.Count > 48) _down.RemoveAt(0);
        NetSpark.Add(down / Math.Max(10, _down.Max()) * 100);

        var ts = TimeSpan.FromMilliseconds(Environment.TickCount64);
        Uptime.Text = $"{ts.Days} gün, {ts.Hours} saat, {ts.Minutes} dakika";
    }
}
