using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Dot.Capture;

namespace Dot;

public partial class PanelWindow
{
    bool isWideProvider;

    internal bool IsWideProvider =>
        ProviderView.Visibility == Visibility.Visible && ProviderView.IsWide;

    internal void SetProviderWide(bool wide)
    {
        isWideProvider = wide;
        var area = SystemParameters.WorkArea;
        if (!wide)
        {
            if (bubble != null && !IsListening && Left > -2000)
            {
                bubble.PositionPanel();
                return;
            }
            Width = 426;
            Height = 652;
            return;
        }
        double targetWidth = Math.Min(720, Math.Max(426, area.Width - 24));
        double targetHeight = Math.Min(652, area.Height);
        double rightEdge = Left + Width;
        Width = targetWidth;
        Height = targetHeight;
        if (Left >= area.Left && Left + Width > area.Right)
            Left = Math.Max(area.Left + 8, Math.Min(rightEdge - targetWidth, area.Right - targetWidth - 8));
    }

    internal async Task<ScreenShot?> CaptureFullScreenForProviderAsync(CancellationToken ct)
    {
        if (picking || sessionLocked || disposed || ProviderView.Visibility != Visibility.Visible) return null;
        voice.Stop();
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ct);
        captureSession = session;
        picking = true;
        RefreshSensing();
        bubble?.BeforeCapture();
        Hide();
        bubble?.Hide();
        try
        {
            await Task.Yield();
            await Task.Delay(50, session.Token);
            return await ScreenPicker.CaptureFullScreenAsync(hwnd, session.Token);
        }
        finally
        {
            captureSession = null;
            picking = false;
            if (!disposed)
            {
                if (bubble != null && !bubble.HiddenByUser)
                {
                    bubble.Show();
                    bubble.OpenPanel();
                }
                else
                {
                    Show();
                    Activate();
                }
                RefreshAccess();
            }
        }
    }

    void ChooseAssistant(object sender, RoutedEventArgs e)
    {
        if (picking || sessionLocked || disposed || !AskHost.IsVisible || sender is not Button button) return;
        if (button == AskLocal) { SelectTab(TabChat); return; }
        if (button.Tag is not string provider || ProviderView.Provider == provider) return;
        if (ProviderView.Visibility == Visibility.Visible) ProviderView.Leave(keepWindowSize: true);
        CancelAccess();
        SkydiveView.Orchestrator.StopAll();
        SkydiveView.HideHud();
        SetGoogle(false);
        ChatView.Visibility = Clear.Visibility = Visibility.Collapsed;
        ProviderView.Visibility = Visibility.Visible;
        ProviderView.Enter(provider);
        SetProviderWide(ProviderView.IsWide);
        HighlightAssistant(button);
        Audit("Selected " + provider + " for chat");
        RefreshAccess();
    }

    void HighlightAssistant(Button chosen)
    {
        foreach (var button in new[] { AskLocal, AskGPT, AskGemini, AskClaude })
        {
            button.Background = button == chosen ? Brushes.White : Brushes.Transparent;
            button.Foreground = Paint(button == chosen ? "Violet" : "Secondary");
        }
    }
}
