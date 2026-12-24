using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Dot.Capture;

public static class ScreenChecks
{
    // Synthetic images and coordinates only. These checks never open a picker or access a screen.
    public static void Run()
    {
        var desktop = new Rectangle(-1920, -320, 4480, 1760);
        var left = new Point(-1400, -100);
        var right = new Point(99, 199);
        var area = new Rectangle(-1400, -100, 1500, 300);
        Verify(ScreenPicker.Region(desktop, left, right) == area, "Cross-monitor selection");
        Verify(ScreenPicker.Region(desktop, right, left) == area, "Reverse drag");
        Verify(ScreenPicker.Region(desktop, new Point(-2500, -400), new Point(2560, 1440)) == desktop,
            "Selection bounded to the virtual screen");
        Verify(ScreenPicker.Region(desktop, new Point(0, 0), new Point(2559, 1439)) ==
            new Rectangle(0, 0, 2560, 1440), "Selection reaches the last pixel");

        foreach (var (width, height, w, h) in new[]
        {
            (120, 70, 120, 70), (1920, 1080, 960, 540), (600, 1200, 480, 960), (1601, 1, 960, 1)
        })
        {
            using var source = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(source))
            {
                graphics.Clear(Color.Blue);
                graphics.FillRectangle(Brushes.Red, 0, 0, width / 2, height);
            }
            var shot = ScreenPicker.Encode(source);
            Verify(shot.Width == w && shot.Height == h && shot.Preview.PixelWidth == w &&
                shot.Preview.PixelHeight == h && shot.Preview.IsFrozen, "Incorrect preview");
            using var data = new MemoryStream(shot.Bytes);
            using var decoded = new Bitmap(data);
            Verify(decoded.Width == w && decoded.Height == h && decoded.RawFormat.Guid == ImageFormat.Png.Guid,
                "Encoded image dimensions or type");
            Verify(decoded.GetPixel(w / 4, h / 2).R > 245 && decoded.GetPixel(3 * w / 4, h / 2).B > 245,
                "Pixels changed during encoding");
        }
    }

    private static void Verify(bool success, string name)
    {
        if (!success) throw new InvalidOperationException($"Screen check failed ({name}).");
    }
}
