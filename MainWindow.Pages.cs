using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Media.Animation;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Aria;

/// <summary>Sayfalar: Ana Sayfa, Asistan, Sistem, Ayarlar, Hakkında.</summary>
public partial class MainWindow
{
    enum PageId { Home, Assistant, SystemInfo, Plugins, Settings, About }
    PageId _page = PageId.Home;
    long _lastRx, _lastTx;
    DateTime _lastNet = DateTime.MinValue;
    readonly List<double> _down = new();
    bool _sysInfoLoaded;

    static Brush Hex(string s) => (Brush)new BrushConverter().ConvertFromString(s)!;

    void ShowPage(PageId p)
    {
        _page = p;
        bool home = p == PageId.Home;
        HomeGrid.Visibility = home ? Visibility.Visible : Visibility.Collapsed;

        var pages = new (Border page, PageId id)[]
        {
            (PageAssistant, PageId.Assistant), (PageSystem, PageId.SystemInfo),
            (PagePlugins, PageId.Plugins), (PageSettings, PageId.Settings), (PageAbout, PageId.About)
        };
        foreach (var (page, id) in pages)
        {
            if (id == p)
            {
                if (page.Visibility != Visibility.Visible)
                {
                    page.Visibility = Visibility.Visible;
                    page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
                }
            }
            else page.Visibility = Visibility.Collapsed;
        }

        var navs = new[] { (NavHome, PageId.Home), (NavAssistant, PageId.Assistant), (NavSystem, PageId.SystemInfo), (NavPlugins, PageId.Plugins), (NavSettings, PageId.Settings), (NavAbout, PageId.About) };
        foreach (var (btn, id) in navs)
        {
            btn.Background = id == p ? Hex("#408A3DFF") : Brushes.Transparent;
            btn.BorderBrush = id == p ? Hex("#A08A3DFF") : Brushes.Transparent;
        }

        switch (p)
        {
            case PageId.Assistant: RefreshChat(); break;
            case PageId.Plugins: RefreshPlugins(); break;
            case PageId.SystemInfo:
                LoadSysInfo();
                if (TabSysOlcum.IsChecked != true && TabSysKasa.IsChecked != true && TabSysRapor.IsChecked != true) TabSysOlcum.IsChecked = true;
                break;
            case PageId.Settings:
                RefreshSettings();
                if (TabBtnGenel.IsChecked != true && TabBtnSes.IsChecked != true && TabBtnMik.IsChecked != true
                    && TabBtnGor.IsChecked != true && TabBtnPerf.IsChecked != true && TabBtnGiz.IsChecked != true && TabBtnTel.IsChecked != true)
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
    void OnNavPlugins(object sender, RoutedEventArgs e) => ShowPage(PageId.Plugins);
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
        TabTelefon.Visibility = key == "Telefon" ? Visibility.Visible : Visibility.Collapsed;
        if (key == "Telefon") RefreshRemoteUi();
    }

    void SelectTab(string key)
    {
        var rb = key switch { "Ses" => TabBtnSes, "Mikrofon" => TabBtnMik, "Görünüm" => TabBtnGor, "Performans" => TabBtnPerf, "Gizlilik" => TabBtnGiz, "Telefon" => TabBtnTel, _ => TabBtnGenel };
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

    // ---- Sistem sayfası: Ölçüm / Kasa / Rapor ----
    void OnSysTabChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string key) return;
        SysOlcum.Visibility = key == "Olcum" ? Visibility.Visible : Visibility.Collapsed;
        SysKasa.Visibility = key == "Kasa" ? Visibility.Visible : Visibility.Collapsed;
        SysRapor.Visibility = key == "Rapor" ? Visibility.Visible : Visibility.Collapsed;
    }

