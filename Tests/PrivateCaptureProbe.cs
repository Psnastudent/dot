using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows;
using Color = System.Drawing.Color;

namespace Dot;

// Opt-in Windows desktop check. Sample just one pixel at the center of the
// two small test-owned squares. Never print or store any screen pixels.
internal static class PrivateCaptureProbe
{
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern nint WindowFromPoint(System.Drawing.Point point);

    static Window Marker(byte r, byte g, byte b) => new()
    {
        Width = 28, Height = 28, Left = 16, Top = 16,
        WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true,
        ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r,g,b))
    };

    static Color Sample(Window front)
    {
        front.UpdateLayout();
        front.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(() => {}));
        DwmFlush();
        var center = front.PointToScreen(new System.Windows.Point(14,14));
        var pixel = new System.Drawing.Point((int)center.X, (int)center.Y);
        if (WindowFromPoint(pixel) != new WindowInteropHelper(front).Handle)
            throw new InvalidOperationException("Test pixel was obscured. Did not sample.");
        using var bmp = new Bitmap(1,1);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(pixel, System.Drawing.Point.Empty, bmp.Size, CopyPixelOperation.SourceCopy);
        return bmp.GetPixel(0,0);
    }

    public static void Run()
    {
        var background = Marker(36,190,92);
        var control = Marker(207,50,167);
        var excluded = Marker(207,50,167);
        WindowPrivacy.Protect(excluded);
        try
        {
            background.Show();
            var back = Sample(background);
            if (back.G <= back.R) throw new Exception("Test background wasn't visible to Windows capture.");
            control.Show();
            if (Sample(control).R < back.R + 50) throw new Exception("Unprotected test marker wasn't visible.");
            control.Close();
            excluded.Show();
            if (Sample(excluded).ToArgb() != back.ToArgb()) throw new Exception("Capture did not return the background pixel.");
            Console.WriteLine("PASS Windows desktop capture sees the background through an excluded layered window");
        }
        finally
        {
            excluded.Close();
            if (control.IsVisible) control.Close();
            background.Close();
        }
    }
}
