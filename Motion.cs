using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Dot;

// Short compositor animations only. No animation timer or rendering callback at rest.
internal static class Motion
{
    internal static DoubleAnimationUsingKeyFrames Curve(params (int Milliseconds, double Value)[] points)
    {
        var track = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        foreach (var (ms, value) in points)
            track.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)),
                new KeySpline(.22, .75, .32, 1)));
        return track;
    }

    internal static void Scale(ScaleTransform target, DoubleAnimationBase? track)
    {
        target.BeginAnimation(ScaleTransform.ScaleXProperty, track);
        target.BeginAnimation(ScaleTransform.ScaleYProperty, track);
    }
}

public partial class Bubble
{
    void HoverOrb(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released && !IsMouseCaptured)
            PlayOrbMotion(true);
    }

    internal void PlayOrbMotion(bool hover)
    {
        if (!SystemParameters.ClientAreaAnimation || !IsVisible) { StopOrbMotion(); return; }
        // Start from the current frame so a click can interrupt a hover smoothly.
        Motion.Scale(Zoom, hover
            ? Motion.Curve((0, Zoom.ScaleX), (210, 1.10), (670, 1))
            : Motion.Curve((0, Zoom.ScaleX), (72, .91), (245, 1.09), (520, 1)));
        Tilt.BeginAnimation(RotateTransform.AngleProperty,
            Motion.Curve((0, Tilt.Angle), (195, hover ? -6 : 11), (590, 0)));
        Glow.BeginAnimation(OpacityProperty, Motion.Curve((0, Glow.Opacity), (165, hover ? .64 : .94), (710, 0)));
        Sheen.BeginAnimation(OpacityProperty, Motion.Curve((0, 0), (155, hover ? .48 : .72), (460, 0)));
        Sweep.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-.92, .92, TimeSpan.FromMilliseconds(480))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        if (!hover)
        {
            Motion.Scale(RippleZoom, Motion.Curve((0, .7), (470, 1)));
            Ripple.BeginAnimation(OpacityProperty, Motion.Curve((0, 0), (120, .88), (470, 0)));
        }
    }

    void StopOrbMotion()
    {
        Motion.Scale(Zoom, null);
        Motion.Scale(RippleZoom, null);
        Tilt.BeginAnimation(RotateTransform.AngleProperty, null);
        Sweep.BeginAnimation(TranslateTransform.XProperty, null);
        Glow.BeginAnimation(OpacityProperty, null);
        Sheen.BeginAnimation(OpacityProperty, null);
        Ripple.BeginAnimation(OpacityProperty, null);
    }
}

public partial class PanelWindow
{
    internal void AnimateOpen(Point origin)
    {
        StopOpeningMotion();
        if (!SystemParameters.ClientAreaAnimation) return;
        Surface.RenderTransformOrigin = origin;
        Motion.Scale(OpenZoom, Motion.Curve((0, .84), (295, 1)));
        Surface.BeginAnimation(OpacityProperty, Motion.Curve((0, 0), (170, 1)));
        if (Welcome.Visibility == Visibility.Visible && ChatView.Visibility == Visibility.Visible)
            Motion.Scale(WelcomeZoom, Motion.Curve((0, .77), (65, .77), (310, 1.055), (545, 1)));
    }

    internal void StopOpeningMotion()
    {
        Motion.Scale(OpenZoom, null);
        Motion.Scale(WelcomeZoom, null);
        Surface.BeginAnimation(OpacityProperty, null);
    }
}
