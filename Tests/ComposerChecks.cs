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
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "local starts in Dot ratio");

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

        Click(p.AskGPT);
        p.UpdateLayout();
        Check(p.ModeText.Text == "Online" && !p.ChatView.IsVisible && view.BrowserPane.IsVisible && !view.Sheet.IsVisible,
            "ChatGPT virtual browser opens directly");
        Check(view.FindName("Approval") == null && view.FindName("Question") == null, "no review chat UI in virtual browser");
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "ChatGPT stays in compact Dot ratio");
        Check(view.BrowserHost.Text.Contains("chatgpt.com", StringComparison.Ordinal), "ChatGPT host shown");
        snap("ProviderBrowser");

        // Test Take screenshot button flow directly on ChatGPT
        var taken = PrivacyChecks.Example().Picture!;
        string takenPayload = Convert.ToBase64String(taken.Bytes);
        view.CaptureOverride = _ => Task.FromResult<Capture.ScreenShot?>(taken);
        Click(view.Capture);
        p.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Background);
        Check(attachCalls == 1 && lastProvider == "OpenAI" && lastPayload == takenPayload, "Take screenshot attaches directly to ChatGPT");
        Check(taken.Bytes.All(x => x == 0), "captured screenshot buffer cleared");
        view.CaptureOverride = null;

        // Test direct Attach screenshot flow across ChatGPT, Gemini, Claude
        var shot1 = PrivacyChecks.Example().Picture!;
        string payload1 = Convert.ToBase64String(shot1.Bytes);
        Check(view.AttachScreenshotAsync(shot1).GetAwaiter().GetResult(), "direct attach to ChatGPT succeeds");
        Check(attachCalls == 2 && lastProvider == "OpenAI" && lastPayload == payload1, "attached directly to ChatGPT");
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
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Gemini stays in compact Dot ratio");
        var shot2 = PrivacyChecks.Example().Picture!;
        Check(view.AttachScreenshotAsync(shot2).GetAwaiter().GetResult() && attachCalls == 3 && lastProvider == "Gemini",
            "direct attach to Gemini succeeds");
        Check(shot2.Bytes.All(x => x == 0), "Gemini screenshot buffer cleared");

        Click(p.AskClaude);
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("claude.ai", StringComparison.Ordinal),
            "Claude virtual browser opens");
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Claude stays in compact Dot ratio");
        Check(view.Identity.Text == "" && !view.WatchButton.IsEnabled, "Watch stays locked until Gmail verified");
        var shot3 = PrivacyChecks.Example().Picture!;
        Check(view.AttachScreenshotAsync(shot3).GetAwaiter().GetResult() && attachCalls == 4 && lastProvider == "Claude",
            "direct attach to Claude succeeds");
        Check(shot3.Bytes.All(x => x == 0), "Claude screenshot buffer cleared");

        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 720) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Wide button widens panel when desired");
        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Compact button restores Dot ratio");

        Click(p.AskLocal);
        p.UpdateLayout();
        Check(p.ChatView.IsVisible && !p.ProviderView.IsVisible && Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5,
            "returning to Local preserves compact Dot ratio");
    }
}
