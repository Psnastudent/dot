using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Imaging = System.Drawing.Imaging;

namespace Dot.Capture;

internal record ScreenShot(byte[] Bytes, BitmapSource Preview, int Width, int Height)
{
    internal Func<CancellationToken, Task<ScreenShot>>? RefreshArea { get; init; }
}

internal static class ScreenPicker
{
    public static async Task<ScreenShot?> PickAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        try
        {
            RegionOverlay overlay;
            Drawing.Rectangle[] screens;
            // Keep the override synchronous and scoped to the native window operations.
            using (new PhysicalPixels())
            {
                screens = Monitors();
                overlay = new RegionOverlay(screens);
            }
            Drawing.Rectangle? selection;
            try
            {
                using (new PhysicalPixels())
                {
                    var handle = new WindowInteropHelper(overlay).EnsureHandle();
                    overlay.Show();
                    Position(handle, overlay.Desktop);
                    overlay.Activate();
                    overlay.Focus();
                }
                selection = await overlay.Selection.WaitAsync(ct);
            }
            finally { if (overlay.IsVisible) overlay.Close(); }

            if (selection == null || ct.IsCancellationRequested) return null;
            return await Task.Run(() => Capture(selection.Value, screens, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (ExternalException ex)
        {
            throw new InvalidOperationException("Windows couldn’t capture that region. Try another window.", ex);
        }
    }

    private static void Position(nint handle, Drawing.Rectangle area)
    {
        // Crossing to a different DPI on first placement can trigger an automatic resize.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!SetWindowPos(handle, -1, area.X, area.Y, area.Width, area.Height, 0) ||
                !GetWindowRect(handle, out var actual))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (actual.Bounds == area) return;
        }
        throw new InvalidOperationException("Windows couldn’t align the picker with your displays. Try again.");
    }

    // The active window can move. Never let consumers refresh its old coordinates.
    internal static ScreenShot CaptureWindow(Drawing.Rectangle area, Func<bool> isCurrent, CancellationToken ct)
    {
        using var pixels = new PhysicalPixels();
        var displays = Monitors();
        if (area.Width < 20 || area.Height < 20 || !displays.Any(screen => screen.IntersectsWith(area)))
            throw new InvalidOperationException("Focus a visible window first.");
        return Capture(area, displays, ct, isCurrent) with { RefreshArea = null };
    }

