using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Dot.Skydive;

/// <summary>Click-through screen annotation ring showing where Skydive is about to act.</summary>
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
            Ring.Visibility = Visibility.Collapsed;
            TagBox.Visibility = Visibility.Collapsed;
            Hide();
        };
    }

    private bool allowClose;
    internal void AllowClose() => allowClose = true;

    internal void ShowTarget(Rectangle screenBounds, string label)
    {
        if (closed || screenBounds.Width <= 0 || screenBounds.Height <= 0) return;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Show();
        MakeClickThrough();

        var dpi = VisualTreeHelper.GetDpi(this);
        double x = (screenBounds.X - Left * dpi.DpiScaleX) / dpi.DpiScaleX;
        double y = (screenBounds.Y - Top * dpi.DpiScaleY) / dpi.DpiScaleY;
        double w = Math.Max(18, screenBounds.Width / dpi.DpiScaleX);
        double h = Math.Max(18, screenBounds.Height / dpi.DpiScaleY);

        Canvas.SetLeft(Ring, x - 3);
        Canvas.SetTop(Ring, y - 3);
        Ring.Width = w + 6;
        Ring.Height = h + 6;
        Ring.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(label))
        {
            TagText.Text = label.Length > 36 ? label[..36] + "…" : label;
            Canvas.SetLeft(TagBox, Math.Max(4, x));
            Canvas.SetTop(TagBox, Math.Max(4, y - 28));
            TagBox.Visibility = Visibility.Visible;
        }
        else
        {
            TagBox.Visibility = Visibility.Collapsed;
        }

        hideTimer.Stop();
        hideTimer.Start();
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
