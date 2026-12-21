using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Aria;

public static class Perf
{
    public static bool Low;
    public static bool Hidden;
    public static bool Anim = true;
    public static bool ModeLow;
}

static class Neon
{
    public static readonly Color Blue = Color.FromRgb(138, 61, 255);
    public static readonly Color Cyan = Color.FromRgb(106, 95, 255);
}

/// <summary>CPU halkası.</summary>
public sealed class RingGauge : FrameworkElement
{
    double _v;
    public double Value { get => _v; set { _v = Math.Clamp(value, 0, 100); InvalidateVisual(); } }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Math.Min(ActualWidth, ActualHeight);
        if (s < 10) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = s / 2 - 6;
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(90, 115, 42, 176)), 7), c, r, r);
        if (_v <= 0.5) return;
        var pen = new Pen(new LinearGradientBrush(Neon.Cyan, Neon.Blue, 45), 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (_v >= 99.5) { dc.DrawEllipse(null, pen, c, r, r); return; }
        double a0 = -Math.PI / 2, a1 = a0 + 2 * Math.PI * _v / 100;
        var p0 = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, _v > 50, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>Performans grafiği (son 48 örnek).</summary>
public sealed class Sparkline : FrameworkElement
{
    const int N = 48;
    readonly List<double> _d = new();

    public void Add(double v)
    {
        _d.Add(v);
        if (_d.Count > N) _d.RemoveAt(0);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_d.Count < 2 || ActualWidth < 10) return;
        double w = ActualWidth, h = ActualHeight;
        var pts = new List<Point>();
        for (int i = 0; i < _d.Count; i++)
            pts.Add(new Point(w * (N - _d.Count + i) / (N - 1), h - (h - 6) * _d[i] / 100 - 3));

        var fill = new StreamGeometry();
        using (var c = fill.Open())
        {
            c.BeginFigure(pts[0], true, true);
            c.PolyLineTo(pts, true, false);
            c.LineTo(new Point(pts[^1].X, h), true, false);
            c.LineTo(new Point(pts[0].X, h), true, false);
        }
        fill.Freeze();
        var grad = new LinearGradientBrush(Color.FromArgb(120, 138, 61, 255), Color.FromArgb(0, 138, 61, 255), 90);
        dc.DrawGeometry(grad, null, fill);

        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            c.BeginFigure(pts[0], false, false);
            c.PolyLineTo(pts, true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Neon.Cyan), 2) { LineJoin = PenLineJoin.Round }, line);
    }
}

/// <summary>Alttaki ses çubukları. Aria konuşurken hareket eder.</summary>
public sealed class MiniBars : FrameworkElement
{
    public AriaState State { get; set; }
    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Brush _b = Make();
    double _lvl;

    static Brush Make()
    {
        var b = new LinearGradientBrush(Color.FromRgb(147, 42, 255), Color.FromRgb(121, 111, 255), 0);
        b.Freeze();
        return b;
    }

    public MiniBars()
    {
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    int _f;
    void OnFrame(object? s, EventArgs e)
    {
        if (Perf.Hidden) return;
        if ((Perf.Low || Perf.ModeLow) && (_f++ & 3) != 0) return;
        if (!Perf.Anim && (_f++ & 7) != 0) return;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10) return;
        double t = _sw.Elapsed.TotalSeconds;
        double target = State switch { AriaState.Speaking => 0.9, AriaState.Listening => 0.65, AriaState.Thinking => 0.3, _ => 0.14 };
        _lvl += (target - _lvl) * 0.08;
        int n = (int)(w / 5);
        for (int i = 0; i < n; i++)
        {
            double u = (double)i / n;
            double env = Math.Sin(Math.PI * u);
            double v = Math.Abs(Math.Sin(i * 0.9 + t * 9) * Math.Sin(i * 0.37 - t * 5));
            double bh = Math.Max(2, h * _lvl * env * (0.25 + 0.75 * v));
            dc.DrawRoundedRectangle(_b, null, new Rect(i * 5, (h - bh) / 2, 2.4, bh), 1.2, 1.2);
        }
    }
}

