using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Dot;

internal static class ComposerChecks
{
    internal static void Run(PanelWindow p, Action<string> snap, Func<string> signInUrl)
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
        string lastProvider = "", lastPayload = "", lastQuestion = "";
        view.DirectAttachOverride = (b64, question) =>
        {
            attachCalls++;
            lastProvider = view.Provider;
            lastPayload = b64;
            lastQuestion = question ?? "";
            return Task.FromResult(true);
        };

        Click(p.AskGPT);
        p.UpdateLayout();
        Check(p.ModeText.Text == "Online" && !p.ChatView.IsVisible && view.BrowserPane.IsVisible && !view.Sheet.IsVisible,
            "ChatGPT virtual browser opens directly");
        Check(!view.ReviewPane.IsVisible && view.Question.Text == "", "no local draft leaks to provider");
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "ChatGPT stays in compact Dot ratio");
        Check(view.BrowserHost.Text.Contains("chatgpt.com", StringComparison.Ordinal), "ChatGPT host shown");
        snap("ProviderBrowser");

        // Take screenshot captures full screen immediately and sends it straight to the open chat.
        var taken = PrivacyChecks.Example().Picture!;
        string takenPayload = Convert.ToBase64String(taken.Bytes);
        view.CaptureOverride = _ => Task.FromResult<Capture.ScreenShot?>(taken);
        Click(view.Capture);
        p.Dispatcher.Invoke(delegate { }, System.Windows.Threading.DispatcherPriority.Background);
        Check(attachCalls == 1 && !view.ReviewPane.IsVisible && lastProvider == "OpenAI" &&
            lastPayload == takenPayload && lastQuestion == "",
            "Take screenshot sends directly to ChatGPT without opening review");
        Check(taken.Bytes.All(x => x == 0), "captured screenshot buffer cleared");
        view.CaptureOverride = null;
        attachCalls = 0;

        // Manual file/watch screenshot still previews in ReviewPane before attaching.
        var staged = PrivacyChecks.Example().Picture!;
        string stagedPayload = Convert.ToBase64String(staged.Bytes);
        view.ReviewScreenshot(staged, false);
        Check(view.ReviewPane.IsVisible && view.ReviewImage.Source == staged.Preview,
            "manual review freezes selected screenshot");
        view.Question.Text = "Explain this error";
        snap("ProviderReview");
        Click(view.ApproveImage);
        Click(view.ApproveImage);
        Check(attachCalls == 1 && lastProvider == "OpenAI" && lastPayload == stagedPayload && lastQuestion == "Explain this error",
            "one approved image and question reach ChatGPT exactly once");
        Check(staged.Bytes.All(x => x == 0), "reviewed screenshot buffer cleared");

        // Test cancellation and provider switching with a pending image.
        var shot1 = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(shot1, false);
        Check(view.Question.Text == "", "question cleared after approval");
        Click(view.DiscardImage);
        Check(attachCalls == 1 && shot1.Bytes.All(x => x == 0) && view.ReviewImage.Source == null, "discard erases image locally");

        Click(view.Account);
        p.UpdateLayout();
        snap("ProviderLogin");
        Click(view.GoogleTab);
        p.UpdateLayout();
        snap("ProviderGoogle");
        string previousUrl = signInUrl();
        void Login(bool approve)
        {
            p.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var prompt = Application.Current.Windows.OfType<PrivatePrompt>().Single(x => x.IsVisible);
                prompt.DialogResult = approve;
            }));
            Click(view.GoogleLogin);
        }
        Login(false);
        Check(previousUrl == signInUrl() && !view.WatchButton.IsEnabled, "declining sign-in preserves the Watch gate");
        Login(true);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(signInUrl()).Query);
        var redirect = new Uri(query["redirect_uri"]!);
        Check(previousUrl != signInUrl() && redirect.Host == "127.0.0.1" && query["scope"] == "openid email" &&
            !view.WatchButton.IsEnabled, "choosing Google requests only identity and waits for proof");
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        var callback = client.GetAsync(redirect + "?code=fixture&state=" + query["state"]);
        var pump = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        var deadline = DateTime.UtcNow.AddSeconds(5);
        timer.Tick += (_, _) => { if ((callback.IsCompleted && !view.IsSending) || DateTime.UtcNow > deadline) pump.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(pump);
        timer.Stop();
        Check(callback.IsCompletedSuccessfully && callback.Result.IsSuccessStatusCode && view.WatchButton.IsEnabled &&
            view.Identity.Text == "testfixture@gmail.com" && view.SignedIn.IsVisible, "verified session enables Watch");
        callback.Result.Dispose();
        Click(view.CloseSheet);
        var stale = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(stale, false);
        view.Question.Text = "Keep this private";

        Click(p.AskGemini);
        Check(view.WatchButton.IsEnabled, "session survives provider switch");
        view.SignOut();
        Check(!view.WatchButton.IsEnabled && view.Identity.Text == "", "sign-out immediately locks Watch");
        Click(view.ApproveImage);
        Check(stale.Bytes.All(x => x == 0) && attachCalls == 1 && view.Question.Text == "", "switching cancels review");
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("gemini.google.com", StringComparison.Ordinal),
            "Gemini virtual browser opens");
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Gemini stays in compact Dot ratio");
        var shot2 = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(shot2, false);
        Click(view.ApproveImage);
        Check(attachCalls == 2 && lastProvider == "Gemini" && lastQuestion == "", "approve image only for Gemini");
        Check(shot2.Bytes.All(x => x == 0), "Gemini screenshot buffer cleared");

        Click(p.AskClaude);
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("claude.ai", StringComparison.Ordinal),
            "Claude virtual browser opens");
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Claude stays in compact Dot ratio");
        Check(view.Identity.Text == "" && !view.WatchButton.IsEnabled, "Watch stays locked until Gmail verified");
        var blocked = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(blocked, true);
        Click(view.ApproveImage);
        Check(attachCalls == 2 && blocked.Bytes.All(x => x == 0), "signed-out Watch cannot stage a picture");
        var shot3 = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(shot3, false);
        Click(view.ApproveImage);
        Check(attachCalls == 3 && lastProvider == "Claude", "approve manually selected image for Claude");
        Check(shot3.Bytes.All(x => x == 0), "Claude screenshot buffer cleared");

        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 720) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Wide button widens panel when desired");
        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5, "Compact button restores Dot ratio");

        var abandoned = PrivacyChecks.Example().Picture!;
        view.ReviewScreenshot(abandoned, false);
        Click(p.AskLocal);
        Check(!view.ReviewPane.IsVisible && abandoned.Bytes.All(x => x == 0) && attachCalls == 3 &&
            p.Input.Text == "Local draft", "local return clears the preview and preserves only local input");
        p.Input.Clear();
        p.UpdateLayout();
        Check(p.ChatView.IsVisible && !p.ProviderView.IsVisible && Math.Abs(p.Width - 426) < 0.5 && Math.Abs(p.Height - 652) < 0.5,
            "returning to Local preserves compact Dot ratio");
    }
}
