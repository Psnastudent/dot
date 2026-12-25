using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Dot;

internal static class ComposerChecks
{
    internal static void Run(PanelWindow p, Action<string> snap)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("Composer check failed: " + detail);
        }

        Click(p.TabChat);
        p.Input.Text = "Local draft";
        Check(p.ChatView.IsVisible && !p.ProviderView.IsVisible, "local default");
        Check(Math.Abs(p.Width - 426) < 1, "local starts compact");

        var view = p.ProviderView;
        view.SetBrowserTestsOffline();
        int attachCalls = 0;
        string lastProvider = "", lastPayload = "";
        view.DirectAttachOverride = b64 =>
        {
            attachCalls++;
            lastProvider = view.Provider;
            lastPayload = b64;
            return Task.FromResult(true);
        };

        var work = SystemParameters.WorkArea;
        Click(p.AskGPT);
        p.UpdateLayout();
        Check(p.ModeText.Text == "Online" && !p.ChatView.IsVisible && view.BrowserPane.IsVisible && !view.Sheet.IsVisible,
            "ChatGPT virtual browser opens directly");
        Check(view.FindName("Approval") == null && view.FindName("Question") == null, "no review chat UI in virtual browser");
        Check(p.Width >= work.Width - 20 && p.Height >= work.Height - 20, "ChatGPT expands full screen");
        Check(view.BrowserHost.Text.Contains("chatgpt.com", StringComparison.Ordinal), "ChatGPT host shown");
        snap("ProviderBrowser");

        var shot1 = PrivacyChecks.Example().Picture!;
        string payload1 = Convert.ToBase64String(shot1.Bytes);
        Check(view.AttachScreenshotAsync(shot1).GetAwaiter().GetResult(), "direct attach to ChatGPT succeeds");
        Check(attachCalls == 1 && lastProvider == "OpenAI" && lastPayload == payload1, "attached directly to ChatGPT");
        Check(shot1.Bytes.All(x => x == 0), "ChatGPT screenshot buffer cleared after attach");

        Click(view.Account);
        p.UpdateLayout();
        snap("ProviderLogin");
        Click(view.GoogleTab);
        p.UpdateLayout();
        snap("ProviderGoogle");
        Click(view.CloseSheet);

        Click(p.AskGemini);
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("gemini.google.com", StringComparison.Ordinal),
            "Gemini virtual browser opens");
        Check(p.Width >= work.Width - 20 && p.Height >= work.Height - 20, "Gemini opens full screen");
        var shot2 = PrivacyChecks.Example().Picture!;
        Check(view.AttachScreenshotAsync(shot2).GetAwaiter().GetResult() && attachCalls == 2 && lastProvider == "Gemini",
            "direct attach to Gemini succeeds");
        Check(shot2.Bytes.All(x => x == 0), "Gemini screenshot buffer cleared");

        Click(p.AskClaude);
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("claude.ai", StringComparison.Ordinal),
            "Claude virtual browser opens");
        Check(p.Width >= work.Width - 20 && p.Height >= work.Height - 20, "Claude opens full screen");
        Check(view.Identity.Text == "" && !view.WatchButton.IsEnabled, "Watch stays locked until Gmail verified");
        var shot3 = PrivacyChecks.Example().Picture!;
        Check(view.AttachScreenshotAsync(shot3).GetAwaiter().GetResult() && attachCalls == 3 && lastProvider == "Claude",
            "direct attach to Claude succeeds");
        Check(shot3.Bytes.All(x => x == 0), "Claude screenshot buffer cleared");

        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Windowed button restores compact panel");
        Click(view.ExpandButton);
        Check(p.Width >= work.Width - 20 && p.Height >= work.Height - 20, "Full screen button restores full screen");

        Click(p.AskLocal);
        p.UpdateLayout();
        Check(p.ChatView.IsVisible && !p.ProviderView.IsVisible && Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5,
            "returning to Local restores compact window");
    }
}