/// <summary>Gezegenin ortasındaki küçük ışık: boştayken hafif nefes alır, konuşurken yanıp söner.</summary>
public sealed class CoreGlow : FrameworkElement
{
    public AriaState State { get; set; }
    readonly Stopwatch _sw = Stopwatch.StartNew();
    double _k;

    public CoreGlow()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    int _f;
    void OnFrame(object? s, EventArgs e)
    {
        if (Perf.Hidden || !IsVisible) return;
        if ((Perf.Low || Perf.ModeLow) && (_f++ & 3) != 0) return;
        if (!Perf.Anim && (_f++ & 7) != 0) return;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double t = _sw.Elapsed.TotalSeconds;
        double target = State switch { AriaState.Speaking => 1.0, AriaState.Listening => 0.85, AriaState.Thinking => 0.7, _ => 0.3 };
        _k += (target - _k) * 0.08;
        double pulse = State switch
        {
            AriaState.Speaking => 0.5 + 0.5 * Math.Sin(t * 9) * Math.Sin(t * 2.7),
            AriaState.Thinking => 0.5 + 0.5 * Math.Sin(t * 4),
            _ => 0.5 + 0.5 * Math.Sin(t * 1.5)
        };
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double R = (ActualWidth / 2) * (0.22 + 0.78 * _k * (0.55 + 0.45 * pulse));
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(210 * _k), 218, 205, 255), 0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(100 * _k), 136, 60, 255), 0.35));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 150, 30, 255), 1));
        dc.DrawEllipse(glow, null, c, R, R);
        double core = 2.0 + 1.6 * _k;
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(130 + 125 * _k), 255, 255, 255)), null, c, core, core);
    }
}


/// <summary>Mavi RGB'li bilgisayar kasası. Fanlar işlemci yüküne göre hızlanır.</summary>
public sealed class PcCaseVisual : FrameworkElement
{
    public double Load { get; set; }
    readonly Stopwatch _sw = Stopwatch.StartNew();
    double _angle, _last, _speed = 1.2;
    int _fc;

    static readonly Color Blue = Color.FromRgb(138, 61, 255);
    static readonly Color Cyan = Color.FromRgb(106, 95, 255);
    static readonly Color Violet = Color.FromRgb(247, 124, 255);

    public PcCaseVisual()
    {
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? s, EventArgs e)
    {
        if (!IsVisible || Perf.Hidden) return;
        if ((Perf.Low || Perf.ModeLow) && (_fc++ & 3) != 0) return;
        if (!Perf.Anim && (_fc++ & 7) != 0) return;
        InvalidateVisual();
    }

    static Color Lerp(Color a, Color b, double t)
        => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Point Pt(double cx, double cy, double r, double a) => new(cx + r * Math.Cos(a), cy + r * Math.Sin(a));

