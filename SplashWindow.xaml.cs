using System;
using System.Linq;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Aria;

/// <summary>Açılış: hologram animasyonu (9 kare) oynar, sonra kararıp ana pencereyi açar.</summary>
public partial class SplashWindow : Window
{
    readonly BitmapImage[] _frames;
    readonly DispatcherTimer _timer;
    int _tick;
    public event Action? Finished;

    public SplashWindow()
    {
        InitializeComponent();
        _frames = Enumerable.Range(0, 9)
            .Select(i => new BitmapImage(new Uri($"pack://application:,,,/Assets/splash{i}.png")))
            .ToArray();
        Anim.Source = _frames[0];
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _timer.Tick += (_, _) =>
        {
            _tick++;
            Anim.Source = _frames[_tick % _frames.Length];
            if (_tick >= 14) { _timer.Stop(); FadeOut(); }
        };
        Loaded += (_, _) => _timer.Start();
    }

    void FadeOut()
    {
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450));
        a.Completed += (_, _) => { Finished?.Invoke(); Close(); };
        Root.BeginAnimation(OpacityProperty, a);
    }
}
