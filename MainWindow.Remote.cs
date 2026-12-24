using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QRCoder;

namespace Aria;

/// <summary>Telefondan kontrol (QR kodla bağlanma), dinleme güvenilirliği ve hassasiyet ayarı.</summary>
public partial class MainWindow
{
    RemoteServer? _remote;
    bool _speaking;
    DateTime _remoteSessionUntil = DateTime.MinValue, _remoteLastUse = DateTime.MinValue;
    readonly SemaphoreSlim _authGate = new(1, 1);
    double _cpuNow;

    // ---------------- Telefon ----------------
    void InitRemote()
    {
        if (Prefs.GetBool("remote", false)) StartRemote();
    }

    bool StartRemote()
    {
        var token = Prefs.Get("remotetoken");
        if (string.IsNullOrEmpty(token)) { token = RemoteServer.NewToken(); Prefs.Set("remotetoken", token); }
        _remote ??= new RemoteServer
        {
            Ask = RemoteAskAsync,
            Command = RemoteCommandAsync,
            Status = () => { var (p, _, _) = SystemStats.Ram(); return $"Bellek %{p} dolu." + (_gameMode ? " Oyun modu açık." : ""); },
            Screen = CaptureForRemote,
            Input = RemoteInputAsync,
            StatsJson = RemoteStatsJson,
            Apps = RemoteAppsAsync,
            Windows = RemoteWindowsJson,
            OpenApp = RemoteOpenAppAsync,
            Routines = RemoteRoutinesJson,
            RunRoutine = RemoteRunRoutineAsync,
            Authorize = RemoteAuthorizeAsync,
            Disconnect = RevokeRemote
        };
        _remote.Token = token;
        return _remote.Start();
    }

    void StopRemote() => _remote?.Stop();

    static BitmapImage MakeQr(string text)
    {
        using var gen = new QRCodeGenerator();
        var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        var bi = new BitmapImage();
        using var ms = new MemoryStream(png);
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    void RefreshRemoteUi()
    {
        _loadingVoices = true;
        RemoteCheck.IsChecked = _remote?.IsRunning == true;
        RemoteScreenCheck.IsChecked = Prefs.GetBool("remote_screen", false);
        RemoteControlCheck.IsChecked = Prefs.GetBool("remote_control", false);
        StandbyCheck.IsChecked = Prefs.GetBool("keepawake", false);
        _loadingVoices = false;
        if (_remote?.IsRunning == true)
        {
            var url = $"http://{RemoteServer.LocalIp()}:{_remote.Port}/?t={_remote.Token}";
            RemoteUrlText.Text = url;
            try { QrImage.Source = MakeQr(url); QrImage.Visibility = Visibility.Visible; } catch { QrImage.Visibility = Visibility.Collapsed; }
            RemoteStatus.Text = _remote.LastRequest == DateTime.MinValue ? "Henüz bağlanan yok." : "Son bağlantı: " + _remote.LastRequest.ToString("HH:mm:ss");
        }
        else
        {
            RemoteUrlText.Text = "";
            QrImage.Source = null;
            QrImage.Visibility = Visibility.Collapsed;
            RemoteStatus.Text = Prefs.GetBool("remote", false) ? "Başlatılamadı. Port dolu olabilir." : "Kapalı.";
        }
    }

    void OnRemoteToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        if (RemoteCheck.IsChecked == true)
        {
            var r = MessageBox.Show(
                "Telefonla kontrol açılınca Aria, yalnızca aynı Wi-Fi ağındaki cihazlardan ve gizli anahtarı bilenlerden gelen komutları kabul eder.\n\nWindows güvenlik duvarı izin sorarsa 'Özel ağlar'a izin ver' de.\n\nAçılsın mı?",
                "Aria · Telefon kontrolü", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes)
            {
                _loadingVoices = true; RemoteCheck.IsChecked = false; _loadingVoices = false;
                return;
            }
            Prefs.SetBool("remote", true);
            StartRemote();
        }
        else
        {
            Prefs.SetBool("remote", false);
            StopRemote();
        }
        RefreshRemoteUi();
    }

    void OnRemoteNewKey(object sender, RoutedEventArgs e)
    {
        var t = RemoteServer.NewToken();
        Prefs.Set("remotetoken", t);
        if (_remote != null) _remote.Token = t;
        RefreshRemoteUi();
    }

    Task<string> RemoteAskAsync(string text) => Dispatcher.InvokeAsync(async () =>
    {
        if (_busy || _gemini is null) return "Aria şu an meşgul ya da bağlı değil, birazdan tekrar dene.";
        _busy = true;
        _tools!.Remote = true;
        try
        {
            var (_, reply) = await RunAgentAsync(text, null);
            RecordTurn("(telefon) " + text, reply);
            ReplyText.Text = reply;
            ActionLog.Add("Telefondan soru: " + (text.Length > 60 ? text[..60] + "…" : text));
            return reply;
        }
        catch (Exception ex) { return "Hata: " + ex.Message; }
        finally { _tools!.Remote = false; _busy = false; }
    }).Task.Unwrap();

