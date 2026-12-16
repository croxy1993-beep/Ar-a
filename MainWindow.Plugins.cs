using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Aria;

public sealed class AppEntry
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
}

/// <summary>Eklentiler: Aria'ya bağlanan uygulamalar (Marx gibi). Oyun algılanınca otomatik başlar, bitince kapanır.</summary>
public partial class MainWindow
{
    readonly Dictionary<string, Process> _pluginProcs = new();
    List<AppEntry>? _allApps;

    void RefreshPlugins() => PluginList.ItemsSource = Stores.Plugins.All();

    async void OnPluginPick(object sender, RoutedEventArgs e)
    {
        if (AppPicker.Visibility == Visibility.Visible)
        {
            AppPicker.Visibility = Visibility.Collapsed;
            PickerCol.Width = new GridLength(0);
            return;
        }
        AppPicker.Visibility = Visibility.Visible;
        PickerCol.Width = new GridLength(330);
        if (_allApps is null)
        {
            ReplyText.Text = "Uygulama listesi alınıyor…";
            var apps = await ToolRunner.InstalledAppsAsync();
            _allApps = apps.Select(a => new AppEntry { Name = a.name, Id = a.id }).OrderBy(a => a.Name).ToList();
        }
        FilterApps();
    }

    void OnAppSearch(object sender, TextChangedEventArgs e) => FilterApps();

    void FilterApps()
    {
        if (_allApps is null) return;
        var q = AppSearch.Text.Trim().ToLowerInvariant();
        AppPickList.ItemsSource = _allApps.Where(a => q.Length == 0 || a.Name.ToLowerInvariant().Contains(q)).Take(300).ToList();
    }

    void OnAppPickAdd(object sender, RoutedEventArgs e)
    {
        if (AppPickList.SelectedItem is not AppEntry a) return;
        AddPlugin(a.Name, a.Id, true);
        AppPicker.Visibility = Visibility.Collapsed;
        PickerCol.Width = new GridLength(0);
    }

    void OnPluginBrowse(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programlar (*.exe;*.lnk)|*.exe;*.lnk|Tüm dosyalar|*.*" };
        if (dlg.ShowDialog() == true) AddPlugin(Path.GetFileNameWithoutExtension(dlg.FileName), dlg.FileName, false);
    }

    void OnPluginMarx(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Marx uygulamasını seç", Filter = "Programlar (*.exe;*.lnk)|*.exe;*.lnk|Tüm dosyalar|*.*" };
        if (dlg.ShowDialog() == true) AddPlugin("Marx", dlg.FileName, false, auto: true, closeOnEnd: true, aliases: "marks, maks, maxi, marx, marcs, mars");
    }

    void AddPlugin(string name, string path, bool isAppId, bool auto = false, bool closeOnEnd = false, string aliases = "")
    {
        Stores.Plugins.RemoveAll(p => p.Name == name);
        Stores.Plugins.Add(new PluginItem { Id = Stores.NewId(), Name = name, Path = path, IsAppId = isAppId, AutoStart = auto, CloseOnEnd = closeOnEnd, Aliases = aliases }, 50);
        RefreshPlugins();
        ActionLog.Add("Eklenti eklendi: " + name);
    }

    void OnPluginFlag(object sender, RoutedEventArgs e) => Stores.Plugins.Mutate(_ => { });

    PluginItem? PluginOf(object sender)
        => sender is FrameworkElement fe && fe.Tag is string id ? Stores.Plugins.All().FirstOrDefault(p => p.Id == id) : null;

    void OnPluginStart(object sender, RoutedEventArgs e) { var p = PluginOf(sender); if (p != null) ReplyText.Text = StartPlugin(p); }
    void OnPluginStop(object sender, RoutedEventArgs e) { var p = PluginOf(sender); if (p != null) ReplyText.Text = StopPlugin(p); }

