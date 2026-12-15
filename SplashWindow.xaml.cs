using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Aria;

/// <summary>Açılış: 1080p 60 fps tanıtım videosu oynar, altında ilerleme çubuğu gösterir.</summary>
public partial class SplashWindow : Window
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    bool _finished;
    public event Action? Finished;

    public SplashWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateProgress();
        Loaded += (_, _) => StartVideo();
        // Video hiç başlamazsa takılı kalmasın
        var guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        guard.Tick += (_, _) => { guard.Stop(); FadeOut(); };
        guard.Start();
    }

    void StartVideo()
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "aria-splash-v1.mp4");
            if (!File.Exists(path) || new FileInfo(path).Length < 1000)
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/splash.mp4"));
                using var src = res.Stream;
                using var dst = File.Create(path);
                src.CopyTo(dst);
            }
            Video.Source = new Uri(path);
            Video.Play();
            _timer.Start();
        }
        catch { FadeOut(); }
    }

    void OnMediaOpened(object sender, RoutedEventArgs e) { }
    void OnMediaEnded(object sender, RoutedEventArgs e) { SetProgress(1); FadeOut(); }
    void OnMediaFailed(object sender, ExceptionRoutedEventArgs e) => FadeOut();

    void UpdateProgress()
    {
        if (!Video.NaturalDuration.HasTimeSpan) return;
        SetProgress(Video.Position.TotalSeconds / Video.NaturalDuration.TimeSpan.TotalSeconds);
    }

    void SetProgress(double f)
    {
        f = Math.Clamp(f, 0, 1);
        double full = Math.Max(0, ActualWidth - 180 - 60);
        Bar.Width = full * f;
        Pct.Text = $"%{f * 100:0}";
    }

    void FadeOut()
    {
        if (_finished) return;
        _finished = true;
        _timer.Stop();
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450));
        a.Completed += (_, _) => { try { Video.Stop(); } catch { } Finished?.Invoke(); Close(); };
        Root.BeginAnimation(OpacityProperty, a);
    }
}
