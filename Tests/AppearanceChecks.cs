using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dot;

internal static class AppearanceChecks
{
    internal static void Run(PanelWindow panel, Preferences prefs, string directory, Action<Window,string> render)
    {
        var app = (App)Application.Current;
        static void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException("Appearance: " + what);
        }
        static Color Read(Brush? brush) => ((SolidColorBrush)brush!).Color;
        static double Light(Color color)
        {
            static double Channel(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(color.R / 255d) + 0.7152 * Channel(color.G / 255d) + 0.0722 * Channel(color.B / 255d);
        }
        var prompt = new PrivatePrompt(panel, "Review the draft", "Confirm", true);
        var hud = new Skydive.SkydiveHud(() => { }, () => { }, () => { });
        var initial = Read(panel.Surface.Background);
        hud.Left = hud.Top = -10000;
        hud.Topmost = false;
        hud.Show();
        hud.UpdateStatus(Skydive.SkydiveState.Acting, "Step 2/3: Check the calendar");
        Check(hud.StepTrack.Visibility == Visibility.Visible && Math.Abs(hud.StepFill.ScaleX - 2d/3) < .001, "mini progress");
        panel.Input.Text = "An unsent local draft";
        void Verify(bool dark)
        {
            panel.UpdateLayout();
            Color Expected(string key) => Read((Brush)app.FindResource(key));
            Check((Light(Read(panel.Surface.Background)) < .3) == dark, "selected brightness");
            Check(Read(panel.Foreground) == Expected("Ink") && Read(panel.Input.Foreground) == Expected("Ink"), "input and inherited text");
            Check(Read(panel.TabChat.Background) == Expected("Selected") && Read(panel.AskLocal.Background) == Expected("Selected"), "navigation");
            Check(Read(panel.ModeBadge.Background) == Expected("SuccessWash"), "connection state");
            Check(Read(((Border)prompt.Content).Background) == Expected("WindowFill") && Read(prompt.Foreground) == Expected("Ink"), "open approval");
            Check(Read(hud.HudTitle.Foreground) == Expected("Ink"), "mini panel");
            foreach (var (ink, fill) in new[] {
                ("Ink", "WindowFill"), ("Secondary", "Card"), ("Secondary", "Field"), ("Secondary", "Sunken"),
                ("Accent", "Wash"), ("Accent", "Selected"), ("Accent", "ControlFill"), ("OnPrimary", "Primary"),
                ("Warning", "WarningWash"), ("Success", "SuccessWash"), ("Danger", "DangerWash") })
            {
                var a = Light(Expected(ink));
                var b = Light(Expected(fill));
                Check((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5, $"contrast for {ink} on {fill}");
            }
        }

        Check(panel.ThemeWindows.IsChecked == true, "follow Windows by default");
        panel.ThemeDark.IsChecked = true;
        app.RefreshAppearance(false);
        Verify(true);
        render(hud, "Mini-Dark");
        var saved = Preferences.Load(directory, prefs.Secrets);
        Check(saved.Appearance == AppearanceMode.Dark, "saved manual choice");
        using (var restored = new PanelWindow(directory, saved))
        {
            Check(restored.ThemeDark.IsChecked == true && Read(restored.Surface.Background) == Read(panel.Surface.Background),
                "manual appearance restored on a fresh panel");
            restored.Dispose();
            restored.Close();
        }
        panel.ThemeLight.IsChecked = true;
        app.RefreshAppearance(true);
        Verify(false);
        render(hud, "Mini-Light");
        hud.UpdateStatus(Skydive.SkydiveState.Idle, "");
        Check(hud.StepTrack.Visibility == Visibility.Collapsed, "mini progress cleared");
        panel.ThemeWindows.IsChecked = true;
        app.RefreshAppearance(true);
        Verify(true);
        app.RefreshAppearance(false);
        Verify(false);
        app.RefreshAppearance();
        Check(Read(panel.Surface.Background) == initial && Preferences.Load(directory, prefs.Secrets).Appearance == AppearanceMode.Windows, "restored Windows choice");
        Check(panel.PrivateSwitch.IsChecked == true && !prefs.WakeWord, "appearance has no effect on privacy");
        Check(panel.Input.Text == "An unsent local draft", "draft kept");
        panel.Input.Clear();
        prompt.Close();
        hud.AllowClose();
        hud.Close();
        Console.WriteLine("PASS appearance contrast, live switches, Windows updates, dialog and mini panel, persistence");
    }
}