    Task<string> RemoteCommandAsync(string cmd) => Dispatcher.InvokeAsync(async () =>
    {
        switch (cmd)
        {
            case "play_pause": case "next": case "previous": case "mute": case "volume_up": case "volume_down":
                await Native.MediaAsync(cmd);
                ActionLog.Add("Telefondan komut: " + cmd);
                return "Tamam.";
            case "lock":
                Process.Start(new ProcessStartInfo("rundll32.exe", "user32.dll,LockWorkStation") { UseShellExecute = false, CreateNoWindow = true });
                ActionLog.Add("Telefondan komut: ekranı kilitle");
                return "Ekran kilitlendi.";
            case "game_on": SetGameMode(true, true); return "Oyun modu açıldı.";
            case "game_off": SetGameMode(false, true); return "Oyun modu kapandı.";
            default:
                if (cmd.StartsWith("plugin_start:")) return PluginControl(cmd[13..], true);
                if (cmd.StartsWith("plugin_stop:")) return PluginControl(cmd[12..], false);
                return "Bilinmeyen komut.";
        }
    }).Task.Unwrap();

    // ---------------- Arka planda dinleme güvenilirliği ----------------
    void InitWakeExtras()
    {
        VoskWakeService.Sensitivity = int.TryParse(Prefs.Get("wakesens"), out var s) ? s : 1;
        Native.KeepAwake(Prefs.GetBool("keepawake", false));
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode != PowerModes.Resume) return;
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(3000);
                _wake?.Pause();
                if (_wakeOn) _wake?.Resume();
            });
        };
    }

    /// <summary>Mikrofon koptuysa ya da dinleme sessizce durduysa yeniden başlatır.</summary>
    void WakeWatchdog()
    {
        if (!_wakeOn || _wake is null || _busy || _speaking) return;
        if (!_wake.Running || (DateTime.Now - _wake.LastAudio).TotalSeconds > 12)
        {
            _wake.Pause();
            _wake.Resume();
            ActionLog.Add("Dinleme yeniden başlatıldı");
        }
    }

    void OnWakeSens(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        int s = SensLow.IsChecked == true ? 0 : SensHigh.IsChecked == true ? 2 : 1;
        VoskWakeService.Sensitivity = s;
        Prefs.Set("wakesens", s.ToString());
    }

    void AskStartupOnce()
    {
        if (Prefs.Get("startupasked") == "1") return;
        Prefs.Set("startupasked", "1");
        if (StartupCheck.IsChecked == true) return;
        var r = MessageBox.Show("Aria'nın bilgisayar açılınca arka planda otomatik başlamasını ister misin?\n(Sürekli 'Aria' diye dinleyebilmesi için önerilir. Ayarlar'dan değiştirebilirsin.)",
            "Aria", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r == MessageBoxResult.Yes) StartupCheck.IsChecked = true;
    }

    // ---------------- Uzaktan ekran ve kontrol (izinli) ----------------
    async Task<bool> RemoteAuthorizeAsync(string kind)
    {
        if (!Prefs.GetBool(kind == "screen" ? "remote_screen" : "remote_control", false)) return false;
        if (DateTime.Now < _remoteSessionUntil) { _remoteLastUse = DateTime.Now; return true; }
        await _authGate.WaitAsync();
        try
        {
            if (DateTime.Now < _remoteSessionUntil) { _remoteLastUse = DateTime.Now; return true; }
            bool ok = await Dispatcher.InvokeAsync(() =>
                MessageBox.Show("Telefon bilgisayarını görüntülemek ve kontrol etmek istiyor.\n\nİzin verilsin mi? (30 dakika geçerli. İstediğin an üstteki \"Kes\" düğmesiyle ya da Ctrl+Alt+K ile kesebilirsin.)",
                    "Aria · Uzaktan erişim", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes).Task;
            if (ok)
            {
                _remoteSessionUntil = DateTime.Now.AddMinutes(30);
                _remoteLastUse = DateTime.Now;
                ActionLog.Add("Telefon bağlantısına izin verildi");
            }
            return ok;
        }
        finally { _authGate.Release(); }
    }

    void RevokeRemote()
    {
        _remoteSessionUntil = DateTime.MinValue;
        _remoteLastUse = DateTime.MinValue;
        ActionLog.Add("Telefon bağlantısı kesildi");
    }

    void OnRemoteCut(object sender, RoutedEventArgs e)
    {
        RevokeRemote();
        RemoteBanner.Visibility = Visibility.Collapsed;
    }

    void UpdateRemoteBanner()
        => RemoteBanner.Visibility = (DateTime.Now - _remoteLastUse).TotalSeconds < 6 ? Visibility.Visible : Visibility.Collapsed;

    byte[]? CaptureForRemote(int quality, int width)
    {
        try
        {
            _remoteLastUse = DateTime.Now;
            var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            using var bmp = new System.Drawing.Bitmap(b.Width, b.Height);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
            int w = Math.Min(width, b.Width);
            int h = Math.Max(1, b.Height * w / b.Width);
            using var small = new System.Drawing.Bitmap(bmp, w, h);
            var jpeg = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
            using var ep = new System.Drawing.Imaging.EncoderParameters(1);
            ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            using var ms = new MemoryStream();
            small.Save(ms, jpeg, ep);
            return ms.ToArray();
        }
        catch { return null; }
    }

    async Task<string> RemoteInputAsync(string body)
    {
        try
        {
            _remoteLastUse = DateTime.Now;
            using var d = JsonDocument.Parse(body);
            var r = d.RootElement;
            string t = r.TryGetProperty("t", out var tv) ? tv.GetString() ?? "" : "";
            double Num(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            string Str(string k) => r.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            switch (t)
            {
                case "move": Native.MouseMove((int)Num("dx"), (int)Num("dy")); break;
                case "abs": Native.MouseAbs(Num("x"), Num("y")); break;
                case "click": { var b = Str("b"); Native.MouseClick(b == "right", b == "double" ? 2 : 1); break; }
                case "wheel": Native.Wheel((int)Num("d")); break;
                case "key": if (!Native.KeyCombo(Str("k"))) return "Bilinmeyen tuş."; break;
                case "text": Native.TypeText(Str("s")); break;
                case "media": await Native.MediaAsync(Str("a")); break;
                case "volume": await Native.SetVolumeAsync((int)Num("v")); break;
                default: return "Bilinmeyen komut.";
            }
            return "ok";
        }
        catch (Exception ex) { return "Hata: " + ex.Message; }
    }

    string RemoteStatsJson()
    {
        var (rp, used, total) = SystemStats.Ram();
        var ts = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return JsonSerializer.Serialize(new
        {
            host = Environment.MachineName,
            win = WindowsName(),
            cpu = Math.Round(_cpuNow, 1),
            ram = rp,
            ramUsedGb = Math.Round(used, 1),
            ramTotalGb = Math.Round(total, 1),
            disk = Math.Round(DiskPercent(), 1),
            gpu = Math.Round(TempService.GpuLoad ?? 0, 1),
            gpuName = TempService.GpuName,
            cpuTemp = TempService.LastCpu,
            gpuTemp = TempService.LastGpu,
            uptime = $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}",
            game = _gameMode,
            listening = _wakeOn && _wake != null,
            screenAllowed = Prefs.GetBool("remote_screen", false),
            controlAllowed = Prefs.GetBool("remote_control", false)
        });
    }

    async Task<string> RemoteAppsAsync()
    {
        var apps = await ToolRunner.InstalledAppsAsync();
        return JsonSerializer.Serialize(apps.Select(a => a.name).Distinct().OrderBy(n => n).Take(400));
    }

    string RemoteWindowsJson()
    {
        var l = System.Diagnostics.Process.GetProcesses()
            .Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0 && p.Id != Environment.ProcessId; } catch { return false; } })
            .Select(p => new { process = p.ProcessName, title = p.MainWindowTitle }).Take(40).ToList();
        return JsonSerializer.Serialize(l);
    }

    Task<string> RemoteOpenAppAsync(string name) => Dispatcher.InvokeAsync(async () =>
    {
        var args = JsonDocument.Parse(JsonSerializer.Serialize(new { name })).RootElement;
        var res = await _tools!.CallAsync("open_app", args);
        ActionLog.Add("Telefondan uygulama açıldı: " + name);
        return res;
    }).Task.Unwrap();

    string RemoteRoutinesJson()
        => JsonSerializer.Serialize(Stores.Routines.All().Select(r => new { name = r.Name, steps = r.Steps }));

    Task<string> RemoteRunRoutineAsync(string name)
    {
        var r = Stores.Routines.All().FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (r is null) return Task.FromResult("Rutin bulunamadı.");
        return RemoteAskAsync($"'{r.Name}' rutinini şimdi çalıştır. Adımlar: {r.Steps}");
    }

    void OnRemoteScreenToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Prefs.SetBool("remote_screen", RemoteScreenCheck.IsChecked == true);
    }

    void OnRemoteControlToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Prefs.SetBool("remote_control", RemoteControlCheck.IsChecked == true);
    }

    void OnStandbyToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        bool on = StandbyCheck.IsChecked == true;
        Prefs.SetBool("keepawake", on);
        Native.KeepAwake(on);
    }
}
