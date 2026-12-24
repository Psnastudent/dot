using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Drawing = System.Drawing;

namespace Dot.Capture;

internal sealed class RegionOverlay : Window
{
    private readonly TaskCompletionSource<Drawing.Rectangle?> done =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<Drawing.Rectangle?> Selection => done.Task;
    internal Drawing.Rectangle Desktop { get; }
    private readonly Canvas layer = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly RectangleGeometry shade = new();
    private readonly RectangleGeometry cutout = new();
    private readonly Border frame = new()
    {
        BorderBrush = new SolidColorBrush(Color.FromRgb(99, 219, 255)),
        BorderThickness = new Thickness(2),
        Child = new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(1) },
        Visibility = Visibility.Hidden
    };
    private Drawing.Point? start;

    internal RegionOverlay(Drawing.Rectangle[] monitors)
    {
        Desktop = monitors.Aggregate(Drawing.Rectangle.Union);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = 0;
        Width = Height = 1; // SetWindowPos sets the final bounds in physical pixels.
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        WindowPrivacy.Protect(this);
        Topmost = true;
        Cursor = Cursors.Cross;
        Content = layer;
        layer.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { shade, cutout } },
            Fill = new SolidColorBrush(Color.FromArgb(95, 9, 18, 40))
        });
        layer.Children.Add(frame);
        var hints = monitors.Select(_ => Instruction()).ToArray();
        foreach (var hint in hints) layer.Children.Add(hint);

        layer.SizeChanged += (_, _) =>
        {
            shade.Rect = new Rect(layer.RenderSize);
            for (int i = 0; i < monitors.Length; i++)
            {
                Rect bounds = OnCanvas(monitors[i]);
                Canvas.SetLeft(hints[i], bounds.Left + (bounds.Width - hints[i].Width) / 2);
                Canvas.SetTop(hints[i], bounds.Top + 30);
            }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(); };
        MouseRightButtonDown += (_, _) => Cancel();
        Closed += (_, _) => Cancel();
        Deactivated += (_, _) => Cancel();
        LostMouseCapture += (_, _) => { if (start.HasValue) Cancel(); };
        MouseLeftButtonDown += (_, _) =>
        {
            if (!GetPhysicalCursorPos(out var point) || !CaptureMouse()) { Cancel(); return; }
            start = point;
            foreach (var hint in hints) hint.Visibility = Visibility.Hidden;
        };
        MouseMove += (_, _) =>
        {
            if (start is not { } anchor || !GetPhysicalCursorPos(out var point)) return;
            Rect area = OnCanvas(ScreenPicker.Region(Desktop, anchor, point));
            cutout.Rect = area;
            frame.Visibility = Visibility.Visible;
            Canvas.SetLeft(frame, area.Left - 3);
            Canvas.SetTop(frame, area.Top - 3);
            frame.Width = area.Width + 6;
            frame.Height = area.Height + 6;
        };
        MouseLeftButtonUp += (_, _) =>
        {
            if (start is not { } anchor) return;
            start = null;
            ReleaseMouseCapture();
            if (!GetPhysicalCursorPos(out var point)) { Cancel(); return; }
            var area = ScreenPicker.Region(Desktop, anchor, point);
            if (area.Width >= 8 && area.Height >= 8) done.TrySetResult(area);
            else
            {
                cutout.Rect = Rect.Empty;
                frame.Visibility = Visibility.Hidden;
                foreach (var hint in hints) hint.Visibility = Visibility.Visible;
            }
        };
    }

    private void Cancel() => done.TrySetResult(null);

    private Rect OnCanvas(Drawing.Rectangle area)
    {
        double sx = layer.ActualWidth / Desktop.Width;
        double sy = layer.ActualHeight / Desktop.Height;
        return new Rect((area.Left - Desktop.Left) * sx, (area.Top - Desktop.Top) * sy,
            area.Width * sx, area.Height * sy);
    }

    private static Border Instruction() => new()
    {
        Width = 322, Height = 46,
        Background = new SolidColorBrush(Color.FromRgb(24, 29, 49)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(100, 180, 228, 255)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(23),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Drag to share a region", Foreground = Brushes.White,
                    FontSize = 14, FontWeight = FontWeights.SemiBold },
                new TextBlock { Text = "Esc to cancel", Foreground = Brushes.PaleTurquoise,
                    FontSize = 14, Margin = new Thickness(22, 0, 0, 0) }
            }
        }
    };

    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out Drawing.Point point);
}
