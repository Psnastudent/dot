using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Dot;

public partial class Bubble : Window, IDisposable
{
    readonly PanelWindow panel;
    readonly Preferences prefs;
    readonly ContextMenu commands = new() { Placement = PlacementMode.MousePoint };
    readonly ReminderWindow notice = new();
    Point start;
    double oldLeft, oldTop;
    bool moved;
    IntPtr hwnd;
    public bool HasShortcut { get; private set; }
    public bool HasHideShortcut { get; private set; }
    public bool HasPrivateShortcut { get; private set; }
    public bool HasSkydiveShortcut { get; private set; }
    internal bool HiddenByUser { get; private set; }

    internal Bubble(PanelWindow panel, Preferences prefs)
    {
        InitializeComponent();
        WindowPrivacy.Protect(this);
        this.panel = panel;
        this.prefs = prefs;
        Glass.Children.Add(App.Art());
        IsVisibleChanged += (_,_) =>
        {
            if (IsVisible) PlayOrbMotion(false);
            else StopOrbMotion();
        };
        ResetPosition(false);
        if (prefs.Left is double x && prefs.Top is double y)
        {
            Left = x;
            Top = y;
        }
        void Command(string title, Action run)
        {
            var item = new MenuItem { Header = title, Padding = new Thickness(8,5,8,5) };
            item.Click += (_,_) => run();
            commands.Items.Add(item);
        }
        Command("Open Dot", OpenPanel);
        Command("Skydive voice (Ctrl+Alt+V)", () => { Dot.Skydive.InputDriver.CaptureForegroundIfExternal(); panel.ToggleSkydiveVoice(); });
        Command("Open Skydive", () => panel.OpenSkydive());
        Command("Routines", () => { OpenPanel(); panel.ShowJobs(); });
        Command("Reset position", () => ResetPosition(true));
        Command("Hide all", HideAll);
        Command("Quit Dot", () => Application.Current.Shutdown());
        notice.OpenRequested += () => { OpenPanel(); panel.ShowJobs(); };
    }

    internal void InitializeShortcuts()
    {
        hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(hwnd)?.AddHook(WindowMessage);
        HasShortcut = RegisterHotKey(hwnd, 183, 0x4003, 0x20);
        HasHideShortcut = RegisterHotKey(hwnd, 184, 0x4003, 0x48);
        HasPrivateShortcut = RegisterHotKey(hwnd, 185, 0x4006, 0x20);
        HasSkydiveShortcut = RegisterHotKey(hwnd, 186, 0x4003, 0x56); // Ctrl + Alt + V -> Skydive voice
        ToolTip = HasShortcut ? "Dot  ·  Ctrl + Alt + Space" : "Dot  ·  Click to open, drag to move";
        Clamp();
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    IntPtr WindowMessage(IntPtr handle, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x312 && w.ToInt32() == 183)
        {
            Toggle();
            handled = true;
        }
        if (msg == 0x312 && w.ToInt32() == 184)
        {
            if (HiddenByUser) RestoreOrb();
            else HideAll();
            handled = true;
        }
        if (msg == 0x312 && w.ToInt32() == 185)
        {
            if (panel.IsVisible || panel.Picking) HideAll();
            else OpenPanel();
            handled = true;
        }
        if (msg == 0x312 && w.ToInt32() == 186)
        {
            Dot.Skydive.InputDriver.CaptureForegroundIfExternal();
            panel.ToggleSkydiveVoice();
            handled = true;
        }
        if (msg == 0x7E || msg == 0x31E) Dispatcher.BeginInvoke(() => { Clamp(); WindowPrivacy.VerifyAll(); });
        return IntPtr.Zero;
    }

    void ResetPosition(bool save)
    {
        var work = SystemParameters.WorkArea;
        Left = work.Right - Width - 18;
        Top = work.Bottom - Height - 21;
        if (save) { SavePosition(); PositionPanel(); }
    }