    private static ScreenShot Capture(Drawing.Rectangle area, Drawing.Rectangle[] screens, CancellationToken ct,
        Func<bool>? isCurrent = null)
    {
        if ((long)area.Width * area.Height > 48_000_000)
            throw new InvalidOperationException("Select a smaller region to keep memory use low.");

        using var bitmap = new Drawing.Bitmap(area.Width, area.Height, Imaging.PixelFormat.Format24bppRgb);
        using (new PhysicalPixels())
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            // Wait for the picker to disappear. Read only the selected pixels, once.
            Marshal.ThrowExceptionForHR(DwmFlush());
            if (!Monitors().SequenceEqual(screens))
                throw new InvalidOperationException("Your display layout changed. Select the region again.");
            ct.ThrowIfCancellationRequested();
            ScreenSafety.EnsureAllowed(area);
            ct.ThrowIfCancellationRequested();
            if (isCurrent != null && !isCurrent()) throw new OperationCanceledException();
            graphics.CopyFromScreen(area.Location, Drawing.Point.Empty, area.Size);
            if (isCurrent != null && !isCurrent()) throw new OperationCanceledException();
            ScreenSafety.EnsureAllowed(area);
        }
        ct.ThrowIfCancellationRequested();
        var shot = Encode(bitmap);
        if (ct.IsCancellationRequested)
        {
            CryptographicOperations.ZeroMemory(shot.Bytes);
            ct.ThrowIfCancellationRequested();
        }
        // The refresh delegate stores only the rectangle and monitor layout.
        return shot with { RefreshArea = token => Task.Run(() => Capture(area, screens, token), token) };
    }

    internal static Drawing.Rectangle Region(Drawing.Rectangle desktop, Drawing.Point a, Drawing.Point b)
    {
        // Include both endpoints so the last pixel at the far edge of a monitor is selectable.
        var rect = Drawing.Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
            Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
        return Drawing.Rectangle.Intersect(desktop, rect);
    }

    internal static ScreenShot Encode(Drawing.Bitmap bitmap)
    {
        double scale = Math.Min(1, 960d / Math.Max(bitmap.Width, bitmap.Height));
        int width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        int height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var stream = new MemoryStream();
        if (scale < 1)
        {
            using var small = new Drawing.Bitmap(width, height, Imaging.PixelFormat.Format24bppRgb);
            using (var graphics = Drawing.Graphics.FromImage(small))
            using (var edges = new Imaging.ImageAttributes())
            {
                edges.SetWrapMode(Drawing2D.WrapMode.TileFlipXY);
                graphics.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;
                graphics.DrawImage(bitmap, new Drawing.Rectangle(0, 0, width, height),
                    0, 0, bitmap.Width, bitmap.Height, Drawing.GraphicsUnit.Pixel, edges);
            }
            small.Save(stream, Imaging.ImageFormat.Png);
        }
        else bitmap.Save(stream, Imaging.ImageFormat.Png);
        stream.Position = 0;
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.StreamSource = stream;
        preview.EndInit();
        preview.Freeze();
        var bytes = stream.ToArray();
        CryptographicOperations.ZeroMemory(stream.GetBuffer());
        return new ScreenShot(bytes, preview, width, height);
    }

    internal static byte[] Thumbnail(BitmapSource frozenPreview)
    {
        double scale = Math.Min(1, 576d / Math.Max(frozenPreview.PixelWidth, frozenPreview.PixelHeight));
        BitmapSource source = scale == 1 ? frozenPreview : new TransformedBitmap(frozenPreview,
            new System.Windows.Media.ScaleTransform(scale, scale));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        var bytes = stream.ToArray();
        CryptographicOperations.ZeroMemory(stream.GetBuffer());
        return bytes;
    }

    internal static Task<ScreenShot> CaptureFullScreenAsync(nint preferredWindow, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<ScreenShot>(ct);
        Drawing.Rectangle[] screens;
        Drawing.Rectangle monitorBounds;
        using (new PhysicalPixels())
        {
            screens = Monitors();
            monitorBounds = MonitorForWindow(preferredWindow, screens);
        }
        return Task.Run(() => Capture(monitorBounds, screens, ct) with { RefreshArea = null }, ct);
    }

    internal static Drawing.Rectangle MatchMonitor(Drawing.Rectangle target, Drawing.Rectangle[] screens)
    {
        foreach (var screen in screens)
            if (screen == target) return screen;
        foreach (var screen in screens)
            if (screen.IntersectsWith(target)) return screen;
        return screens[0];
    }

    private static Drawing.Rectangle MonitorForWindow(nint hwnd, Drawing.Rectangle[] screens)
    {
        if (hwnd == 0) return screens[0];
        nint monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (monitor == 0) return screens[0];
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info)) return screens[0];
        return MatchMonitor(info.rcMonitor.Bounds, screens);
    }

    internal static string DescribeDisplay(nint hwnd)
    {
        try
        {
            if (hwnd == 0 || !IsWindow(hwnd)) return "";
            using var _ = new PhysicalPixels();
            var screens = Monitors();
            if (screens.Length <= 1) return "";
            var current = MonitorForWindow(hwnd, screens);
            return DescribeDisplay(current, screens);
        }
        catch { return ""; }
    }

    internal static string DescribeDisplay(Drawing.Rectangle windowBounds, Drawing.Rectangle[] screens)
    {
        if (screens.Length <= 1) return "";
        var ordered = screens.OrderBy(r => r.Left).ThenBy(r => r.Top).ToArray();
        var current = MatchMonitor(windowBounds, ordered);
        int idx = Array.IndexOf(ordered, current);
        return idx >= 0 ? $"Display {idx + 1}/{ordered.Length} ({current.Width}x{current.Height})" : "";
    }

    private static Drawing.Rectangle[] Monitors()
    {
        var result = new List<Drawing.Rectangle>();
        if (!EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref NativeRect bounds, nint data) =>
        {
            result.Add(bounds.Bounds);
            return true;
        }, 0) || result.Count == 0)
            throw new InvalidOperationException("Windows couldn’t find an active display.");
        return result.OrderBy(r => r.Left).ThenBy(r => r.Top).ToArray();
    }

    internal static Drawing.Rectangle MonitorBoundsForPoint(int x, int y)
    {
        using var _ = new PhysicalPixels();
        var screens = Monitors();
        return MatchMonitor(new Drawing.Rectangle(x, y, 1, 1), screens);
    }

    internal static Drawing.Rectangle MonitorWorkAreaForPoint(int x, int y)
    {
        using var _ = new PhysicalPixels();
        var mon = MonitorFromPoint(new Drawing.Point(x, y), 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != 0)
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(mon, ref info))
                return info.rcWork.Bounds;
        }
        return MonitorBoundsForPoint(x, y);
    }

    internal static void PositionOverlayNoActivate(nint handle, Drawing.Rectangle area)
    {
        using var _ = new PhysicalPixels();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!SetWindowPos(handle, -1, area.X, area.Y, area.Width, area.Height, 0x0010 /* SWP_NOACTIVATE */) ||
                !GetWindowRect(handle, out var actual))
                return;
            if (actual.Bounds == area) return;
        }
    }

    // System DPI can differ from either display. The selection, HWND and GDI copy all
    // use physical virtual-desktop coordinates, including negative monitor origins.
    internal sealed class PhysicalPixels : IDisposable
    {
        private readonly nint previous;
        public PhysicalPixels()
        {
            previous = SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
            if (previous == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        public void Dispose() => SetThreadDpiAwarenessContext(previous);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Drawing.Rectangle Bounds => Drawing.Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }
    private delegate bool MonitorProc(nint monitor, nint dc, ref NativeRect rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc callback, nint data);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Drawing.Point pt, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
