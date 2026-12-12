using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Aria;

public enum AriaState { Idle, Listening, Thinking, Speaking }

/// <summary>Aria'nın yüzü: duruma göre nefes alan, konuşurken dalgalanan ışık şeritleri.</summary>
public sealed class WaveRibbon : FrameworkElement
{
    static readonly Color[] Colors =
    {
        Color.FromRgb(0x4F, 0xE3, 0xC1), Color.FromRgb(0x6C, 0x8C, 0xFF),
        Color.FromRgb(0xB0, 0x7C, 0xFF), Color.FromRgb(0xFF, 0x8F, 0xB1), Color.FromRgb(0x4F, 0xE3, 0xC1)
    };

    readonly Pen[] _thin = new Pen[Colors.Length];
    readonly Pen[] _glow = new Pen[Colors.Length];
    readonly Stopwatch _sw = Stopwatch.StartNew();
    double _level;

    public AriaState State { get; set; } = AriaState.Idle;
    /// <summary>İleride mikrofon/ses seviyesi buradan beslenecek (0..1).</summary>
    public double ExtraLevel { get; set; }

    public WaveRibbon()
    {
        for (int i = 0; i < Colors.Length; i++)
        {
            var thin = new Pen(new SolidColorBrush(Color.FromArgb(230, Colors[i].R, Colors[i].G, Colors[i].B)), 1.6);
            var glow = new Pen(new SolidColorBrush(Color.FromArgb(38, Colors[i].R, Colors[i].G, Colors[i].B)), 9);
            thin.Freeze(); glow.Freeze();
            _thin[i] = thin; _glow[i] = glow;
        }
        Loaded += (_, _) => CompositionTarget.Rendering += OnFrame;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? s, EventArgs e) => InvalidateVisual();

    double Target(double t) => State switch
    {
        AriaState.Listening => 0.30 + 0.5 * ExtraLevel,
        AriaState.Thinking => 0.20 + 0.08 * Math.Sin(t * 4),
        AriaState.Speaking => 0.50 + 0.22 * Math.Sin(t * 7) * Math.Sin(t * 2.3),
        _ => 0.05 + 0.02 * Math.Sin(t * 1.2)
    };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        double t = _sw.Elapsed.TotalSeconds;
        _level += (Target(t) - _level) * 0.07;
        double amp = h * (0.04 + 0.34 * _level);
        double speed = State == AriaState.Thinking ? 2.2 : 1.0;

        const int n = 140;
        for (int i = 0; i < Colors.Length; i++)
        {
            var pts = new List<Point>(n + 1);
            for (int k = 0; k <= n; k++)
            {
                double u = (double)k / n;
                double env = Math.Pow(Math.Sin(Math.PI * u), 2);
                double y = h / 2 + env * amp *
                    (Math.Sin(u * 6 + t * speed * (0.8 + i * 0.25) + i * 1.3) * 0.6 +
                     Math.Sin(u * 11 - t * speed * (1.1 + i * 0.18) + i) * 0.4);
                pts.Add(new Point(w * u, y));
            }
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pts[0], false, false);
                c.PolyLineTo(pts, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, _glow[i], g);
            dc.DrawGeometry(null, _thin[i], g);
        }
    }
}