    static void Fan(DrawingContext dc, double cx, double cy, double r, double ang, double t, int idx)
    {
        var c = Lerp(Blue, idx % 2 == 0 ? Cyan : Violet, 0.5 + 0.5 * Math.Sin(t * 1.3 + idx * 0.9));
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(80, c.R, c.G, c.B), 0.55));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        dc.DrawEllipse(glow, null, new Point(cx, cy), r * 1.55, r * 1.55);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 17, 4, 28)), new Pen(new SolidColorBrush(c), 2.2), new Point(cx, cy), r, r);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B)), 1), new Point(cx, cy), r * 0.62, r * 0.62);
        var blade = new SolidColorBrush(Color.FromArgb(165, c.R, c.G, c.B));
        for (int i = 0; i < 7; i++)
        {
            double a = ang + i * 2 * Math.PI / 7;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(Pt(cx, cy, r * 0.18, a), true, true);
                ctx.LineTo(Pt(cx, cy, r * 0.9, a + 0.62), true, false);
                ctx.LineTo(Pt(cx, cy, r * 0.9, a + 0.2), true, false);
            }
            dc.DrawGeometry(blade, null, g);
        }
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(17, 5, 26)), new Pen(new SolidColorBrush(c), 1.4), new Point(cx, cy), r * 0.2, r * 0.2);
    }

    protected override void OnRender(DrawingContext dc)
    {
        const double W = 300, H = 400;
        double sc = Math.Min(ActualWidth / W, ActualHeight / H);
        if (sc <= 0.05) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - W * sc) / 2, (ActualHeight - H * sc) / 2));
        dc.PushTransform(new ScaleTransform(sc, sc));

        double t = _sw.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, t - _last);
        _last = t;
        _speed += ((1.2 + 7 * Load) - _speed) * 0.05;
        _angle += dt * _speed;
        double pulse = 0.5 + 0.5 * Math.Sin(t * 1.6);
        var edge = Lerp(Blue, Cyan, pulse);

        var body = new Rect(20, 10, 260, 380);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(19, 6, 30)), null, body, 16, 16);
        for (int i = 3; i >= 1; i--)
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(22 * i), edge.R, edge.G, edge.B)), 3 + i * 4), body, 16, 16);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(edge), 2), body, 16, 16);

        var glass = new Rect(34, 24, 232, 296);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromArgb(210, 37, 8, 64), Color.FromArgb(210, 15, 3, 24), 90),
            new Pen(new SolidColorBrush(Color.FromArgb(90, 164, 100, 255)), 1), glass, 10, 10);
        var refl = new StreamGeometry();
        using (var c = refl.Open())
        {
            c.BeginFigure(new Point(60, 24), true, true);
            c.LineTo(new Point(125, 24), true, false);
            c.LineTo(new Point(60, 320), true, false);
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)), null, refl);

        Fan(dc, 84, 72, 34, _angle, t, 0);
        Fan(dc, 84, 158, 34, _angle, t, 1);
        Fan(dc, 84, 244, 34, _angle, t, 2);
        Fan(dc, 188, 96, 30, -_angle * 1.1, t, 3);

        var gpu = new Rect(128, 186, 132, 54);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(35, 10, 56)), new Pen(new SolidColorBrush(Color.FromArgb(200, edge.R, edge.G, edge.B)), 1.4), gpu, 8, 8);
        Fan(dc, 162, 214, 18, _angle * 1.3, t, 4);
        Fan(dc, 226, 214, 18, -_angle * 1.3, t, 5);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(120 + 110 * pulse), Cyan.R, Cyan.G, Cyan.B)), null, new Rect(132, 189, 124, 2.5), 1, 1);

        for (int i = 0; i < 4; i++)
        {
            var ram = new LinearGradientBrush(Color.FromArgb(230, Cyan.R, Cyan.G, Cyan.B), Color.FromArgb(120, Blue.R, Blue.G, Blue.B), 90);
            dc.DrawRoundedRectangle(ram, null, new Rect(228 + i * 9, 34, 5, 52), 1.5, 1.5);
        }

        var psu = new Rect(34, 326, 232, 50);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(14, 4, 22)), new Pen(new SolidColorBrush(Color.FromArgb(80, 164, 100, 255)), 1), psu, 8, 8);
        var vent = new Pen(new SolidColorBrush(Color.FromArgb(90, 138, 61, 255)), 1.4);
        for (int i = 0; i < 12; i++) dc.DrawLine(vent, new Point(50 + i * 17, 336), new Point(50 + i * 17, 366));
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(110 + 120 * pulse), edge.R, edge.G, edge.B)), null, new Rect(40, 379, 220, 3), 1.5, 1.5);

        dc.Pop();
        dc.Pop();
    }
}


/// <summary>Arayüzün arkasında yavaşça akan nebula ışıkları, yanıp sönen yıldızlar ve ara sıra kayan yıldız.</summary>
public sealed class StarField : FrameworkElement
{
    const int N = 120;
    readonly double[] _x = new double[N], _y = new double[N], _sz = new double[N], _ph = new double[N], _sp = new double[N];
    readonly Stopwatch _sw = Stopwatch.StartNew();
    static readonly Brush StarBrush = MakeStar();
    int _fc;

    static Brush MakeStar() { var b = new SolidColorBrush(Color.FromRgb(212, 190, 255)); b.Freeze(); return b; }

