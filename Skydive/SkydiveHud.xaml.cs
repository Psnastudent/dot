using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace Dot.Skydive;

/// <summary>Compact non-focus-stealing floating HUD for hands-free Skydive operation.</summary>
public partial class SkydiveHud : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x80;

    private readonly Action onMic;
    private readonly Action onStop;
    private readonly Action onOpenPanel;
    private readonly Action? onPausePlan;
    private bool allowClose;

    internal SkydiveHud(Action onMic, Action onStop, Action onOpenPanel, Action? onPausePlan = null)
    {
        this.onMic = onMic;
        this.onStop = onStop;
        this.onOpenPanel = onOpenPanel;
        this.onPausePlan = onPausePlan;
        InitializeComponent();
        WindowPrivacy.Protect(this);
        SourceInitialized += (_, _) => ApplyNoActivate();
        Closing += (_, e) => { if (!allowClose) { e.Cancel = true; Hide(); } };
        PositionTopCenter();
    }

    internal void AllowClose() => allowClose = true;

    internal void UpdatePlanControls(bool running, bool pausing, int pausedCount)
    {
        HudPausePlanButton.Visibility = running && onPausePlan != null ? Visibility.Visible : Visibility.Collapsed;
        HudPausePlanButton.IsEnabled = !pausing;
        HudPausePlanButton.Content = pausing ? "Pausing…" : "Pause";
        HudPausedPlansButton.Visibility = !running && pausedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        HudPausedPlansButton.Content = pausedCount > 1 ? $"{pausedCount} paused" : "Paused";
        System.Windows.Automation.AutomationProperties.SetName(HudMicButton, running
            ? "Finish this step and listen for one interruption (Ctrl+Alt+V)"
            : "Talk / Pause Skydive (Ctrl+Alt+V)");
    }

    internal static (string Title, string Subtitle) FormatStatus(SkydiveState state, string detail)
    {
        if (state == SkydiveState.Acting && !string.IsNullOrWhiteSpace(detail) &&
            detail.StartsWith("Step ", StringComparison.Ordinal))
        {
            int colon = detail.IndexOf(':');
            if (colon > 5 && colon + 1 < detail.Length)
                return (detail[..colon].Trim(), detail[(colon + 1)..].Trim());
        }

        if (state == SkydiveState.Thinking && !string.IsNullOrWhiteSpace(detail) &&
            detail.Contains("window", StringComparison.OrdinalIgnoreCase))
            return ("Watching…", detail);

        if (state == SkydiveState.Idle && !string.IsNullOrWhiteSpace(detail) &&
            detail.Contains("Chat mode", StringComparison.OrdinalIgnoreCase))
            return ("Chat Only · Paused", detail);

        string title = state switch
        {
            SkydiveState.Listening => "Skydive Listening…",
            SkydiveState.Transcribing => "Understanding…",
            SkydiveState.Thinking => "Thinking…",
            SkydiveState.Confirming => "Confirm Action",
            SkydiveState.Acting => "Working…",
            SkydiveState.Speaking => "Speaking…",
            SkydiveState.Dictating => "Dictation Mode",
            SkydiveState.Error => "Skydive paused",
            _ => "Skydive Ready"
        };
        string sub = string.IsNullOrWhiteSpace(detail) ? "Ctrl+Alt+V to talk" : detail;
        return (title, sub);
    }

    internal static (string Text, string Fill) StateBrushes(SkydiveState state) => state switch
    {
        SkydiveState.Listening or SkydiveState.Dictating => ("Success", "SuccessWash"),
        SkydiveState.Confirming => ("Warning", "WarningWash"),
        SkydiveState.Error => ("Danger", "DangerWash"),
        _ => ("Accent", "Wash")
    };

    internal void UpdateStatus(SkydiveState state, string detail)
    {
        (HudTitle.Text, HudSub.Text) = FormatStatus(state, detail);
        var tone = StateBrushes(state);
        StateDot.SetResourceReference(Shape.FillProperty, tone.Text);
        StateHalo.SetResourceReference(Border.BackgroundProperty, tone.Fill);
        StepTrack.Visibility = Visibility.Collapsed;
        if (state == SkydiveState.Acting && HudTitle.Text.StartsWith("Step ", StringComparison.Ordinal) &&
            HudTitle.Text[5..].Split('/') is [var current, var total] &&
            int.TryParse(current, out int index) && int.TryParse(total, out int count) &&
            index > 0 && index <= count)
        {
            StepFill.ScaleX = (double)index / count;
            StepTrack.Visibility = Visibility.Visible;
        }
    }

    internal void ShowHud()
    {
        PositionTopCenter();
        Show();
        ApplyNoActivate();
    }

    private void PositionTopCenter()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
        Top = work.Top + 10;
    }

    private void ApplyNoActivate()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        int ex = GetWindowLongW(hwnd, GwlExStyle);
        SetWindowLongW(hwnd, GwlExStyle, ex | WsExNoActivate | WsExToolWindow);
    }

    private void MicClicked(object sender, RoutedEventArgs e) => onMic();
    private void PausePlanClicked(object sender, RoutedEventArgs e) => onPausePlan?.Invoke();
    private void StopClicked(object sender, RoutedEventArgs e) => onStop();
    private void OpenClicked(object sender, RoutedEventArgs e) => onOpenPanel();
    private void CloseClicked(object sender, RoutedEventArgs e) => Hide();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint hwnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint hwnd, int index, int value);
}
