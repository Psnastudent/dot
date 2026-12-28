using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Dot.Skydive;

// One drawing surface. No layout invalidation and no animation clock while idle or hidden.
public sealed class VoicePulse : FrameworkElement
{
    private readonly DispatcherTimer clock;
    private double phase, energy, target;
    private SkydiveState state;
    private bool muted;

    // Theme changes must also redraw a stationary or muted waveform.
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(SolidColorBrush), typeof(VoicePulse),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public SolidColorBrush Ink
    {
        get => (SolidColorBrush)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    public VoicePulse()
    {
        clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        clock.Tick += (_, _) =>
        {
            phase += state == SkydiveState.Thinking ? .125 : .22;
            energy += (target - energy) * .36;
            InvalidateVisual();
        };
        IsVisibleChanged += (_, _) => RefreshClock();
        Unloaded += (_, _) => clock.Stop();
    }

    internal void SetState(SkydiveState active, bool off = false)
    {
        state = active;
        muted = off;
        target = energy = 0;
        RefreshClock();
    }

    internal void SetLevel(int value) => target = Math.Clamp(value / 100d, 0, 1);

    private void RefreshClock()
    {
        clock.IsEnabled = IsVisible && !muted && SystemParameters.ClientAreaAnimation &&
            state is SkydiveState.Listening or SkydiveState.Speaking or SkydiveState.Thinking or SkydiveState.Transcribing or SkydiveState.Acting;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        var ink = Ink.Color;
        bool lightSurface = ink.G < 128;
        var blue = lightSurface ? Color.FromRgb(51, 91, 219) : Color.FromRgb(104, 154, 255);
        var purple = lightSurface ? Color.FromRgb(116, 70, 205) : Color.FromRgb(177, 137, 255);
        Color tone = muted ? Colors.SlateGray : state switch
        {
            SkydiveState.Confirming => lightSurface ? Colors.DarkGoldenrod : Colors.Orange,
            SkydiveState.Speaking => purple,
            SkydiveState.Thinking or SkydiveState.Transcribing => lightSurface ? Colors.RoyalBlue : Colors.LightSteelBlue,
            SkydiveState.Acting => lightSurface ? Colors.SeaGreen : Colors.SpringGreen,
            _ => lightSurface ? Color.FromRgb(0, 133, 181) : Color.FromRgb(81, 235, 255)
        };
        Point center = new(w / 2, h / 2);
        var glow = new RadialGradientBrush(Color.FromArgb((byte)(lightSurface ? 35 : 60), tone.R, tone.G, tone.B),
            Color.FromArgb(0, tone.R, tone.G, tone.B));
        dc.DrawEllipse(glow, null, center, w * .48, h * .6);
        var color = new LinearGradientBrush();
        color.GradientStops.Add(new(Color.FromArgb(0, blue.R, blue.G, blue.B), 0));
        color.GradientStops.Add(new(blue, .21));
        color.GradientStops.Add(new(tone, .45));
        color.GradientStops.Add(new(lightSurface ? blue : ink, .55));
        color.GradientStops.Add(new(purple, .74));
        color.GradientStops.Add(new(Color.FromArgb(0, purple.R, purple.G, purple.B), 1));
        color.Freeze();
        for (int j = 0; j < 11; j++)
        {
            var wave = new StreamGeometry();
            using (var ctx = wave.Open())
            {
                ctx.BeginFigure(new(0, center.Y), false, false);
                for (int i = 1; i <= 112; i++)
                {
                    double x = i / 112d, t = (x - .5) * 2;
                    double y = Math.Sin(t * 10 + phase + .23 * j) * Math.Exp(-5.1 * t * t);
                    y += .26 * Math.Cos(t * 18 - phase + j * .42) * Math.Exp(-2 * t * t);
                    double amp = muted ? .04 : .21 + .16 * energy + .034 * Math.Sin(j * .5 + phase);
                    ctx.LineTo(new(x * w, center.Y + h * amp * y), true, true);
                }
            }
            wave.Freeze();
            dc.PushOpacity(j is 0 or 10 ? .95 : .35);
            dc.DrawGeometry(null, new Pen(color, j is 0 or 10 ? 1.6 : .85), wave);
            dc.Pop();
        }
    }
}