    public StarField()
    {
        IsHitTestVisible = false;
        var r = new Random(5);
        for (int i = 0; i < N; i++)
        {
            _x[i] = r.NextDouble(); _y[i] = r.NextDouble();
            _sz[i] = 0.7 + r.NextDouble() * 1.7; _ph[i] = r.NextDouble() * 6.28; _sp[i] = 0.004 + r.NextDouble() * 0.012;
        }
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? s, EventArgs e)
    {
        if (!IsVisible || Perf.Hidden) return;
        _fc++;
        if ((Perf.Low || Perf.ModeLow) && (_fc & 7) != 0) return;
        if (!Perf.Anim && (_fc & 15) != 0) return;
        if ((_fc & 1) != 0) return; // ~30 fps yeter
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        double t = _sw.Elapsed.TotalSeconds;

        for (int i = 0; i < 3; i++)
        {
            double cx = w * (0.2 + 0.3 * i + 0.10 * Math.Sin(t * 0.07 + i * 2.1));
            double cy = h * ((i % 2 == 0 ? 0.75 : 0.25) + 0.12 * Math.Cos(t * 0.05 + i));
            double r = Math.Max(w, h) * 0.38;
            var g = new RadialGradientBrush();
            g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(34 + 12 * Math.Sin(t * 0.3 + i)), 142, 40, 255), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 124, 20, 200), 1));
            dc.DrawEllipse(g, null, new Point(cx, cy), r, r);
        }

        for (int i = 0; i < N; i++)
        {
            double x = ((_x[i] + t * _sp[i] * 0.2) % 1.0) * w;
            double y = _y[i] * h;
            double a = 0.3 + 0.7 * (0.5 + 0.5 * Math.Sin(t * 1.4 + _ph[i]));
            dc.PushOpacity(a);
            dc.DrawEllipse(StarBrush, null, new Point(x, y), _sz[i] * 0.8, _sz[i] * 0.8);
            dc.Pop();
        }

        double cycle = t % 9.0;
        if (cycle < 0.9)
        {
            double u = cycle / 0.9;
            double sx = w * (0.15 + 0.5 * ((int)(t / 9.0) % 3) * 0.3) + u * w * 0.35;
            double sy = h * 0.12 + u * h * 0.30;
            var pen = new Pen(new LinearGradientBrush(Color.FromArgb(0, 174, 150, 255), Color.FromArgb(220, 202, 190, 255), 0), 1.6);
            dc.PushOpacity(1 - Math.Abs(u - 0.5) * 1.2);
            dc.DrawLine(pen, new Point(sx - 90, sy - 38), new Point(sx, sy));
            dc.Pop();
        }
    }
}


/// <summary>CPU, GPU ve RAM için son 5 dakikalık çizgi grafiği.</summary>
public sealed class LineChart : FrameworkElement
{
    const int N = 300;
    readonly List<double>[] _s = { new(), new(), new() };
    static readonly Color[] Cols =
    {
        Color.FromRgb(106, 95, 255), Color.FromRgb(138, 61, 255), Color.FromRgb(247, 124, 255)
    };

    public void Add(double cpu, double gpu, double ram)
    {
        Push(0, cpu); Push(1, gpu); Push(2, ram);
        if (IsVisible) InvalidateVisual();
    }

    void Push(int i, double v)
    {
        _s[i].Add(Math.Clamp(v, 0, 100));
        if (_s[i].Count > N) _s[i].RemoveAt(0);
    }

    FormattedText Label(string text, Brush b)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 60) return;
        const double left = 36, bottom = 20, top = 6;
        double pw = w - left - 6, ph = h - bottom - top;
        var dim = new SolidColorBrush(Color.FromRgb(128, 111, 146));
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(40, 188, 120, 255)), 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = top + ph * i / 4;
            dc.DrawLine(grid, new Point(left, y), new Point(left + pw, y));
            var t = Label($"{100 - i * 25}%", dim);
            dc.DrawText(t, new Point(2, y - t.Height / 2));
        }
        for (int i = 0; i <= 5; i++)
        {
            double x = left + pw * i / 5;
            var t = Label(i == 0 ? "5 dk" : $"{5 - i} dk", dim);
            dc.DrawText(t, new Point(x - t.Width / 2, top + ph + 4));
        }
        for (int k = 0; k < 3; k++)
        {
            var d = _s[k];
            if (d.Count < 2) continue;
            var pts = new List<Point>(d.Count);
            for (int i = 0; i < d.Count; i++)
                pts.Add(new Point(left + pw * (N - d.Count + i) / (N - 1), top + ph * (1 - d[i] / 100)));
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pts[0], false, false);
                c.PolyLineTo(pts, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Cols[k]), 2) { LineJoin = PenLineJoin.Round }, g);
        }
    }
}


