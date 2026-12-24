using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Dot.Capture;
using Dot.Core;
using Dot.Online;
using Graphics = System.Drawing;

namespace Dot;

internal static class PrivacyChecks
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Privacy check failed: " + label);
    }
    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Toggle(CheckBox check, bool state)
    {
        check.IsChecked = state;
        check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }
    static void Call(object instance, string method, params object?[] args) =>
        instance.GetType().GetMethod(method,BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instance,args);
    static void Pump(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_,_) => { if (ready() || DateTime.UtcNow - start > TimeSpan.FromSeconds(3)) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(ready(),"timed out waiting for mocked service");
    }
    internal static LocalAttachment Example(string label="Project: Blueberry")
    {
        using var bitmap = new Graphics.Bitmap(640,320);
        using var graphics = Graphics.Graphics.FromImage(bitmap);
        graphics.Clear(Graphics.Color.White);
        using var font = new Graphics.Font("Segoe UI",22,Graphics.FontStyle.Bold);
        graphics.DrawString(label,font,Graphics.Brushes.Navy,45,52);
        graphics.DrawString("Start time: 4:15 PM",font,Graphics.Brushes.Black,45,130);
        graphics.DrawString("Room: 738",font,Graphics.Brushes.Black,45,207);
        return new LocalAttachment("Screen selection", ScreenPicker.Encode(bitmap));
    }
    sealed class FakeNetwork : HttpMessageHandler
    {
        public int Calls;
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"output":[{"type":"message","content":[{"type":"output_text","text":"take a note from a remote reply"}]}]}""")
            };
        }
    }
    sealed class SlowNetwork : HttpMessageHandler
    {
        internal readonly TaskCompletionSource AllowExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await AllowExit.Task.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    internal static void SignIn(PanelWindow panel, Func<string> url, Action<string> snap)
    {
        Click(panel.TabSettings);
        panel.GoogleSwitch.IsChecked = true;
        Check(!panel.GoogleSetup.IsVisible && panel.GooglePermissions.IsVisible && panel.ConnectButton.IsEnabled && panel.EmailButton.IsEnabled,
            "client import unlocks Google");
        panel.GoogleEmail.Text = "alex@example.test";
        snap("GoogleReady");
        panel.GoogleEmail.Text = "  ";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), Environment.TickCount, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        panel.GoogleEmail.RaiseEvent(enter);
        Check(enter.Handled, "Enter in the email box selects the email route");
        Check(url() == "" && panel.GoogleStatus.Text.Contains("email address"), "blank email does not launch account chooser");
        panel.GoogleEmail.Text = "not-an-address";
        Click(panel.EmailButton);
        Check(url() == "" && panel.GoogleStatus.Text.Contains("email address"), "reject invalid input before opening browser");
        panel.GoogleEmail.Text = "alex@example.test";
        void Review(Button button, bool approve)
        {
            bool reviewed = false;
            panel.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var dialog = Application.Current.Windows.OfType<PrivatePrompt>().Single(w => w.IsVisible);
                var scroll = ((StackPanel)((Border)dialog.Content).Child).Children.OfType<ScrollViewer>().Single();
                string preview = ((TextBlock)scroll.Content).Text;
                reviewed = dialog.Owner == panel && preview.Contains("alex@example.test") == (button == panel.EmailButton)
                    && preview.Contains("accounts.google.com")
                    && preview.Contains("Verified email") && !preview.Contains("Gmail") && !preview.Contains("events");
                dialog.DialogResult = approve;
            }));
            Click(button);
            Check(reviewed, "review shows exact account, destination and access");
        }
        Review(panel.EmailButton, false);
        Review(panel.ConnectButton, false);
        Check(url() == "" && panel.Accounts.Children.Count == 0, "declined review opens no browser");
        Review(panel.ConnectButton, true);
        Check(!panel.GoogleEmail.IsEnabled && !panel.ImportButton.IsEnabled && !panel.ReadServices.IsEnabled &&
            !panel.ConnectButton.IsEnabled && !panel.EmailButton.IsEnabled && panel.CancelLogin.IsVisible, "login freezes inputs");
        var cancelled = url();
        var picker = System.Web.HttpUtility.ParseQueryString(new Uri(cancelled).Query);
        Check(picker["login_hint"] == null && picker["prompt"] == "select_account consent" &&
            picker["scope"] == "openid email", "chooser ignores typed email and uses minimum access");
        Click(panel.CancelLogin);
        Pump(() => panel.GoogleEmail.IsEnabled);
        Check(panel.Accounts.Children.Count == 0 && panel.ConnectButton.IsEnabled && panel.EmailButton.IsEnabled &&
            !panel.CancelLogin.IsVisible && panel.GoogleEmail.Text == "alex@example.test", "cancel restores both routes");
        Review(panel.EmailButton, true);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url()).Query);
        var redirect = new Uri(query["redirect_uri"]!);
        Check(cancelled != url() && query["login_hint"] == "alex@example.test" && query["scope"] == "openid email" &&
            redirect.Host == "127.0.0.1", "reviewed identity-only request");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        var callback = browser.GetAsync(redirect + "?code=fixture&state=" + query["state"]);
        Pump(() => callback.IsCompleted && panel.GoogleEmail.IsEnabled);
        using var response = callback.GetAwaiter().GetResult();
        Check(response.IsSuccessStatusCode && panel.Accounts.Children.Count == 1 && panel.GoogleEmail.Text == "" &&
            panel.GoogleStatus.Text == "Connected alex@example.test · Sign-in only", "Google login confirmation, hint cleared");
        panel.GoogleSwitch.IsChecked = false;
        Click(panel.TabChat);
    }

    internal static void Run(PanelWindow panel, Preferences settings, string folder, Action<string> snap)
    {
        Check(panel.ModeText.Text == "Local" && !panel.ConnectButton.IsEnabled && !panel.EmailButton.IsEnabled &&
            !panel.ImportButton.IsEnabled && !settings.ComputerControl, "startup");
        Click(panel.Clear);
        Click(panel.SoundButton);
        Check(!settings.VoiceEnabled && !panel.Mic.IsVisible && !panel.Speak.IsEnabled, "master mute");
        Check(!Preferences.Load(folder, settings.Secrets).VoiceEnabled, "mute persisted");
        Click(panel.SoundButton);
        Check(settings.VoiceEnabled && !settings.Speak, "speech stays off");

        void Send(string text) { panel.Input.Text = text; Click(panel.Send); }
        void ReviewFirst() => Click((Button)panel.Messages.Children.OfType<WrapPanel>().Last().Children[0]);
        Send("take a note private marker");
        Check(settings.Notes.Count == 0 && !settings.ComputerControl, "disabled by default");
        Click(panel.TabSettings);
        Toggle(panel.ControlSwitch, true);
        Click(panel.TabChat);
        Click(panel.Clear);
        Send("Take a note private marker then remind me to stretch in 40 minutes");
        snap("Workflow");
        Check(settings.Notes.Count == 0, "nothing before confirmation");
        ReviewFirst();
        Check(settings.Notes.Single() == "private marker" && new ScheduleStore(folder).Jobs.Any(j => j.Text == "stretch" && j.Next > DateTime.Now.AddMinutes(35)), "workflow execution");
        Send("in 1 second, take a note due later");
        ReviewFirst();
        Click(panel.Clear);
        var sample = Example();
        int reads = 0;
        Task<ScreenShot> Refresh(CancellationToken ct)
        {
            reads++;
            return Task.FromResult(Example("Error 404 not found").Picture! with { RefreshArea = Refresh });
        }
        var attached = sample with { Picture = sample.Picture! with { RefreshArea = Refresh } };
        Call(panel,"SetAttachment",attached);
        Check(panel.Retake.IsVisible && !panel.Attach.IsVisible, "explicit refresh for screen regions");
        Check(panel.WatchSwitch.IsVisible && panel.WatchSwitch.IsEnabled && panel.WatchSwitch.IsChecked != true, "watch is opt-in and available for a selected area");
        Toggle(panel.WatchSwitch,true);
        Check(panel.AttachmentTitle.Text.Contains("Watching") && panel.WatchSwitch.Content.ToString() == "Pause", "active watch indicator and pause");
        snap("Watching");
        Call(panel,"ChangedWindow");
        Pump(() => panel.AttachmentDetails.Text.Contains("Windows OCR"));
        Check(reads == 1,"one update on foreground event");
        Toggle(panel.WatchSwitch,false);
        Call(panel,"ChangedWindow");
        Check(reads == 1,"no update on pause");
        Check(!panel.AttachmentTitle.Text.Contains("Watching"),"stopped watching");
        panel.Input.Text = "Where will the meeting take place?";
        snap("Screen");
        Click(panel.TabSettings);
        panel.GoogleSwitch.IsChecked = true;
        Check(panel.ModeText.Text == "Google online" && !panel.ControlSwitch.IsEnabled && attached.Picture!.Bytes.All(b => b==0),"access off and image cleared in Google");
        Check(panel.ImportButton.IsEnabled && panel.GoogleSetup.IsVisible && panel.ConnectButton.IsEnabled && panel.EmailButton.IsEnabled &&
            panel.GoogleEmail.IsEnabled && !panel.GoogleEmail.IsUndoEnabled, "first sign-in shows required local setup");
        Check(!panel.Share.IsVisible && panel.PreviewImage.Source == null,"Google blocks sharing");
        snap("GoogleLogin");
        Click(panel.ConnectButton);
        Check(panel.GoogleStatus.Text.Contains("setup") && panel.GoogleSetup.IsVisible, "unconfigured chooser explains setup");
        panel.GoogleEmail.Text = "named@example.test";
        Click(panel.EmailButton);
        Check(panel.GoogleStatus.Text.Contains("setup") && panel.GoogleSetup.IsVisible, "unconfigured email explains setup");
        Click(panel.TabOnline);
        Check(panel.GoogleEmail.Text == "" && !panel.GoogleEmail.IsEnabled, "leaving Google clears the email hint");
        var page = panel.OnlineView;
        var secrets = settings.Secrets as FakeSecretStore ?? throw new Exception("UI tests require isolated credentials.");
        void RemoveSavedKey(bool approve, string method = "Forget")
        {
            bool prompted = false;
            page.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var dialog = Application.Current.Windows.OfType<PrivatePrompt>().Single(p => p.IsVisible);
                prompted = dialog.Owner == panel && dialog.Title == "Remove API key";
                dialog.DialogResult = approve;
            }));
            Call(page,method,page,new RoutedEventArgs());
            Check(prompted, "key removal requires confirmation");
        }
        var network = new FakeNetwork();
        page.Service.Dispose();
        page.Service = new TextProvider(network);
        Check(!panel.GoogleSwitch.IsChecked!.Value && page.IsVisible && panel.ModeText.Text == "Online", "online disables Google");
        snap("Online");
        Check(page.Draft.Text.Length == 0, "no chat transfer");
        page.Secret.Password = "mock-key-for-unit-tests";
        page.Remember.IsChecked = true;
        Call(page,"Apply", page,new RoutedEventArgs());
        Check(secrets.Values.Values.Single() == "mock-key-for-unit-tests" &&
            !CredentialChecks.ClearMetadata(Path.Combine(folder,"preferences.dat")).Contains("mock-key"), "only key reference in preferences");
        page.Draft.Text = "Explain a solar eclipse in one sentence.";
        Click(page.ReviewButton);
        Check(network.Calls == 0 && page.Pending?.Text == page.Draft.Text, "review without transmission");
        snap("Confirm");
        Call(page,"Back", page,new RoutedEventArgs());
        Click(page.ConfirmButton);
        Check(network.Calls == 0, "cancelled review cannot send");
        Click(page.ReviewButton);
        Click(page.ConfirmButton);
        Pump(() => page.Draft.IsEnabled);
        Check(network.Calls == 1 && network.Body.Contains("eclipse") && !network.Body.Contains("marker") && !network.Body.Contains("meeting"), "explicit online text only");
        Check(settings.Notes.Count == 1,"provider output inert");
        RemoveSavedKey(false);
        Check(settings.ReadProviderKey("OpenAI") == "mock-key-for-unit-tests", "cancel forget preserves key");
        page.Remember.IsChecked = false;
        RemoveSavedKey(false, "Apply");
        Check(settings.ReadProviderKey("OpenAI") == "mock-key-for-unit-tests", "cancel unchecking remember preserves key");
        page.Initialize(settings, () => throw new IOException("Simulated save failure"));
        RemoveSavedKey(true);
        Check(settings.ReadProviderKey("OpenAI") == "mock-key-for-unit-tests" && page.Status.Text.Contains("Previous settings"), "key removal failure restores previous credential");
        page.Initialize(settings, () => settings.Save(folder));
        page.Service.Dispose();
        var slow = new SlowNetwork();
        page.Service = new TextProvider(slow);
        page.Draft.Text = "Test disconnect";
        Click(page.ReviewButton);
        Click(page.ConfirmButton);
        Click(panel.TabChat);
        Check(page.IsSending && panel.ModeText.Text == "Disconnecting" && !panel.Share.IsVisible, "no control before provider cancellation");
        slow.AllowExit.SetResult();
        Pump(() => !page.IsSending);
        Check(panel.Share.IsVisible && panel.ModeText.Text == "Local","access returns after cancellation");
        Click(panel.TabOnline);
        RemoveSavedKey(true);
        Check(!Preferences.Load(folder,secrets).ProviderKeyIds.Any() && secrets.Values.Count == 0,"forget key");
        var workflow = new ScheduleStore(folder).Jobs.Single(j=>j.Action == "workflow");
        if (workflow.Next > DateTime.Now) Thread.Sleep(workflow.Next - DateTime.Now + TimeSpan.FromMilliseconds(50));
        Call(panel,"Tick",null,EventArgs.Empty);
        Check(settings.Notes.Count == 1 && new ScheduleStore(folder).Jobs.Any(j => j.Id == workflow.Id), "workflow remains queued online");
        Click(panel.TabChat);
        Call(panel,"Tick",null,EventArgs.Empty);
        Check(settings.Notes.Count == 2 && !new ScheduleStore(folder).Jobs.Any(j => j.Id == workflow.Id), "resume locally once");
        Click(panel.Clear);
        var file = Path.Combine(folder,"sample.md");
        File.WriteAllText(file,"Synthetic note for testing.");
        var note = LocalAttachment.FromFile(file);
        Check(note.Text == File.ReadAllText(file), "local text");
        Call(panel,"SetAttachment",note);
        Click(panel.Detach);
        Check(!panel.AttachmentCard.IsVisible && !page.IsVisible && panel.ModeText.Text == "Local","remove attachment");
        Click(panel.Clear);
    }
}