    void OnPluginRemove(object sender, RoutedEventArgs e)
    {
        var p = PluginOf(sender);
        if (p is null) return;
        StopPlugin(p);
        Stores.Plugins.RemoveAll(x => x.Id == p.Id);
        RefreshPlugins();
    }

    string StartPlugin(PluginItem p)
    {
        try
        {
            if (_pluginProcs.TryGetValue(p.Id, out var running) && !running.HasExited) return p.Name + " zaten çalışıyor.";
            if (p.IsAppId)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + p.Path) { UseShellExecute = true });
                ActionLog.Add("Eklenti başlatıldı: " + p.Name);
                return p.Name + " açıldı.";
            }
            var psi = new ProcessStartInfo(p.Path)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized,
                WorkingDirectory = Path.GetDirectoryName(p.Path) ?? ""
            };
            if (p.Args.Length > 0) psi.Arguments = p.Args;
            var proc = Process.Start(psi);
            if (proc != null) _pluginProcs[p.Id] = proc;
            ActionLog.Add("Eklenti başlatıldı: " + p.Name);
            return p.Name + " başlatıldı.";
        }
        catch (Exception ex) { return p.Name + " başlatılamadı: " + ex.Message; }
    }

    string StopPlugin(PluginItem p)
    {
        if (!_pluginProcs.TryGetValue(p.Id, out var proc))
            return p.IsAppId ? p.Name + " Store uygulaması, elle kapatman gerekir." : p.Name + " Aria tarafından başlatılmamış.";
        try
        {
            if (!proc.HasExited)
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(2500)) proc.Kill();
            }
            _pluginProcs.Remove(p.Id);
            ActionLog.Add("Eklenti kapatıldı: " + p.Name);
            return p.Name + " kapatıldı.";
        }
        catch (Exception ex) { return "Kapatılamadı: " + ex.Message + " (yönetici olarak çalışıyor olabilir)"; }
    }

    string PluginControl(string name, bool start)
    {
        var p = Stores.Plugins.All().FirstOrDefault(x => x.Matches(name));
        if (p is null) return $"'{name}' adında bir eklenti yok. Eklentiler sayfasından ekleyebilirsin.";
        return start ? StartPlugin(p) : StopPlugin(p);
    }

    /// <summary>Oyun algılanınca eklentileri başlatır, oyun bitince kapatır.</summary>
    string? _prevPower;

    static string RunPowercfg(string args)
    {
        var psi = new ProcessStartInfo("powercfg", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit(4000);
        return o;
    }

    void SetGamePower(bool on)
    {
        if (!Prefs.GetBool("gamepower", false)) return;
        try
        {
            if (on)
            {
                var m = Regex.Match(RunPowercfg("/getactivescheme"), @"[0-9a-fA-F\-]{36}");
                if (m.Success && _prevPower is null) _prevPower = m.Value;
                RunPowercfg("/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                ActionLog.Add("Güç planı: Yüksek Performans");
            }
            else if (_prevPower != null)
            {
                RunPowercfg("/setactive " + _prevPower);
                _prevPower = null;
                ActionLog.Add("Güç planı eski haline döndü");
            }
        }
        catch { }
    }

    void OnPowerPlanToggle(object sender, RoutedEventArgs e)
    {
        if (_loadingVoices) return;
        Prefs.SetBool("gamepower", PowerPlanCheck.IsChecked == true);
    }

    void OnGameChanged(bool started)
    {
        _ = Task.Run(() => SetGamePower(started));
        var started_names = new List<string>();
        foreach (var p in Stores.Plugins.All())
        {
            if (started && p.AutoStart) { StartPlugin(p); started_names.Add(p.Name); }
            else if (!started && p.CloseOnEnd && _pluginProcs.ContainsKey(p.Id)) StopPlugin(p);
        }
        if (started && started_names.Count > 0)
            _ = NotifyAsync("Oyun algılandı, arka planda başlattım: " + string.Join(", ", started_names), false);
    }
}
