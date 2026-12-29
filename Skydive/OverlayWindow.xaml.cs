using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace Dot.Skydive;

/// <summary>Click-through screen annotation ring, circle, arrow, and numbered badges overlay.</summary>
public partial class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;

    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromMilliseconds(950) };
    private bool closed;

    public OverlayWindow()
    {
        InitializeComponent();
        WindowPrivacy.Protect(this);
        SourceInitialized += (_, _) => MakeClickThrough();
        Closed += (_, _) => closed = true;
        Closing += (_, e) => { if (!allowClose) { e.Cancel = true; Hide(); } };
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            ClearVisuals();
            Hide();
        };
    }

    private bool allowClose;
    internal void AllowClose() => allowClose = true;

    internal static (double X, double Y, double Width, double Height) MapTargetToCanvas(
        Rectangle targetPhysical, Rectangle monitorPhysical, double dpiScaleX, double dpiScaleY)
    {
        double sx = dpiScaleX > 0 ? dpiScaleX : 1.0;
        double sy = dpiScaleY > 0 ? dpiScaleY : 1.0;
        double x = (targetPhysical.X - monitorPhysical.X) / sx;
        double y = (targetPhysical.Y - monitorPhysical.Y) / sy;
        double w = Math.Max(18, targetPhysical.Width / sx);
        double h = Math.Max(18, targetPhysical.Height / sy);
        return (x, y, w, h);
    }

    private (Rectangle MonitorPx, DpiScale Dpi) PrepareForMonitorAt(int centerX, int centerY, Rectangle fallbackBounds)
    {
        Rectangle monitorPx;
        try { monitorPx = Dot.Capture.ScreenPicker.MonitorBoundsForPoint(centerX, centerY); }
        catch { monitorPx = fallbackBounds; }

        Show();
        MakeClickThrough();
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && monitorPx.Width > 0 && monitorPx.Height > 0)
            Dot.Capture.ScreenPicker.PositionOverlayNoActivate(hwnd, monitorPx);

        return (monitorPx, VisualTreeHelper.GetDpi(this));
    }

    internal void ShowTarget(Rectangle screenBounds, string label, int durationMs = 950)
    {
        if (closed || screenBounds.Width <= 0 || screenBounds.Height <= 0) return;
        ClearVisuals();

        var (monitorPx, dpi) = PrepareForMonitorAt(
            screenBounds.X + screenBounds.Width / 2,
            screenBounds.Y + screenBounds.Height / 2,
            screenBounds);

        var (x, y, w, h) = MapTargetToCanvas(screenBounds, monitorPx, dpi.DpiScaleX, dpi.DpiScaleY);
        Canvas.SetLeft(Ring, x - 3);
        Canvas.SetTop(Ring, y - 3);
        Ring.Width = w + 6;
        Ring.Height = h + 6;
        Ring.Visibility = Visibility.Visible;

        ShowTagLabel(x, y, h, label);
        ScheduleAutoHide(durationMs);
    }

    internal void ShowCircle(Rectangle screenBounds, string label, int durationMs = 3800)
    {
        if (closed || screenBounds.Width <= 0 || screenBounds.Height <= 0) return;
        ClearVisuals();

        var (monitorPx, dpi) = PrepareForMonitorAt(
            screenBounds.X + screenBounds.Width / 2,
            screenBounds.Y + screenBounds.Height / 2,
            screenBounds);

        var (x, y, w, h) = MapTargetToCanvas(screenBounds, monitorPx, dpi.DpiScaleX, dpi.DpiScaleY);
        double pad = 8;
        Canvas.SetLeft(CircleRing, x - pad);
        Canvas.SetTop(CircleRing, y - pad);
        CircleRing.Width = w + pad * 2;
        CircleRing.Height = h + pad * 2;
        CircleRing.Visibility = Visibility.Visible;

        ShowTagLabel(x, y - pad, h + pad * 2, label);
        ScheduleAutoHide(durationMs);
    }

    internal void ShowArrowTo(Rectangle screenBounds, string label, int durationMs = 3800)
    {
        if (closed || screenBounds.Width <= 0 || screenBounds.Height <= 0) return;
        ClearVisuals();

        var (monitorPx, dpi) = PrepareForMonitorAt(
            screenBounds.X + screenBounds.Width / 2,
            screenBounds.Y + screenBounds.Height / 2,
            screenBounds);

        var (x, y, w, h) = MapTargetToCanvas(screenBounds, monitorPx, dpi.DpiScaleX, dpi.DpiScaleY);
        Canvas.SetLeft(Ring, x - 3);
        Canvas.SetTop(Ring, y - 3);
        Ring.Width = w + 6;
        Ring.Height = h + 6;
        Ring.Visibility = Visibility.Visible;

        double tipX = x + w / 2;
        double tipY = y - 6;
        double startX = Math.Max(16, tipX - 52);
        double startY = Math.Max(16, tipY - 58);
        if (y < 76)
        {
            tipY = y + h + 6;
            startY = tipY + 58;
        }

        var brush = TryFindResource("Primary") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.MediumPurple;
        var shaft = new Line
        {
            X1 = startX, Y1 = startY, X2 = tipX, Y2 = tipY,
            Stroke = brush, StrokeThickness = 3.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        AnnotationLayer.Children.Add(shaft);

        double angle = Math.Atan2(tipY - startY, tipX - startX);
        const double headLen = 13;
        const double headSpread = 0.48;
        var p1 = new System.Windows.Point(tipX - headLen * Math.Cos(angle - headSpread), tipY - headLen * Math.Sin(angle - headSpread));
        var p2 = new System.Windows.Point(tipX - headLen * Math.Cos(angle + headSpread), tipY - headLen * Math.Sin(angle + headSpread));
        var head = new Polygon
        {
            Points = [new System.Windows.Point(tipX, tipY), p1, p2],
            Fill = brush
        };
        AnnotationLayer.Children.Add(head);

        ShowTagLabel(startX, startY - 8, 12, label);
        ScheduleAutoHide(durationMs);
    }

    internal void ShowNumberedTargets(IReadOnlyList<(Rectangle Bounds, string Label)> targets, int durationMs = 6000)
    {
        if (closed || targets.Count == 0) return;
        ClearVisuals();

        var first = targets[0].Bounds;
        var (monitorPx, dpi) = PrepareForMonitorAt(first.X + first.Width / 2, first.Y + first.Height / 2, first);
        var bg = TryFindResource("Primary") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.MediumPurple;
        var fg = TryFindResource("OnPrimary") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;

        for (int i = 0; i < targets.Count; i++)
        {
            var (b, _) = targets[i];
            if (b.Width <= 0 || b.Height <= 0 || !monitorPx.IntersectsWith(b)) continue;
            var (x, y, w, h) = MapTargetToCanvas(b, monitorPx, dpi.DpiScaleX, dpi.DpiScaleY);

            var outline = new Border
            {
                Width = w + 4, Height = h + 4,
                BorderBrush = bg, BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(5)
            };
            Canvas.SetLeft(outline, x - 2);
            Canvas.SetTop(outline, y - 2);
            AnnotationLayer.Children.Add(outline);

            var badge = new Border
            {
                Background = bg,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1, 6, 1),
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    Foreground = fg,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold
                }
            };
            Canvas.SetLeft(badge, Math.Max(2, x - 4));
            Canvas.SetTop(badge, Math.Max(2, y - 16));
            AnnotationLayer.Children.Add(badge);
        }

        ScheduleAutoHide(durationMs);
    }

    private void ShowTagLabel(double x, double y, double h, string? label)
    {
        if (!string.IsNullOrWhiteSpace(label))
        {
            TagText.Text = label.Length > 36 ? label[..36] + "…" : label;
            Canvas.SetLeft(TagBox, Math.Max(4, x));
            Canvas.SetTop(TagBox, y >= 32 ? y - 28 : Math.Max(4, y + h + 6));
            TagBox.Visibility = Visibility.Visible;
        }
        else
        {
            TagBox.Visibility = Visibility.Collapsed;
        }
    }

    private void ScheduleAutoHide(int durationMs)
    {
        hideTimer.Stop();
        hideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 400, 10_000));
        hideTimer.Start();
    }

    private void ClearVisuals()
    {
        Ring.Visibility = Visibility.Collapsed;
        CircleRing.Visibility = Visibility.Collapsed;
        TagBox.Visibility = Visibility.Collapsed;
        AnnotationLayer.Children.Clear();
    }

    internal void ClearHighlight()
    {
        if (closed) return;
        hideTimer.Stop();
        ClearVisuals();
        Hide();
    }

    private void MakeClickThrough()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        int ex = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, ex | WsExTransparent | WsExToolWindow | WsExNoActivate);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint hwnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint hwnd, int index, int value);
}
