using System;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.UI.ViewManagement;

namespace Dot;

internal enum AppearanceMode { Windows, Light, Dark }

public partial class App
{
    private UISettings? windowsColors;
    private AppearanceMode appearance;
    private bool dark;

    internal void ChooseAppearance(AppearanceMode mode)
    {
        appearance = mode;
        if (appearance == AppearanceMode.Windows && windowsColors == null)
        {
            try
            {
                var colors = new UISettings();
                colors.ColorValuesChanged += WindowsColorsChanged;
                windowsColors = colors;
            }
            catch (COMException) { /* Keep the packaged light palette if Windows colors are unavailable. */ }
        }
        RefreshAppearance();
    }

    private void WindowsColorsChanged(UISettings sender, object args)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(() =>
            {
                if (appearance == AppearanceMode.Windows) RefreshAppearance();
            });
    }

    private bool WindowsUsesDarkColors()
    {
        if (windowsColors == null) return false;
        try
        {
            var color = windowsColors.GetColorValue(UIColorType.Foreground);
            return 5 * color.G + 2 * color.R + color.B > 8 * 128;
        }
        catch (COMException) { return dark; }
    }

    // Windows can notify on a worker thread. Replace only the palette on the UI thread,
    // leaving every control, edit buffer, focus target and privacy-protected HWND in place.
    internal void RefreshAppearance(bool? windowsDark = null)
    {
        Dispatcher.VerifyAccess();
        bool next = appearance switch
        {
            AppearanceMode.Dark => true,
            AppearanceMode.Light => false,
            _ => windowsDark ?? WindowsUsesDarkColors()
        };
        if (dark == next) return;
        string palette = next ? "Dark" : "Light";
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"/Dot;component/Appearance/{palette}.xaml", UriKind.Relative)
        };
        dark = next;
    }

    private void StopAppearanceTracking()
    {
        if (windowsColors != null) windowsColors.ColorValuesChanged -= WindowsColorsChanged;
        windowsColors = null;
    }
}
