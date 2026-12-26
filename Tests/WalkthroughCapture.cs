using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dot.Assistant;
using Dot.Capture;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

internal static class WalkthroughCapture
{
    internal static void Run(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var root = Directory.CreateDirectory(Path.Combine(@"D:\wt\Dot\.build\tmp", "walkthrough-cap-" + Guid.NewGuid().ToString("N")));
        try
        {
            var google = new GoogleService(root.FullName, new System.Net.Http.HttpClient(new FakeHandler()), _ => { }, new FakeSecretStore());
            var prefs = Preferences.Load(root.FullName, new FakeSecretStore());
            var schedule = new Dot.Core.ScheduleStore(root.FullName);
            schedule.Add("reminder", "Test reminder", "", DateTime.Now.AddSeconds(-2), "once");
            prefs.Skydive.Contacts["Sam A"] = "+12025550114";
            prefs.Skydive.Contacts["Sam B"] = "+12025550175";
            prefs.Skydive.AllowDesktopControl = true;
            prefs.ComputerControl = true;
            prefs.PrivateMode = true;
            prefs.Save(root.FullName);

            using var panel = new PanelWindow(root.FullName, prefs, google);
            panel.Left = -2400;
            panel.Top = -2400;
            panel.Show();
            panel.UpdateLayout();

            var bounds = new Dictionary<string, double[]>();

            double[] RectOf(FrameworkElement? el)
            {
                if (el == null || el.Visibility != Visibility.Visible || el.RenderSize.Width <= 0) return [0, 0, 0, 0];
                var pt = el.TransformToAncestor(panel).Transform(new Point(0, 0));
                return
                [
                    Math.Round((pt.X - 11.0) * 320.0 / 404.0, 1),
                    Math.Round((pt.Y - 11.0) * 500.0 / 630.0, 1),
                    Math.Round(el.RenderSize.Width * 320.0 / 404.0, 1),
                    Math.Round(el.RenderSize.Height * 500.0 / 630.0, 1)
                ];
            }

            void Snap3x(string name)
            {
                panel.UpdateLayout();
                var surface = new RenderTargetBitmap((int)(panel.Width * 3), (int)(panel.Height * 3), 288, 288, PixelFormats.Pbgra32);
                surface.Render(panel);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(surface));
                using var stream = File.Create(Path.Combine(outputDir, name + ".png"));
                encoder.Save(stream);
            }

            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Pump(Func<bool> done)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!done() && sw.ElapsedMilliseconds < 4000)
                {
                    panel.Dispatcher.Invoke(delegate { }, DispatcherPriority.Background);
                    System.Threading.Thread.Sleep(15);
                }
            }

            bounds["tabChat"] = RectOf(panel.TabChat);
            bounds["tabSkydive"] = RectOf(panel.TabSkydive);
            bounds["tabJobs"] = RectOf(panel.TabJobs);
            bounds["tabSettings"] = RectOf(panel.TabSettings);
            bounds["askLocal"] = RectOf(panel.AskLocal);
            bounds["askGpt"] = RectOf(panel.AskGPT);
            bounds["askGemini"] = RectOf(panel.AskGemini);
            bounds["askClaude"] = RectOf(panel.AskClaude);
            bounds["share"] = RectOf(panel.Share);
            bounds["send"] = RectOf(panel.Send);
            bounds["stretchSuggestion"] = RectOf(panel.Suggestions.Children.OfType<FrameworkElement>().Skip(1).FirstOrDefault());
            Snap3x("home");
            Snap3x("end");

            // Reminder proposal -> save -> routines
            panel.Input.Text = "Remind me to stretch in 20 minutes";
            Click(panel.Send);
            panel.UpdateLayout();
            var saveBtn = panel.Messages.Children.OfType<WrapPanel>().Last().Children.OfType<Button>().First();
            bounds["saveRoutine"] = RectOf(saveBtn);
            bounds["proposalCard"] = RectOf(panel.Messages.Children.OfType<Border>().Last());
            Snap3x("proposal");

            Click(saveBtn);
            panel.UpdateLayout();
            var viewRoutinesBtn = panel.Messages.Children.OfType<WrapPanel>().Last().Children.OfType<Button>().First();
            bounds["viewRoutines"] = RectOf(viewRoutinesBtn);
            Snap3x("saved");

            Click(panel.TabJobs);
            panel.UpdateLayout();
            bounds["upcomingCard"] = RectOf(panel.JobList.Children.OfType<FrameworkElement>().FirstOrDefault());
            Snap3x("routines");

            // Skydive voice test & safe confirmation
            Click(panel.TabSkydive);
            panel.UpdateLayout();
            var sky = panel.SkydiveView;
            bounds["micBtn"] = RectOf(sky.MicButton);
            bounds["testVoice"] = RectOf(sky.TestMicButton);
            bounds["cmdInput"] = RectOf(sky.CommandInput);
            bounds["runCmd"] = RectOf(sky.RunCommandButton);
            Snap3x("voice");

            sky.StateBadgeText.Text = "Listening";
            sky.StatusLine.Text = "Voice test listening… No actions will run.";
            sky.TestMicButton.Content = "Testing…";
            Snap3x("mic");

            sky.StateBadgeText.Text = "Idle";
            sky.TestMicButton.Content = "Test voice";
            sky.StatusLine.Text = "Test only. Heard “Open Chrome.”. Open Chrome. Nothing ran.";
            sky.TranscriptBox.Text = "Voice test: Test only. Heard “Open Chrome.”. Open Chrome. Nothing ran.\n";
            sky.TranscriptBox.ScrollToEnd();
            panel.UpdateLayout();
            bounds["transcriptBox"] = RectOf(sky.TranscriptBox);
            Snap3x("checked");

            const string cmdText = "Message Sam saying meet at five";
            sky.CommandInput.Text = "";
            Snap3x("type0");
            for (int len = 2; len <= cmdText.Length; len += 2)
            {
                sky.CommandInput.Text = cmdText[..len];
                Snap3x("type" + len);
            }
            sky.CommandInput.Text = cmdText;
            Snap3x("typed");

            sky.Orchestrator.SimulateUtteranceAsync(cmdText).GetAwaiter().GetResult();
            Pump(() => sky.PendingCard.Visibility == Visibility.Visible && sky.ChoiceList.Children.Count >= 2);
            panel.UpdateLayout();
            var secondChoice = sky.ChoiceList.Children.OfType<Button>().Skip(1).First();
            bounds["samChoice2"] = RectOf(secondChoice);
            Snap3x("choose");

            Click(secondChoice);
            Pump(() => sky.PendingApproveButton.Visibility == Visibility.Visible);
            panel.UpdateLayout();
            bounds["approveSend"] = RectOf(sky.PendingApproveButton);
            bounds["cancelSend"] = RectOf(sky.PendingCancelButton);
            bounds["pendingCard"] = RectOf(sky.PendingCard);
            Snap3x("draft");

            Click(sky.PendingCancelButton);
            Pump(() => sky.PendingCard.Visibility != Visibility.Visible);
            panel.UpdateLayout();
            Snap3x("cancel");

            // Local memory in Chat + Watch area locally
            Click(panel.TabChat);
            Click(panel.Clear);
            panel.Input.Text = "Remember that my project is Acorn";
            Click(panel.Send);
            var saveFactBtn = panel.Messages.Children.OfType<WrapPanel>().Last().Children.OfType<Button>().First();
            Click(saveFactBtn);
            panel.Input.Text = "What is my project?";
            Click(panel.Send);
            panel.UpdateLayout();
            bounds["memoryReply"] = RectOf(panel.Messages.Children.OfType<Border>().Last());
            Snap3x("memory");

            Click(panel.Clear);
            var sample = PrivacyChecks.Example("HTTP error 404 Not Found");
            var pic = sample.Picture! with { RefreshArea = _ => Task.FromResult(sample.Picture!) };
            typeof(PanelWindow).GetMethod("SetAttachment", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(panel, [sample with { Picture = pic }]);
            panel.WatchSwitch.IsChecked = true;
            panel.WatchSwitch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            panel.UpdateLayout();
            bounds["watchCard"] = RectOf(panel.AttachmentCard);
            Snap3x("watch");

            // ChatGPT virtual browser + Take screenshot + Review screenshot
            Click(panel.Clear);
            panel.ProviderView.SetBrowserTestsOffline();
            Click(panel.AskGPT);
            panel.UpdateLayout();
            bounds["takeShot"] = RectOf(panel.ProviderView.Capture);
            bounds["attachShot"] = RectOf(panel.ProviderView.Attach);
            Snap3x("chatgpt");

            panel.ProviderView.ReviewScreenshot(PrivacyChecks.Example("Project: Blueberry").Picture!, false);
            panel.ProviderView.Question.Text = "Explain this error";
            panel.UpdateLayout();
            bounds["approveAttach"] = RectOf(panel.ProviderView.ApproveImage);
            Snap3x("review");
            Click(panel.ProviderView.DiscardImage);

            // Settings -> Skydive settings category
            Click(panel.AskLocal);
            Click(panel.TabSettings);
            panel.UpdateLayout();
            var contentRoot = (Visual)panel.SettingsView.Content;
            var offsetY = panel.SkydiveSettingsView.TransformToAncestor(contentRoot).Transform(new Point(0, 0)).Y - 4;
            panel.SettingsView.ScrollToVerticalOffset(Math.Max(0, offsetY));
            panel.UpdateLayout();
            bounds["skydiveSettings"] = RectOf(panel.SkydiveSettingsView);
            bounds["skydiveGoogleBox"] = RectOf(panel.SkydiveSettingsView.SkydiveGoogleSection);
            Snap3x("settings");

            File.WriteAllText(Path.Combine(outputDir, "bounds.json"),
                JsonSerializer.Serialize(bounds, new JsonSerializerOptions { WriteIndented = true }));

            panel.Dispose();
            panel.Close();
        }
        finally
        {
            try { root.Delete(true); } catch { }
        }
    }

    private sealed class FakeHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }
}
