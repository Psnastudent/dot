using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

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
    private bool allowClose;

    internal SkydiveHud(Action onMic, Action onStop, Action onOpenPanel)
    {
        this.onMic = onMic;
        this.onStop = onStop;
        this.onOpenPanel = onOpenPanel;
        InitializeComponent();
        WindowPrivacy.Protect(this);
        SourceInitialized += (_, _) => ApplyNoActivate();
        Closing += (_, e) => { if (!allowClose) { e.Cancel = true; Hide(); } };
        PositionTopCenter();
    }

    internal void AllowClose() => allowClose = true;

    internal static (string Title, string Subtitle) FormatStatus(SkydiveState state, string detail)
    {
        if (state == SkydiveState.Acting && !string.IsNullOrWhiteSpace(detail) &&
            detail.StartsWith("Step ", StringComparison.Ordinal))
        {
            int colon = detail.IndexOf(':');
            if (colon > 5 && colon + 1 < detail.Length)
                return (detail[..colon].Trim(), detail[(colon + 1)..].Trim());
        }

        string title = state switch
        {
            SkydiveState.Listening => "Skydive Listening…",
            SkydiveState.Transcribing => "Understanding…",
            SkydiveState.Thinking => "Thinking…",
            SkydiveState.Confirming => "Confirm Action",
            SkydiveState.Acting => "Working…",
            SkydiveState.Speaking => "Speaking…",
            SkydiveState.Dictating => "Dictation Mode",
            _ => "Skydive Ready"
        };
        string sub = string.IsNullOrWhiteSpace(detail) ? "Ctrl+Alt+V to talk" : detail;
        return (title, sub);
    }

    internal void UpdateStatus(SkydiveState state, string detail)
    {
        (HudTitle.Text, HudSub.Text) = FormatStatus(state, detail);
        StateDot.Fill = state switch
        {
            SkydiveState.Listening or SkydiveState.Dictating => new SolidColorBrush(Color.FromRgb(33, 150, 108)),
            SkydiveState.Confirming => new SolidColorBrush(Color.FromRgb(210, 120, 20)),
            SkydiveState.Speaking or SkydiveState.Acting => new SolidColorBrush(Color.FromRgb(103, 68, 217)),
            _ => new SolidColorBrush(Color.FromRgb(125, 127, 150))
        };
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
    private void StopClicked(object sender, RoutedEventArgs e) => onStop();
    private void OpenClicked(object sender, RoutedEventArgs e) => onOpenPanel();
    private void CloseClicked(object sender, RoutedEventArgs e) => Hide();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint hwnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint hwnd, int index, int value);
}
