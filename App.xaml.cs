using System;
using System.IO;
using System.Windows;

namespace Aria;

public partial class App : Application
{
    public static MainWindow? MainWin;

    static void Log(string text)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aria");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTime.Now}] {text}\n\n");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ev) =>
        {
            Log(ev.Exception.ToString());
            MessageBox.Show(ev.Exception.Message, "Aria hata verdi");
            ev.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log(ev.ExceptionObject.ToString() ?? "bilinmeyen hata");
        try
        {
            // Windows ile başlayınca (--tray) pencere açılmadan sistem tepsisinde çalışır.
            if (Array.IndexOf(e.Args, "--tray") >= 0)
            {
                MainWin = new MainWindow();
                return;
            }
            var splash = new SplashWindow();
            splash.Finished += () =>
            {
                var w = new MainWindow();
                MainWin = w;
                w.Show();
                w.Activate();
            };
            splash.Show();
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            MessageBox.Show(ex.Message, "Aria açılamadı");
            Shutdown();
        }
    }
}
