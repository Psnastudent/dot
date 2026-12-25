using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dot;

public partial class PanelWindow
{
    void ChooseAssistant(object sender, RoutedEventArgs e)
    {
        if (picking || sessionLocked || disposed || !AskHost.IsVisible || sender is not Button button) return;
        if (button == AskLocal) { SelectTab(TabChat); return; }
        if (button.Tag is not string provider || ProviderView.Provider == provider) return;
        if (ProviderView.Visibility == Visibility.Visible) ProviderView.Leave();
        CancelAccess();
        SkydiveView.Orchestrator.StopAll();
        SkydiveView.HideHud();
        SetGoogle(false);
        ChatView.Visibility = Clear.Visibility = Visibility.Collapsed;
        ProviderView.Visibility = Visibility.Visible;
        ProviderView.Enter(provider);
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
