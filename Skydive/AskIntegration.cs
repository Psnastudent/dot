using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WpfScreen = System.Windows.Forms.Screen;

namespace Dot;

public partial class PanelWindow
{
    bool isFullScreenProvider;
    Rect compactBounds = new(0, 0, 426, 652);
    Effect? compactShadow;
    Brush? compactBackground;

    internal bool IsFullScreenProvider =>
        ProviderView.Visibility == Visibility.Visible && ProviderView.IsFullScreen;

    internal void SetFullScreenProvider(bool fullScreen)
    {
        if (fullScreen)
        {
            if (!isFullScreenProvider)
                compactBounds = new Rect(Left, Top, Width, Height);
            isFullScreenProvider = true;
            compactShadow ??= Surface.Effect;
            compactBackground ??= Surface.Background;
            Surface.Effect = null;
            Surface.Background = new SolidColorBrush(Color.FromRgb(248, 249, 253));
            Surface.Margin = new Thickness(4);
            Surface.CornerRadius = new CornerRadius(14);
            MainContent.Margin = new Thickness(12, 8, 12, 8);
            Rect area = CurrentWorkArea();
            if (Left > -2000)
            {
                Left = area.Left;
                Top = area.Top;
            }
            Width = area.Width;
            Height = area.Height;
            return;
        }
        if (!isFullScreenProvider) return;
        isFullScreenProvider = false;
        Surface.Effect = compactShadow;
        if (compactBackground != null) Surface.Background = compactBackground;
        Surface.Margin = new Thickness(13);
        Surface.CornerRadius = new CornerRadius(26);
        MainContent.Margin = new Thickness(18, 14, 18, 16);
        if (bubble != null && !IsListening && Left > -2000)
        {
            bubble.PositionPanel();
            return;
        }
        Width = compactBounds.Width >= 300 ? compactBounds.Width : 426;
        Height = compactBounds.Height >= 300 ? compactBounds.Height : 652;
        if (Left > -2000)
        {
            Left = compactBounds.Left;
            Top = compactBounds.Top;
        }
    }

    Rect CurrentWorkArea()
    {
        if (Left <= -2000) return SystemParameters.WorkArea;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            var area = WpfScreen.FromHandle(handle).WorkingArea;
            var source = PresentationSource.FromVisual(this);
            double sx = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            double sy = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
            if (area.Width > 0 && area.Height > 0)
                return new Rect(area.Left * sx, area.Top * sy, area.Width * sx, area.Height * sy);
        }
        return SystemParameters.WorkArea;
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
        SetFullScreenProvider(ProviderView.IsFullScreen);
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