    Rect WorkArea()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var point = new Drawing.Point((int)((Left + Width / 2) * dpi.DpiScaleX), (int)((Top + Height / 2) * dpi.DpiScaleY));
        var work = Forms.Screen.FromPoint(point).WorkingArea;
        return new Rect(work.X / dpi.DpiScaleX, work.Y / dpi.DpiScaleY, work.Width / dpi.DpiScaleX, work.Height / dpi.DpiScaleY);
    }

    void Clamp()
    {
        var work = WorkArea();
        Left = Math.Clamp(Left, work.Left, work.Right - Width);
        Top = Math.Clamp(Top, work.Top, work.Bottom - Height);
        if (panel.IsVisible) PositionPanel();
    }

    internal void PositionPanel()
    {
        var work = WorkArea();
        if (panel.IsFullScreenProvider && !panel.IsListening)
        {
            panel.Left = work.Left;
            panel.Top = work.Top;
            panel.Width = work.Width;
            panel.Height = work.Height;
            return;
        }
        panel.Height = Math.Min(panel.IsListening ? 376 : 652, work.Height);
        panel.Width = Math.Min(panel.IsListening ? 354 : 426, work.Width);
        double x = Left + Width / 2 > work.Left + work.Width / 2 ? Left - panel.Width + 6 : Left + Width - 6;
        panel.Left = Math.Clamp(x, work.Left, work.Right - panel.Width);
        panel.Top = Math.Clamp(Top + Height - panel.Height + 4, work.Top, work.Bottom - panel.Height);
    }

    internal void OpenPanel()
    {
        if (panel.Picking) return;
        bool orbVisible = IsVisible;
        RestoreOrb();
        notice.Dismiss();
        Clamp();
        PositionPanel();
        if (!panel.IsVisible)
        {
            if (orbVisible) PlayOrbMotion(false);
            // The panel may be clamped to either edge of any monitor.
            var anchor = new Point(
                Math.Clamp((Left + Width / 2 - panel.Left) / panel.Width, 0, 1),
                Math.Clamp((Top + Height / 2 - panel.Top) / panel.Height, 0, 1));
            panel.AnimateOpen(anchor);
        }
        panel.Show();
        panel.Activate();
        panel.FocusInput();
        Unread.Visibility = Visibility.Collapsed;
    }

    internal void SetWakeIndicator(bool active)
    {
        WakeBadge.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        panel.TrialButton.IsEnabled = active || panel.TestingWake;
    }

    void RestoreOrb()
    {
        HiddenByUser = false;
        if (!IsVisible && !panel.Picking) Show();
        panel.RefreshSensing();
    }

    internal void HideAll()
    {
        HiddenByUser = true;
        commands.IsOpen = false;
        notice.Dismiss();
        PrivatePrompt.CancelAll();
        PrivatePicker.CancelAll();
        panel.CancelPicker();
        panel.HideSkydiveHud();
        panel.Collapse();
        Hide();
        panel.RefreshSensing();
    }

    internal void BeforeCapture() => notice.Dismiss();

    void Toggle()
    {
        if (panel.IsVisible) { panel.Collapse(); PlayOrbMotion(false); }
        else OpenPanel();
    }

    void SavePosition()
    {
        prefs.Left = Left;
        prefs.Top = Top;
        panel.SavePreferences();
    }

    void Grab(object sender, MouseButtonEventArgs e)
    {
        start = PointToScreen(e.GetPosition(this));
        oldLeft = Left;
        oldTop = Top;
        moved = false;
        CaptureMouse();
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        Vector delta = PointToScreen(e.GetPosition(this)) - start;
        if (!moved && delta.Length < 5) return;
        moved = true;
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = oldLeft + delta.X / dpi.DpiScaleX;
        Top = oldTop + delta.Y / dpi.DpiScaleY;
        if (panel.IsVisible) PositionPanel();
    }

    void Release(object sender, MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (moved) { Clamp(); SavePosition(); }
        else Toggle();
    }

    void Menu(object sender, MouseButtonEventArgs e)
    {
        commands.PlacementTarget = this;
        commands.IsOpen = true;
    }

    public void Notify(string title, string message)
    {
        if (!panel.IsVisible) Unread.Visibility = Visibility.Visible;
        if (WindowPrivacy.Enabled || HiddenByUser || panel.Picking || !IsVisible || panel.ChatView.IsVisible) return;
        var area = WorkArea();
        notice.Present(title, message, area, Top);
    }

    public void Dispose()
    {
        if (HasShortcut) UnregisterHotKey(hwnd, 183);
        if (HasHideShortcut) UnregisterHotKey(hwnd, 184);
        if (HasPrivateShortcut) UnregisterHotKey(hwnd, 185);
        if (HasSkydiveShortcut) UnregisterHotKey(hwnd, 186);
        commands.IsOpen = false;
        notice.Dismiss();
    }
}
