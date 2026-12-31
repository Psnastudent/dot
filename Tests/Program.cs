using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dot;
using Dot.Assistant;
using Dot.Core;
using Dot.Google;
using Dot.Online;
using Dot.Capture;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--voice-samples", var folder])
            {
                NaturalVoiceChecks.Render(folder);
                return 0;
            }
            if (args is ["--control-probe"] or ["--control-fixture"]) return ControlBoundaryChecks.Run(args[0]);
            if (args.Contains("--capture-probe"))
            {
                new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                PrivateCaptureProbe.Run();
                return 0;
            }
            if (args.FirstOrDefault(a => a.StartsWith("--walkthrough-panels=")) is string panelArg)
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                WalkthroughCapture.Run(panelArg["--walkthrough-panels=".Length..]);
                return 0;
            }
            if (args.Contains("--skydive-panel"))
            {
                UI(args.FirstOrDefault(s => !s.StartsWith("--")), false, false, null, skydiveOnly: true);
                return 0;
            }
            CoreChecks.Run();
            Console.WriteLine("PASS schedule, persistence, time parser");
            PcVitalsChecks.Run();
            NotificationCountChecks.Run();
            BriefingRequestChecks.Run();
            WakeChecks.Run();
            Console.WriteLine("PASS Vosk model, wake confidence, near matches and silence");
            if (args.FirstOrDefault(a => a.StartsWith("--benchmark=")) is string option)
                WakeChecks.Benchmark(option["--benchmark=".Length..]);
            WorkflowChecks.Run();
            LocalToolsChecks.Run();
            VoiceAppChecks.Run();
            LocalRecognitionChecks.Run();
            ScreenChecks.Run();
            ScreenSafetyChecks.Run();
            var errorImage = PrivacyChecks.Example("Error 404 file not found");
            var text = Task.Run(() => LocalOcr.ReadAsync(errorImage.Picture!.Bytes, default)).GetAwaiter().GetResult();
            Verify(text.Contains("404") && !LocalOcr.UseVision(text,"What is this error?") &&
                LocalOcr.UseVision("","What is this error?") && LocalOcr.UseVision(text,"What colour is the icon?"),
                "Windows OCR text first, visual fallback");
            Verify(LocalOcr.Sensitive("Enter your password") && LocalOcr.Sensitive("Private browsing") && !LocalOcr.Sensitive(text),"sensitive screen text");
            Console.WriteLine("PASS Windows OCR reads synthetic error 404, text and image routing");
            Console.WriteLine("PASS local workflow parsing, screen bounds and synthetic image encoding");
            Task.Run(OnlineChecks.RunAsync).GetAwaiter().GetResult();
            Console.WriteLine("PASS provider destinations, request payloads, errors, cancellation");
            Task.Run(AiChecks.RunAsync).GetAwaiter().GetResult();
            Console.WriteLine("PASS local model filtering, streaming, cancellation");
            Task.Run(GoogleChecks.RunAsync).GetAwaiter().GetResult();
            Task.Run(GoogleWriteChecks.RunAsync).GetAwaiter().GetResult();
            Console.WriteLine("PASS simulated Google grants, approval, cancellation, mail and calendar payloads");
            Console.WriteLine("PASS simulated Google OAuth, two accounts, queries, briefing");
            Parser();
            Console.WriteLine("PASS language commands and proposal validation");
            SkydiveChecks.Run();
            SkydiveVoiceUpgradeChecks.Run();
            ActionPolicyChecks.Run();
            ControlBoundaryChecks.RunDisplayChanges();
            SkydiveAcceptanceChecks.Run();
            PlanInterruptionChecks.Run();
            ConversationChecks.Run();
            AudioPipelineChecks.Run();
            TamilVoiceChecks.Run();
            NaturalVoiceChecks.Run();
            ReviewedImageChecks.Run();
            ComposerIdentityChecks.Run();
            SkydiveWatchChecks.Run();
            Console.WriteLine("PASS reviewed provider images, session-only Google verification, local window watch");
            UI(args.FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--live"),args.Contains("--ocr-live") || args.Contains("--live"),
                args.FirstOrDefault(a => a.StartsWith("--model="))?[8..], themePairs: args.Contains("--theme-pairs"));
            Console.WriteLine("PASS Windows controls, rendering, end-to-end scheduled reminder");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    static void Verify(bool ok, string note)
    {
        if (!ok) throw new Exception("Failed: " + note);
    }

    static void Parser()
    {
        DateTime now = new(2026,12,14,16,30,0);
        Plan? Read(string phrase) => Requests.Parse(phrase, now, "*");
        Verify(Read("Remind me to stretch in 20 minutes") == new Plan("reminder", "stretch", "", now.AddMinutes(20)), "relative reminder");
        Verify(Read("remind me every weekday at 9 am to check orders") == new Plan("reminder", "check orders", "", now.Date.AddDays(1).AddHours(9), "weekdays"), "weekday reminder");
        Verify(Read("Remind me tomorrow at 3 PM to call mom.")?.Text == "call mom", "time before text");
        Verify(Read("Every day at 8 am, give me a briefing")?.Repeat == "daily", "recurring briefing");
        Verify(Read("Open Notepad and Calculator every weekday at 9 am")?.Text == "Notepad, Calculator", "open group");
        Verify(Read("Remind me to buy milk")?.Action == "clarify", "missing time");
        Verify(Read("Remind me to buy 3 apples")?.Action == "clarify", "number in reminder text");
        Verify(Read("Give me my Google briefing")?.Action == "briefing", "briefing");
        Verify(Read("Show my calendar")?.Action == "calendar", "calendar");
        Verify(Read("show me my pending tasks")?.Action == "tasks", "tasks");
        Verify(Read("Search Gmail for invoices")?.Text == "invoices", "gmail");
        Verify(Read("Search Drive for notes")?.Action == "drive", "drive");
        Verify(Read("emails from Alex")?.Text == "from:Alex", "sender filter");
        Verify(Read("Email Alex about lunch") == null && Read("Drive home") == null, "avoid accidental searches");
        Verify(Read("explain how rainbows form") == null, "conversation");
        Verify(Requests.Intent("Give me a six word sentence about the ocean.") == null, "chat cannot propose apps");
        Verify(Requests.Intent("I need a nudge to collect the package at 9 am tomorrow.") == "reminder", "extract reminder");
        Verify(Read("Ask Dot for a story every friday at 7 pm")?.Action == "ai", "AI routine");
        Verify(Read("open unknown.exe") == null, "no arbitrary program");
        Verify(Requests.Proposal("""{"action":"reminder","text":"stretch","when":"in 20 minutes"}""", now, "*")?.Next == now.AddMinutes(20), "valid model output");
        foreach (var bad in new[] { """{"action":"open","text":"unknown.exe"}""", """{"action":"send","text":"something"}""",
            """{"action":"reminder","text":"call"}""", """{"action":"open","text":"Notepad, unknown"}""", """{"action":"reminder","when":"yesterday"}""" })
            Verify(Requests.Proposal(bad, now, "*") == null, bad);
    }

    static void UI(string? snapshots, bool live, bool liveOcr, string? model, bool skydiveOnly = false, bool themePairs = false)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var root = Directory.CreateTempSubdirectory("DotUiTests");
        try
        {
            CredentialChecks.Run();
            var prefs = Preferences.Load(root.FullName, new FakeSecretStore());
            MemoryChecks.Run(root.FullName);
            Console.WriteLine("PASS encrypted SQLite memory, sensitive data checks, search, edits and deletion");
            var schedule = new ScheduleStore(root.FullName);
            schedule.Add("reminder","Test reminder","",DateTime.Now.AddSeconds(-2),"once");
            string signInUrl = "";
            var googleStub = new GoogleWriteChecks.FakeGoogle();
            using var googleHttp = new System.Net.Http.HttpClient(googleStub);
            var google = new GoogleService(root.FullName, googleHttp, url => signInUrl = url, prefs.Secrets);
            var openedApps = new System.Collections.Generic.List<string>();
            using var panel = new PanelWindow(root.FullName, prefs, google, name =>
            {
                openedApps.Add(name);
                return "Opened " + name + ".";
            });
            panel.ShowActivated = false;
            panel.Topmost = false;
            panel.Left = -10000;
            panel.Top = -10000;
            panel.Show();
            WindowPrivacyChecks.Run(panel);
            Console.WriteLine("PASS orb feedback, panel opening, rapid hide and return to rest");
            PickerChecks.Run(panel,root.FullName);
            Console.WriteLine("PASS Windows taskbar styles and screen capture exclusion");
            void Snap(string name)
            {
                if (!themePairs || snapshots == null) { Render(panel, name); return; }
                try
                {
                    app.RefreshAppearance(false);
                    Render(panel, name + "-Light");
                    app.RefreshAppearance(true);
                    Render(panel, name + "-Dark");
                }
                finally { app.RefreshAppearance(); }
            }
            void Render(Window window, string name)
            {
                window.UpdateLayout();
                if (snapshots == null) return;
                Directory.CreateDirectory(snapshots);
                var surface = new RenderTargetBitmap((int)(window.Width * 1.5), (int)(window.Height * 1.5), 144,144,PixelFormats.Pbgra32);
                surface.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(surface));
                using var stream = File.Create(Path.Combine(snapshots, name + ".png"));
                encoder.Save(stream);
            }
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AppearanceChecks.Run(panel, prefs, root.FullName, Render);
            if (skydiveOnly)
            {
                SkydiveUpgradeChecks.Run(panel, Snap);
                panel.Close();
                return;
            }
            void Call(string method, params object?[] input) =>
                typeof(PanelWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, input);
            Snap("Welcome");
            Call("SetListening",true);
            panel.Height = 376;
            panel.Width = 354;
            Snap("Listening");
            Call("SetListening",false);
            panel.Height = 652;
            panel.Width = 426;
            panel.Input.Text = "Remind me to stretch in 20 minutes";
            Click(panel.Send);
            Snap("Proposal");
            var bubble = panel.Messages.Children.OfType<Border>().First();
            Verify(bubble.Child is TextBox own && own.SelectionBrush != bubble.Background, "visible text selection in own messages");
            Verify(panel.Messages.Children.OfType<WrapPanel>().Any(), "confirm controls");
            Click((Button)panel.Messages.Children.OfType<WrapPanel>().Last().Children[0]);
            Call("Tick", null, EventArgs.Empty);
            Verify(prefs.History.Single().Result == "Test reminder", "due reminder");
            Verify(Preferences.Load(root.FullName).History.Single().Result == "Test reminder", "saved activity");
            Verify(new ScheduleStore(root.FullName).Jobs.Single().Text == "stretch", "review and save");
            Click(panel.TabJobs);
            Snap("Routines");
            BriefingChecks.Panel(panel, prefs, Snap);
            Call("EditRoutine", null, new RoutedEventArgs());
            panel.ActionPicker.SelectedValue = "ai";
            panel.Payload.Text = "Suggest a 10-minute writing exercise";
            Snap("Editor");
            Call("SaveRoutine", null, new RoutedEventArgs());
            Verify(new ScheduleStore(root.FullName).Jobs.Count == 2, "form created routine");
            Click(panel.TabSettings);
            Snap("Settings");
            Verify(panel.FindName("TrialButton") is Button trial && !trial.IsEnabled, "wake test needs explicit microphone opt-in");
            Verify(!prefs.WakeWord,"no background microphone at startup");
            Click(panel.TabChat);
            Click(panel.Clear);
            Verify(panel.FindName("TabTools") == null && panel.FindName("TabOnline") == null &&
                panel.FindName("ToolsView") == null && panel.FindName("OnlineView") == null,
                "Tools and Online pages removed");
            panel.Input.Text = "Remember that my project is Acorn";
            Click(panel.Send);
            Verify(panel.Messages.Children.OfType<WrapPanel>().Any(), "facts require review before saving");
            Click((Button)panel.Messages.Children.OfType<WrapPanel>().Last().Children[0]);
            Click(panel.Clear);
            panel.Input.Text = "Show my memories";
            Click(panel.Send);
            Verify(panel.Messages.Children.OfType<Border>().Last().Child is TextBox mem && mem.Text.Contains("Acorn"), "list saved facts in chat");
            Click(panel.Clear);
            Click(panel.TabChat);
            using (var restarted = new PanelWindow(root.FullName,Preferences.Load(root.FullName,prefs.Secrets)))
            {
                restarted.Input.Text = "What is my project?";
                Click(restarted.Send);
                Verify(restarted.Messages.Children.OfType<Border>().Last().Child is TextBox b && b.Text.Contains("Acorn"), "recall after restart");
                restarted.Dispose();
                restarted.Close();
            }
            Click(panel.Clear);
            panel.Input.Text = "Show my calendar";
            Click(panel.Send);
            Snap("Google");
            PrivacyChecks.Run(panel, prefs, root.FullName, Snap);
            VoiceAppChecks.CheckPanel(panel, openedApps, prefs, root.FullName, Snap);
            Verify(signInUrl == "" && googleStub.Calls == 0, "no browser or Google requests without setup");
            Console.WriteLine("PASS access gates, paused jobs, voice toggle, workflow confirmation and attachment isolation");
            string clientPath = Path.Combine(root.FullName, "desktop.json");
            File.WriteAllText(clientPath, """{"installed":{"client_id":"gui.apps.googleusercontent.com","client_secret":"fixture"}}""");
            google.ImportClient(clientPath);
            Call("RefreshAccounts");
            PrivacyChecks.SignIn(panel, () => signInUrl, Snap);
            Verify(googleStub.Calls == 2 && googleStub.Writes == 0, "only token exchange and identity request");
            Console.WriteLine("PASS Google chooser, email prefill, approval, cancellation and sign-in only");
            SkydiveChecks.CheckPanel(panel, prefs, google, () => signInUrl, Snap);
            SkydiveWatchChecks.CheckQueuedQuestion(panel.SkydiveView.Orchestrator);
            ConversationRoutingChecks.Run(root.FullName);
            SkydiveUpgradeChecks.Run(panel, Snap);
            DrawingChecks.Run();
            LiveNotesChecks.Run();
            GeminiLiveChecks.Run();
            DocumentToolChecks.Run();
            LocalDeskChecks.Run();
            ProviderBrowserChecks.Run();
            googleStub.ProfileEmail = "testfixture@gmail.com";
            ComposerChecks.Run(panel, Snap, () => signInUrl);
            Verify(googleStub.Writes == 0, "verifying Watch identity does not send mail or create events");
            Console.WriteLine("PASS provider login panels, image approval, sign-out gate and cleanup");
            if (liveOcr)
            {
                var sample = PrivacyChecks.Example("HTTP error 404 Not Found");
                var pic = sample.Picture! with { RefreshArea = _ => Task.FromResult(sample.Picture!) };
                var text = Task.Run(() => LocalOcr.ReadAsync(pic.Bytes,default)).GetAwaiter().GetResult();
                Call("SetAttachment",new LocalAttachment("Screen selection",pic,text));
                panel.Input.Text = "What is this error?";
                prefs.Model = model ?? "qwen3.5:0.8b";
                var elapsed = Stopwatch.StartNew();
                Click(panel.Send);
                var pump = new DispatcherFrame();
                var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                poll.Tick += (_,_) => { if (panel.Mic.IsEnabled || elapsed.Elapsed.TotalSeconds > 130) pump.Continue = false; };
                poll.Start();
                Dispatcher.PushFrame(pump);
                poll.Stop();
                var answer = ((TextBox)panel.Messages.Children.OfType<Border>().Last().Child).Text;
                Console.WriteLine($"Local OCR reply {elapsed.Elapsed.TotalSeconds:0.0}s · {answer}");
                Snap("ErrorAnswer");
                Verify(panel.Mic.IsEnabled && answer.Contains("404") && answer.Length > 48 && !panel.Messages.Children.OfType<WrapPanel>().Any(),"local OCR error explanation");
                Click(panel.Clear);
            }
            if (live)
            {
                if (model != null) prefs.Model = model;
                Click(panel.Clear);
                panel.Input.Text = "Describe the ocean in one short sentence.";
                var watch = Stopwatch.StartNew();
                Click(panel.Send);
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                timer.Tick += (_, _) => { if (panel.Mic.IsEnabled || watch.Elapsed.TotalSeconds > 130) frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                var reply = ((TextBox)panel.Messages.Children.OfType<Border>().Last().Child).Text;
                Console.WriteLine($"Live local AI {prefs.Model}, {watch.Elapsed.TotalSeconds:0.0} s. {reply}");
                Verify(panel.Mic.IsEnabled && !panel.Messages.Children.OfType<WrapPanel>().Any() && reply.Length > 5 && reply != "Stopped.", "local chat");
                Snap("Reply");
                Click(panel.Clear);
                panel.Input.Text = "I need a nudge to collect the package at 9 am tomorrow.";
                watch.Restart();
                Click(panel.Send);
                frame = new DispatcherFrame();
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                var proposal = ((TextBox)panel.Messages.Children.OfType<Border>().Last().Child).Text;
                Console.WriteLine($"Live local action {prefs.Model}, {watch.Elapsed.TotalSeconds:0.0} s. {proposal}");
                Snap("LiveProposal");
                Verify(panel.Mic.IsEnabled && proposal.Contains("package", StringComparison.OrdinalIgnoreCase)
                    && proposal.Contains("Reminder") && proposal.Contains("9:00") && panel.Messages.Children.OfType<WrapPanel>().Any(), "local reminder");
                Click(panel.Clear);
                Call("SetAttachment", PrivacyChecks.Example());
                panel.Input.Text = "What is the project name shown in this image? Answer with the name alone.";
                watch.Restart();
                Click(panel.Send);
                frame = new DispatcherFrame();
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                var answer = ((TextBox)panel.Messages.Children.OfType<Border>().Last().Child).Text;
                Console.WriteLine($"Live vision {watch.Elapsed.TotalSeconds:0.0} s. {answer}");
                Snap("VisionAnswer");
                Verify(panel.Mic.IsEnabled && answer.Contains("Blueberry", StringComparison.OrdinalIgnoreCase) && !panel.Messages.Children.OfType<WrapPanel>().Any(), "vision answer");
            }
            panel.Close();
            panel.Dispose();
        }
        finally
        {
            root.Delete(true);
            app.Shutdown();
        }
    }
}