/// <summary>Karakter avatarı: nefes alma, hafif sallanma, kulaklık ışığı. Konuşurken ağız, göz kırpma için ek kareler kullanılır.</summary>
public sealed class AvatarView : FrameworkElement
{
    public AriaState State { get; set; }
    /// <summary>Ses seviyesi 0..1 (konuşurken ağız ve ışık buna göre hareket eder).</summary>
    public double Level { get; set; }

    readonly Stopwatch _sw = Stopwatch.StartNew();
    readonly Random _rnd = new();
    System.Windows.Media.Imaging.BitmapImage? _base, _blink, _mouthMid, _mouthOpen;
    double _blinkUntil, _nextBlink = 2.5, _smooth;
    int _fc;

    static System.Windows.Media.Imaging.BitmapImage? Load(string name)
    {
        try { return new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/" + name, UriKind.Absolute)); }
        catch { return null; }
    }

    public AvatarView()
    {
        IsHitTestVisible = false;
        _base = Load("avatar.png");
        _blink = Load("avatar_blink.png");
        _mouthMid = Load("avatar_mouth1.png");
        _mouthOpen = Load("avatar_mouth2.png");
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? s, EventArgs e)
    {
        if (!IsVisible || Perf.Hidden) return;
        _fc++;
        if ((Perf.Low || Perf.ModeLow) && (_fc & 3) != 0) return;
        if (!Perf.Anim && (_fc & 7) != 0) return;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_base is null || ActualWidth < 20 || ActualHeight < 20) return;
        double t = _sw.Elapsed.TotalSeconds;
        double iw = _base.PixelWidth, ih = _base.PixelHeight;
        double sc = Math.Min(ActualWidth / iw, ActualHeight / ih);
        double w = iw * sc, h = ih * sc;
        var rect = new Rect((ActualWidth - w) / 2, ActualHeight - h, w, h);

        _smooth += (Level - _smooth) * 0.35;
        double breathe = 1 + 0.012 * Math.Sin(t * 1.3) + 0.01 * _smooth;
        double dx = 3 * Math.Sin(t * 0.7);
        double rot = 0.6 * Math.Sin(t * 0.55);
        var center = new Point(rect.X + w / 2, rect.Y + h);

        dc.PushTransform(new TranslateTransform(dx, 0));
        dc.PushTransform(new RotateTransform(rot, center.X, center.Y));
        dc.PushTransform(new ScaleTransform(breathe, breathe, center.X, center.Y));

        // arkadaki ses halesi
        double aura = 0.18 + 0.5 * _smooth + (State == AriaState.Listening ? 0.18 : 0);
        var glow = new RadialGradientBrush();
        glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Math.Min(1, aura) * 120), 138, 61, 255), 0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 138, 61, 255), 1));
        dc.DrawEllipse(glow, null, new Point(rect.X + w * 0.45, rect.Y + h * 0.5), w * 0.55, h * 0.7);

        // göz kırpma
        if (_blink != null && t > _nextBlink)
        {
            _blinkUntil = t + 0.14;
            _nextBlink = t + 2.5 + _rnd.NextDouble() * 3.5;
        }
        var frame = _base;
        if (_blink != null && t < _blinkUntil) frame = _blink;

        // ağız: konuşurken ses seviyesine göre kare seç
        if ((State == AriaState.Speaking || _smooth > 0.1) && _mouthMid != null)
        {
            if (_smooth > 0.5 && _mouthOpen != null) frame = _mouthOpen;
            else if (_smooth > 0.18) frame = _mouthMid;
        }
        dc.DrawImage(frame, rect);

        // kulaklık amblemi parlaması
        double hl = 0.25 + 0.75 * _smooth;
        var hg = new RadialGradientBrush();
        hg.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(160 * hl), 196, 160, 255), 0));
        hg.GradientStops.Add(new GradientStop(Color.FromArgb(0, 138, 61, 255), 1));
        dc.DrawEllipse(hg, null, new Point(rect.X + w * 0.33, rect.Y + h * 0.27), w * 0.07, w * 0.07);

        dc.Pop();
        dc.Pop();
        dc.Pop();
    }
}
