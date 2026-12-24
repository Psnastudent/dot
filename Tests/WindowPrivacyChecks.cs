using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Dot.Capture;

namespace Dot;

internal static class WindowPrivacyChecks
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const uint WdaExcludeFromCapture = 0x11;

    internal static void Run(PanelWindow panel)
    {
        Verify(panel);
        if (panel.FindName("PrivateState") is not System.Windows.Controls.TextBlock state || state.Text != "Private: ON")
            throw new Exception("Missing verified private status.");
        if (panel.FindName("PrivateSwitch") is not System.Windows.Controls.CheckBox toggle || toggle.IsChecked != true)
            throw new InvalidOperationException("A new profile must start in private mode.");
        var peer = new CheckBoxAutomationPeer(toggle);
        var automation = (IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!;
        void SetPrivacy(bool value)
        {
            // UI Automation changes IsChecked without raising the WPF Click event.
            automation.Toggle();
            if (!GetWindowDisplayAffinity(new WindowInteropHelper(panel).Handle, out uint read) ||
                read != (value ? 17u : 0u) || panel.Speak.IsEnabled == value ||
                toggle.IsChecked != value || state.Text != (value ? "Private: ON" : "Private: OFF"))
                throw new InvalidOperationException("Privacy toggle did not change capture and speech together.");
            if (panel.CaptureWarning.IsVisible == value)
                throw new InvalidOperationException("Missing warning when Dot is open to screen capture.");
        }
        SetPrivacy(false);
        SetPrivacy(true);
        SetPrivacy(false);
        panel.ProtectNow.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Verify(panel);
        if (state.Text != "Private: ON" || toggle.IsChecked != true || panel.CaptureWarning.IsVisible)
            throw new InvalidOperationException("The privacy warning could not restore protection.");
        panel.Hide();
        SetWindowDisplayAffinity(new WindowInteropHelper(panel).Handle, 0);
        panel.Show();
        Verify(panel);
        panel.WindowState = WindowState.Minimized;
        SetWindowDisplayAffinity(new WindowInteropHelper(panel).Handle, 0);
        panel.WindowState = WindowState.Normal;
        Verify(panel);

        // Creating only the HWND exercises SourceInitialized without showing the
        // helper windows, registering a shortcut or invoking the screen picker.
        using (var bubble = new Bubble(panel, new Preferences()))
        {
            try
            {
                Verify(bubble);
                if (bubble.IsVisible || bubble.HasShortcut)
                    throw new InvalidOperationException("The hidden test bubble became active.");

                // Exercise the same message handler as Ctrl + Alt + H, without taking a
                // system hotkey from the running desktop app or sending any keystrokes.
                bubble.Topmost = false;
                bubble.Left = bubble.Top = -10000;
                bubble.Show();
                var handler = typeof(Bubble).GetMethod("WindowMessage", BindingFlags.Instance | BindingFlags.NonPublic)!;
                void PressHide() => handler.Invoke(bubble, new object[] { IntPtr.Zero, 0x312, (nint)184, IntPtr.Zero, false });
                PressHide();
                if (!bubble.HiddenByUser || panel.IsVisible || bubble.IsVisible)
                    throw new InvalidOperationException("Hide all left a visible window.");
                bubble.Notify("Sample", "Only for the offscreen test");
                foreach (Window helper in Application.Current.Windows)
                    if (helper is ReminderWindow && helper.IsVisible)
                        throw new InvalidOperationException("A hidden reminder appeared.");
                PressHide();
                if (bubble.HiddenByUser || panel.IsVisible || !bubble.IsVisible)
                    throw new InvalidOperationException("Restore should bring back only the orb.");
                Verify(bubble);
                panel.Show();
                Verify(panel);
                handler.Invoke(bubble, new object[] { IntPtr.Zero, 0x312, (nint)185, IntPtr.Zero, false });
                if (!bubble.HiddenByUser || panel.IsVisible || bubble.IsVisible)
                    throw new InvalidOperationException("Ctrl+Shift+Space did not hide both windows.");
                PressHide();
                panel.Show();
                Verify(panel);
                VerifyMotion(panel, bubble);
            }
            finally { bubble.Close(); }
        }

        var overlay = new RegionOverlay([new System.Drawing.Rectangle(-800, 0, 800, 600)]);
        try
        {
            Verify(overlay);
            if (overlay.IsVisible)
                throw new InvalidOperationException("The test region picker became visible.");
        }
        finally { overlay.Close(); }
        var notice = new ReminderWindow();
        try { Verify(notice); }
        finally { notice.Close(); }
        var prompt = new PrivatePrompt(panel, "Test text", "Dot", true);
        try { Verify(prompt); }
        finally { prompt.Close(); }
        var composer = new GoogleCompose(panel, true, ["demo@example.test"], "*", default);
        try 
        {
            Verify(composer);
            if (composer.FindName("Self") is not System.Windows.Controls.Button self)
                throw new Exception("Missing test email shortcut.");
            self.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (composer.Recipient.Text != "demo@example.test" || composer.Pending) throw new Exception("Self-test must only fill the recipient.");
        }
        finally { composer.Close(); }
        var appointment = new GoogleCompose(panel, false, ["demo@example.test"], "*", default);
        try
        {
            Verify(appointment);
            if (appointment.FindName("TestEvent") is not System.Windows.Controls.Button test)
                throw new Exception("Missing test event.");
            test.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (appointment.Subject.Text.Length == 0 || appointment.Pending) throw new Exception("Test event must populate without sending.");
        }
        finally { appointment.Close(); }
    }

    private static void VerifyMotion(PanelWindow panel, Bubble bubble)
    {
        var origin = new Point(.95, .8);
        var positions = (panel.Left, panel.Top, bubble.Left, bubble.Top);
        void CheckWindows()
        {
            Verify(panel);
            Verify(bubble);
            if (positions != (panel.Left, panel.Top, bubble.Left, bubble.Top) ||
                panel.Opacity != 1 || bubble.Opacity != 1)
                throw new InvalidOperationException("Motion must leave both windows in place and fully opaque.");
        }
        void CheckRest()
        {
            if (!panel.Surface.RenderTransform.Value.IsIdentity || panel.Surface.Opacity != 1 || !panel.WelcomeZoom.Value.IsIdentity ||
                !bubble.Zoom.Value.IsIdentity || !bubble.Tilt.Value.IsIdentity || !bubble.Sweep.Value.IsIdentity ||
                bubble.Ripple.Opacity != 0 || bubble.Glow.Opacity != 0 || bubble.Sheen.Opacity != 0)
                throw new InvalidOperationException("Opening or orb animation left a partial transform or glow.");
        }

        panel.AnimateOpen(origin);
        bubble.PlayOrbMotion(true);
        CheckWindows();
        if (SystemParameters.ClientAreaAnimation)
        {
            if (panel.Surface.RenderTransformOrigin != origin ||
                panel.Surface.RenderTransform is not ScaleTransform { HasAnimatedProperties: true } ||
                !bubble.Zoom.HasAnimatedProperties)
                throw new InvalidOperationException("Expected panel opening from the orb and hover feedback.");
        }
        else CheckRest();

        panel.Hide();
        bubble.Hide();
        CheckRest();
        bubble.Show();
        panel.Show();
        panel.AnimateOpen(new Point(.05, .2));
        bubble.PlayOrbMotion(false);
        if (SystemParameters.ClientAreaAnimation)
        {
            // Allow WPF to advance the animation clocks while the fixtures stay offscreen.
            var frame = new DispatcherFrame();
            bool sawPanel = false, sawLight = false;
            var start = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                sawPanel |= panel.OpenZoom.ScaleX < 1 && panel.Surface.Opacity > 0;
                sawLight |= bubble.Glow.Opacity > 0 && bubble.Sheen.Opacity > 0 && bubble.Ripple.Opacity > 0;
                if (start.ElapsedMilliseconds >= 1100) frame.Continue = false;
            };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            if (!sawPanel || !sawLight) throw new InvalidOperationException("No intermediate animation frames.");
        }
        CheckRest();
        CheckWindows();
    }

    private static void Verify(Window window)
    {
        string name = window.GetType().Name;
        nint handle = new WindowInteropHelper(window).EnsureHandle();
        if (window.ShowInTaskbar)
            throw new InvalidOperationException($"{name} has ShowInTaskbar enabled.");

        int style = GetWindowLong(handle, GwlExStyle);
        int error = Marshal.GetLastPInvokeError();
        if (style == 0 && error != 0)
            throw new Win32Exception(error, $"Could not read {name} extended window styles.");
        if ((style & WsExToolWindow) == 0 || (style & WsExAppWindow) != 0)
            throw new InvalidOperationException($"{name} has unexpected extended window styles (0x{style:X8}).");

        if (!GetWindowDisplayAffinity(handle, out uint affinity))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not read {name} display affinity.");
        if (affinity != WdaExcludeFromCapture)
            throw new InvalidOperationException($"{name} has display affinity 0x{affinity:X} instead of 0x11.");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint handle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(nint handle, out uint affinity);
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint handle, uint affinity);
}