    double DiskPercent()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            return 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
        }
        catch { return 0; }
    }

    /// <summary>Ölçüm sekmesi: dört canlı kart, sıcaklıklar.</summary>
    void UpdateMeasure(double cpu)
    {
        if (PageSystem.Visibility != Visibility.Visible || SysOlcum.Visibility != Visibility.Visible) return;
        var (ramPct, _, _) = SystemStats.Ram();
        double gpu = TempService.GpuLoad ?? 0;
        double disk = DiskPercent();

        HRingCpu.Value = cpu; HTxtCpu.Text = $"%{cpu:0}"; HSparkCpu.Add(cpu);
        HRingGpu.Value = gpu; HTxtGpu.Text = $"%{gpu:0}"; HSparkGpu.Add(gpu);
        HRingRam.Value = ramPct; HTxtRam.Text = $"%{ramPct}"; HSparkRam.Add(ramPct);
        HRingDisk.Value = disk; HTxtDisk.Text = $"%{disk:0}"; HSparkDisk.Add(disk);
        HTempCpu.Text = TempService.LastCpu is { } c ? $"{c:0}°C" : "—";
        HTempGpu.Text = TempService.LastGpu is { } g ? $"{g:0}°C" : "—";
    }

    static (long bytes, int count) CleanTemp()
    {
        long bytes = 0; int count = 0;
        try
        {
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "*", opt))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.LastWriteTime < DateTime.Now.AddDays(-1) && !fi.Name.StartsWith("aria-", StringComparison.OrdinalIgnoreCase))
                    {
                        long len = fi.Length;
                        fi.Delete();
                        bytes += len; count++;
                    }
                }
                catch { }
            }
        }
        catch { }
        return (bytes, count);
    }

    async void OnOptimize(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Bir günden eski geçici dosyalar silinsin ve en çok bellek kullanan programlar listelensin mi?\n(Hiçbir program kapatılmaz.)",
                "Aria · Sistemi Optimize Et", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OptimizeText.Text = "Optimize ediliyor…";
        var (bytes, count) = await Task.Run(CleanTemp);
        var top = Process.GetProcesses()
            .OrderByDescending(p => { try { return p.WorkingSet64; } catch { return 0L; } })
            .Take(3)
            .Select(p => { try { return $"{p.ProcessName} ({p.WorkingSet64 / 1048576} MB)"; } catch { return p.ProcessName; } });
        var msg = $"{count} geçici dosya silindi, {bytes / 1048576.0:0.#} MB yer açıldı. En çok bellek kullananlar: {string.Join(", ", top)}.";
        OptimizeText.Text = msg;
        ActionLog.Add("Sistem optimizasyonu: " + msg);
    }

    // ---- Performans modu ----
    void ApplyPerfMode(int mode) => Perf.ModeLow = mode == 1;

    void OnPerfMode(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        int mode = PerfHigh.IsChecked == true ? 1 : PerfQuality.IsChecked == true ? 2 : 0;
        Prefs.Set("perfmode", mode.ToString());
        ApplyPerfMode(mode);
    }

    // ---- Yeni ana panel ----
    sealed class ProcRow
    {
        public string Name { get; set; } = "";
        public string PctText { get; set; } = "";
        public double BarWidth { get; set; }
    }

    sealed class LogRow
    {
        public string Time { get; set; } = "";
        public string Text { get; set; } = "";
    }

    int _homeTick;
    bool _homeInfoSet;

    static string WindowsName()
    {
        const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var name = RegStr(key, "ProductName");
        int.TryParse(RegStr(key, "CurrentBuild"), out var build);
        if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
        return (name.Length > 0 ? name : "Windows") + (Environment.Is64BitOperatingSystem ? " · 64 Bit" : " · 32 Bit");
    }

    void UpdateHome(double cpu, int ramPct)
    {
        if (HomeGrid.Visibility != Visibility.Visible) return;
        double disk = DiskPercent();
        XRingCpu.Value = cpu; XTxtCpu.Text = $"%{cpu:0}";
        XRingRam.Value = ramPct; XTxtRam.Text = $"%{ramPct}";
        XRingDisk.Value = disk; XTxtDisk.Text = $"%{disk:0}";
        var ts = TimeSpan.FromMilliseconds(Environment.TickCount64);
        XUptime.Text = $"Uptime {(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
        if (!_homeInfoSet) { _homeInfoSet = true; XWin.Text = WindowsName(); }

        bool phoneOn = _remote?.IsRunning == true;
        PhoneState.Text = phoneOn ? "Açık, bağlanmaya hazır" : "Bağlı Değil";
        PhoneDot.Fill = Hex(phoneOn ? "#3DFF8B" : "#FF6BFC");

        if (++_homeTick % 5 == 1) { RefreshProcs(); RefreshRecent(); }
    }

    static (string name, double mb) Mem(Process p)
    {
        try { return (p.ProcessName, p.WorkingSet64 / 1048576.0); }
        catch { return ("", 0); }
    }

    void RefreshProcs()
    {
        try
        {
            var (_, _, totalGb) = SystemStats.Ram();
            double totalMb = Math.Max(1, totalGb * 1024);
            ProcList.ItemsSource = Process.GetProcesses().Select(Mem).Where(x => x.name.Length > 0)
                .OrderByDescending(x => x.mb).Take(4)
                .Select(x => new ProcRow
                {
                    Name = x.name + ".exe",
                    PctText = $"%{x.mb / totalMb * 100:0.0}",
                    BarWidth = Math.Min(110, x.mb / totalMb * 100 * 9)
                }).ToList();
        }
        catch { }
    }

    void RefreshRecent()
    {
        var rows = new List<LogRow>();
        foreach (var l in ActionLog.Tail(4).Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            if (l.Length >= 22 && char.IsDigit(l[0])) rows.Add(new LogRow { Time = l.Substring(11, 5), Text = l[21..].Trim() });
            else rows.Add(new LogRow { Time = "", Text = l });
        }
        RecentList.ItemsSource = rows;
    }

    void OnChip(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string t)
        {
            Input.Text = t;
            OnSend(sender, e);
        }
    }

    async void OnStartHere(object sender, RoutedEventArgs e)
    {
        if (await VoiceTurnAsync()) await FollowUpsAsync();
    }

    void OnNavPhone(object sender, RoutedEventArgs e)
    {
        ShowPage(PageId.Settings);
        SelectTab("Telefon");
    }

    void OnTile(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string t) return;
        switch (t)
        {
            case "plugins": ShowPage(PageId.Plugins); break;
            case "files": OnQuickFile(sender, e); break;
            case "tasks": ShowPage(PageId.Assistant); Input.Text = "Rutinlerimi listele"; Input.Focus(); break;
            case "voice": ShowPage(PageId.Settings); SelectTab("Mikrofon"); break;
            case "pc": ShowPage(PageId.SystemInfo); break;
            case "phone": ShowPage(PageId.Settings); SelectTab("Telefon"); break;
        }
    }
}
