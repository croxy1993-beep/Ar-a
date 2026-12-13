using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Aria;

public static class Perf
{
    public static bool Low;
    public static bool Hidden;
}

static class Neon
{
    public static readonly Color Blue = Color.FromRgb(0x3D, 0x8B, 0xFF);
    public static readonly Color Cyan = Color.FromRgb(0x5F, 0xD4, 0xFF);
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
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(90, 0x2A, 0x4C, 0xB0)), 7), c, r, r);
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
        var grad = new LinearGradientBrush(Color.FromArgb(120, 0x3D, 0x8B, 0xFF), Color.FromArgb(0, 0x3D, 0x8B, 0xFF), 90);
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
        var b = new LinearGradientBrush(Color.FromRgb(0x2A, 0x6B, 0xFF), Color.FromRgb(0x6F, 0xD8, 0xFF), 0);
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
        if (Perf.Low && (_f++ & 3) != 0) return;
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
        if (Perf.Hidden) return;
        if (Perf.Low && (_f++ & 3) != 0) return;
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
        glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(210 * _k), 205, 232, 255), 0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(100 * _k), 60, 140, 255), 0.35));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 30, 90, 255), 1));
        dc.DrawEllipse(glow, null, c, R, R);
        double core = 2.0 + 1.6 * _k;
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(130 + 125 * _k), 255, 255, 255)), null, c, core, core);
    }
}
