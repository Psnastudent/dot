using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Dot;

internal static class WindowPrivacy
{
    const int ExtendedStyle = -20, ToolWindow = 0x80, AppWindow = 0x40000;
    const uint ExcludeFromCapture = 0x11;
    static readonly HashSet<Window> windows = [];
    static readonly HashSet<nint> popups = [];
    internal static bool Enabled { get; private set; } = true;
    internal static bool Available { get; private set; } = true;
    internal static event Action? Changed;

    internal static void Set(bool enabled)
    {
        Enabled = enabled;
        VerifyAll();
    }

    internal static void Protect(Window window)
    {
        if (!windows.Add(window)) return;
        window.ShowInTaskbar = false;
        window.Topmost = true;
        window.SourceInitialized += (_,_) => VerifyAll();
        window.IsVisibleChanged += (_,_) => { if (window.IsVisible) VerifyAll(); };
        window.StateChanged += (_,_) => VerifyAll();
        window.Activated += (_,_) => VerifyAll();
        window.Closed += (_,_) => windows.Remove(window);
    }

    internal static void VerifyAll()
    {
        bool ok = true;
        foreach (var w in windows.ToArray())
        {
            nint h = new WindowInteropHelper(w).Handle;
            if (h != 0) ok &= Apply(h);
        }
        foreach (var h in popups.ToArray())
            if (HwndSource.FromHwnd(h) is { IsDisposed: false }) ok &= Apply(h);
            else popups.Remove(h);
        Available = ok;
        Changed?.Invoke();
    }

    internal static void ProtectPopup(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Media.Visual visual && PresentationSource.FromVisual(visual) is HwndSource source)
        {
            var h = source.Handle;
            if (popups.Add(h)) source.Disposed += (_,_) => popups.Remove(h);
            VerifyAll();
        }
    }

    internal static void RegisterPopups()
    {
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler(ProtectPopup));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(ProtectPopup));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), ToolTipService.ToolTipOpeningEvent,
            new ToolTipEventHandler((_,e) => { if (Enabled) e.Handled = true; }), true);
    }

    static bool Apply(nint h)
    {
        var flags = GetWindowLongW(h, ExtendedStyle);
        int desired = (flags & ~AppWindow) | ToolWindow;
        if (desired != flags) SetWindowLongW(h, ExtendedStyle, desired);
        uint expected = Enabled ? ExcludeFromCapture : 0;
        return OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) &&
            SetWindowDisplayAffinity(h, expected) && GetWindowDisplayAffinity(h, out var value) && value == expected;
    }

    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
}
