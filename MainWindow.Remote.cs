using System;
using System.Diagnostics;
using System.IO;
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
            Status = () => { var (p, _, _) = SystemStats.Ram(); return $"Bellek %{p} dolu." + (_gameMode ? " Oyun modu açık." : ""); }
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
}
