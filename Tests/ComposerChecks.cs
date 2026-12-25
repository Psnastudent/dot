using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Dot.Online;

namespace Dot;

internal static class ComposerChecks
{
    sealed class MockProvider : HttpMessageHandler
    {
        internal int Count;
        internal string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"output":[{"type":"message","content":[{"type":"output_text","text":"Mock answer"}]}]}""") };
        }
    }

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
        var view = p.ProviderView;
        view.SetBrowserTestsOffline();
        var mock = new MockProvider();
        view.Images.Dispose();
        view.Images = new ReviewedImageProvider(mock);
        Click(p.AskGPT);
        p.UpdateLayout();
        Check(p.ModeText.Text == "Online" && !p.ChatView.IsVisible && view.Question.Text == "", "local draft isolated");
        Check(view.BrowserPane.IsVisible && !view.Sheet.IsVisible, "virtual browser opens by default");
        Check(view.BrowserHost.Text.Contains("chatgpt.com", StringComparison.Ordinal), "virtual browser shows provider host");
        snap("ProviderBrowser");
        view.Question.Text = "Check this browser prompt";
        Click(view.Review);
        Check(view.Approval.IsVisible && view.Destination.Text.Contains("Virtual browser", StringComparison.Ordinal),
            "browser mode review preview");
        Click(view.Back);
        view.Question.Clear();
        Click(view.ExpandButton);
        Check(p.Width > 500, "expand button widens virtual browser");
        Click(view.ExpandButton);
        Check(Math.Abs(p.Width - 426) < 0.5, "narrow button restores width");
        Click(view.ApiTab);
        Click(view.Account);
        snap("ProviderLogin");
        view.ApiKey.Password = "test-fixture";
        view.Remember.IsChecked = false;
        Click(view.UseKey);
        Check(!view.WatchButton.IsEnabled && view.Attach.IsEnabled, "signed out manual image only");
        view.Question.Text = "What is this?";
        var shot = PrivacyChecks.Example().Picture!;
        string payload = Convert.ToBase64String(shot.Bytes);
        view.AttachManual(shot);
        Click(view.Review);
        snap("ProviderReview");
        Check(view.Exact.Text == view.Question.Text && view.Frame.Source == shot.Preview && mock.Count == 0, "review before send");
        Click(view.Back);
        Check(mock.Count == 0, "back never sends");
        Click(view.Review);
        Click(view.Approve);
        Check(mock.Count == 1 && mock.Body.Contains("What is this?") && !mock.Body.Contains("Local draft") &&
            mock.Body.Replace("\\u002B","+").Contains(payload), "only approved bytes and question");
        Check(shot.Bytes.All(x => x == 0) && view.Frame.Source == null, "approved image released");
        Click(p.AskGemini);
        p.UpdateLayout();
        Check(view.Question.Text == "" && view.ApiKey.Password == "" && view.BrowserPane.IsVisible &&
            view.BrowserHost.Text.Contains("gemini.google.com", StringComparison.Ordinal), "fresh Gemini virtual browser");
        Click(view.Account);
        Click(view.GoogleTab);
        snap("ProviderGoogle");
        Click(p.AskClaude);
        p.UpdateLayout();
        Check(view.BrowserPane.IsVisible && view.BrowserHost.Text.Contains("claude.ai", StringComparison.Ordinal) &&
            view.Identity.Text == "" && !view.WatchButton.IsEnabled, "fresh Claude virtual browser");
        Click(p.TabOnline);
        Check(!view.IsVisible && p.OnlineView.IsVisible, "legacy Online still available");
        Click(p.TabChat);
        Check(p.Input.Text == "Local draft" && p.ChatView.IsVisible, "return to local with original input");
        p.Input.Clear();
    }
}
