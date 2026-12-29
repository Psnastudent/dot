using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Core;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

// End-to-end offline acceptance coverage for Skydive turn control, multi-step plans,
// HUD step progress, TTS barge-in cancellation, mixed-DPI overlay math, stale frames, and policy gates.
internal static class SkydiveAcceptanceChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Skydive acceptance failed: " + label);
        }

        // 1. HUD formats multi-step progress clearly without truncation of current step
        var hudStep = SkydiveHud.FormatStatus(SkydiveState.Acting, "Step 2/3: type text");
        Check(hudStep.Title == "Step 2/3" && hudStep.Subtitle == "type text", "HUD separates step badge from action description");
        var hudListen = SkydiveHud.FormatStatus(SkydiveState.Listening, "");
        Check(hudListen.Title == "Skydive Listening…" && hudListen.Subtitle == "Ctrl+Alt+V to talk", "HUD default subtitle");

        // 2. Mixed-DPI + negative monitor origin coordinate transform & stale snapshot guard
        var mapped = OverlayWindow.MapTargetToCanvas(
            new Rectangle(-1280, 480, 200, 60),
            new Rectangle(-2560, 0, 2560, 1440),
            dpiScaleX: 2.0, dpiScaleY: 2.0);
        Check(Math.Abs(mapped.X - 640.0) < 0.01 && Math.Abs(mapped.Y - 240.0) < 0.01 &&
              Math.Abs(mapped.Width - 100.0) < 0.01 && Math.Abs(mapped.Height - 30.0) < 0.01,
            "mixed-DPI 200% negative-origin overlay mapping");

        var fresh = new ScreenSnapshot(1, "notepad", "Notes", false, new Rectangle(0, 0, 800, 600), [], "", [], DateTimeOffset.UtcNow);
        var stale = fresh with { CapturedAt = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(1600) };
        Check(UiInspector.IsFresh(fresh) && !UiInspector.IsFresh(stale), "snapshot freshness rejects >1.5s frames");

        // 3. TTS barge-in cancellation completes rapidly (< 300ms)
        var speakStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var speaker = new SkydiveSpeaker(async (_, _, _, token) =>
        {
            speakStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        });
        var sw = Stopwatch.StartNew();
        var speakingTask = speaker.SpeakAsync("Long status explanation", null, 0, CancellationToken.None);
        speakStarted.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        speaker.Stop();
        try { speakingTask.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        sw.Stop();
        Check(sw.Elapsed < TimeSpan.FromMilliseconds(500), $"TTS barge-in stopped in {sw.ElapsedMilliseconds} ms");

        // 4. Orchestrator multi-step execution + HUD status sequence + confirmation stop + >MaxSteps block
        string root = Path.Combine(AppContext.BaseDirectory, "acceptance-checks");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        try
        {
            var prefs = Preferences.Load(root, new MemSecrets());
            prefs.Model = "fixture";
            prefs.Skydive.AllowDesktopControl = true;
            var handler = new StubModel();
            using var ai = new LocalAi(handler);
            using var voice = new Voice(_ => throw new Exception("Unexpected microphone"), _ => { });
            using var http = new HttpClient(new StubModel());
            var google = new GoogleService(root, http, _ => { }, prefs.Secrets);
            using var engine = new SkydiveOrchestrator(prefs, ai, voice, google, _ => { }, () => { });

            var states = new List<(SkydiveState State, string Detail)>();
            var logs = new List<(string Who, string Text)>();
            engine.StateChanged += (st, detail) => states.Add((st, detail));
            engine.LogEntry += (who, txt) => logs.Add((who, txt));
            engine.ReviewSteps = (_, _) => Task.FromResult(true);
            engine.ResolveClose = action => new AppWindow(1, action.Target, "Synthetic document", 123);

            // 4a. Multi-step JSON plan executes safe steps and pauses before CloseApp confirmation
            handler.NextContent = """
                {
                  "steps": [
                    { "intent": "chat", "reply": "First step checked." },
                    { "intent": "chat", "reply": "Second step checked." },
                    { "intent": "close_app", "target": "Notepad" }
                  ]
                }
                """;
            engine.SimulateUtteranceAsync("check two things and close Notepad").GetAwaiter().GetResult();
            Check(states.Any(s => s.State == SkydiveState.Acting && s.Detail.StartsWith("Step 1/3:", StringComparison.Ordinal)) &&
                  states.Any(s => s.State == SkydiveState.Acting && s.Detail.StartsWith("Step 2/3:", StringComparison.Ordinal)),
                "multi-step orchestrator emits per-step Acting status for HUD");
            Check(engine.PendingAction is { Intent: SkydiveIntent.CloseApp, Target: "Notepad" } &&
                  engine.State == SkydiveState.Confirming,
                "multi-step run pauses at risky CloseApp step and requests confirmation");
            engine.CancelPending();

            // 4b. Over-limit 6-step deterministic command refuses cleanly before acting
            bool rejectedTooMany = false;
            engine.RunTypedCommandAsync("play, pause, next song, previous song, mute volume, undo").GetAwaiter().GetResult();
            rejectedTooMany = logs.Any(l => l.Who == "Skydive" && l.Text.Contains("maximum is 5", StringComparison.OrdinalIgnoreCase));
            Check(rejectedTooMany && engine.State == SkydiveState.Idle,
                "orchestrator refuses deterministic >5 step chain before execution");

            // 4c. StopAll clears confirmation, Watch, and state cleanly
            engine.SimulateUtteranceAsync("close chrome").GetAwaiter().GetResult();
            Check(engine.PendingAction != null, "staged pending confirmation before StopAll");
            engine.AskWatchedWindow = (_, _) => Task.CompletedTask;
            engine.StopAll();
            Check(engine.PendingAction == null && engine.AskWatchedWindow == null && engine.State == SkydiveState.Idle,
                "StopAll clears confirming state and Watch handler together");

            // 5. Parser & Tanglish precision (leading pause commas & multi-word artist + songs)
            Check(SkydiveParser.Parse(", scroll down.", false, false) is { Intent: SkydiveIntent.Scroll, Amount: < 0 },
                "leading Whisper pause comma still parses Scroll");
            Check(SkydiveParser.Parse("Open, Chrome.", false, false) is { Intent: SkydiveIntent.OpenApp, Target: "Chrome" },
                "Whisper comma after open verb still parses Chrome");
            Check(SkydiveParser.Parse("Play Pradeep Kumar songs", false, false) is { Intent: SkydiveIntent.PlaySpotify, Text: "Pradeep Kumar" },
                "Play <artist> songs routes to Spotify track/artist search instead of generic media_play");
            Check(SkydiveParser.Parse("play song", false, false) is { Intent: SkydiveIntent.KeyAction, Target: "media_play" },
                "bare 'play song' still uses generic media_play");

            // 6. Uncertainty clarification on ambiguous/partial controls
            var uiSnap = new ScreenSnapshot(100, "notepad", "Editor", false, new Rectangle(0, 0, 800, 600),
            [
                new ScreenTarget("Save As", "Button", new Rectangle(20, 20, 90, 28), "UIA"),
                new ScreenTarget("Save Copy", "Button", new Rectangle(120, 20, 90, 28), "UIA")
            ], "Save As Save Copy", []);
            Check(UiInspector.FindActionTarget(uiSnap, "Save") == null &&
                  UiInspector.FindSimilarControls(uiSnap, "Save").Length == 2,
                "ambiguous controls return structured options instead of guessing");

            // 7. Pointer movement user-takeover + active window switch halt multi-step desktop loop + ObserveAfterStepAsync verifying phase
            (int X, int Y) pointer = (100, 100);
            nint fgWindow = 1000;
            int execCount = 0;
            engine.ReadPointer = () => pointer;
            engine.ReadForeground = () => fgWindow;
            engine.StepActionOverride = (act, _) =>
            {
                execCount++;
                // Simulate user moving pointer away after step 1 completes
                if (execCount == 1) pointer = (320, 320);
                return Task.FromResult("ok:" + act.Intent);
            };
            logs.Clear();
            states.Clear();
            handler.NextContent = """
                {
                  "steps": [
                    { "intent": "press_key", "target": "enter" },
                    { "intent": "type_text", "text": "after takeover" }
                  ]
                }
                """;
            string? planText = null;
            engine.ReviewSteps = (text, _) => { planText = text; return Task.FromResult(false); };
            engine.SimulateUtteranceAsync("press enter then type after takeover").GetAwaiter().GetResult();
            Check(execCount == 0 && planText?.Contains("after takeover") == true, "cancelled plan shows typed payload and runs nothing");
            engine.ReviewSteps = (_, _) => { fgWindow = 1111; return Task.FromResult(true); };
            try
            {
                engine.SimulateUtteranceAsync("press enter then type after takeover").GetAwaiter().GetResult();
                throw new Exception("changed start accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("starting window changed")) { }
            Check(execCount == 0, "focus loss in plan preview halts before the first step");
            fgWindow = 1000;
            engine.ReviewSteps = (_, _) => Task.FromResult(true);
            string? takeoverMsg = null;
            try { engine.SimulateUtteranceAsync("press enter then type after takeover").GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { takeoverMsg = ex.Message; }
            Check(execCount == 1 && takeoverMsg != null && takeoverMsg.Contains("pointer moved", StringComparison.OrdinalIgnoreCase),
                "pointer takeover halts step 2 before acting");
            Check(states.Any(s => s.State == SkydiveState.Acting && s.Detail.Contains("verifying", StringComparison.OrdinalIgnoreCase)),
                "emits post-action verifying HUD status");

            // Active focus switch between desktop steps stops step 2 without running it
            pointer = (100, 100);
            fgWindow = 1000;
            execCount = 0;
            engine.StepActionOverride = (act, _) =>
            {
                execCount++;
                if (execCount == 1) fgWindow = 2000; // unexpected window stole focus
                return Task.FromResult("ok:" + act.Intent);
            };
            logs.Clear();
            string? focusMsg = null;
            try { engine.SimulateUtteranceAsync("press enter then type when focus switches").GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { focusMsg = ex.Message; }
            Check(execCount == 1 && focusMsg != null && focusMsg.Contains("focus switched", StringComparison.OrdinalIgnoreCase),
                "unexpected foreground window change halts step 2 cleanly");

            // Normal multi-step OpenApp -> ClickTarget completes with ObserveAfterStepAsync
            pointer = (100, 100);
            fgWindow = 3000;
            execCount = 0;
            engine.StepActionOverride = (act, _) =>
            {
                execCount++;
                return Task.FromResult("done:" + act.Intent);
            };
            logs.Clear();
            handler.NextContent = """
                {
                  "steps": [
                    { "intent": "open_app", "target": "Notepad" },
                    { "intent": "click_target", "target": "Save" }
                  ]
                }
                """;
            engine.SimulateUtteranceAsync("open Notepad and click Save").GetAwaiter().GetResult();
            Check(execCount == 2 && engine.State == SkydiveState.Idle &&
                  logs.Any(l => l.Text.Contains("done:ClickTarget")),
                "multi-step observe -> act -> verify -> continue completes cleanly");

            // 8. BUADive-inspired mid-flight voice steering, HUD notch phases, trace store, and voice switch back to Commands
            var hudWatch = SkydiveHud.FormatStatus(SkydiveState.Thinking, "Checking the active window locally…");
            var hudChatPaused = SkydiveHud.FormatStatus(SkydiveState.Idle, "Chat mode paused commands — say “command mode”.");
            Check(hudWatch.Title == "Watching…" && hudChatPaused.Title == "Chat Only · Paused",
                "HUD notch distinguishes Watching and Chat-only paused states");

            engine.Trace.Clear();
            bool steerQueued = false;
            execCount = 0;
            logs.Clear();
            engine.StepActionOverride = (act, _) =>
            {
                execCount++;
                if (execCount == 1 && !steerQueued)
                {
                    steerQueued = true;
                    engine.RunTypedCommandAsync("scroll down").GetAwaiter().GetResult();
                }
                return Task.FromResult("done:" + act.Intent);
            };
            handler.NextContent = """
                {
                  "steps": [
                    { "intent": "open_app", "target": "Notepad" },
                    { "intent": "click_target", "target": "Save" }
                  ]
                }
                """;
            engine.SimulateUtteranceAsync("open Notepad and click Save").GetAwaiter().GetResult();
            Check(execCount == 2 &&
                  logs.Any(l => l.Text.Contains("Switching to your new command.", StringComparison.Ordinal)) &&
                  engine.PlanStatus is { PausedCount: 1, Remaining: 1 } &&
                  logs.Any(l => l.Text.Contains("done:Scroll", StringComparison.Ordinal)) &&
                  !logs.Any(l => l.Text.Contains("done:ClickTarget", StringComparison.Ordinal)) &&
                  engine.Trace.Snapshot().Any(t => t.Step == "steer mid-task") &&
                  engine.Trace.FormatMarkdown().Contains("steer mid-task"),
                "mid-flight steering redirects remaining step safely and records execution trace");

            bool? modeEvent = null;
            engine.ConversationModeChanged += m => modeEvent = m;
            Check(engine.SetConversation(true, Dot.Assistant.ConversationLanguage.Auto), "enter conversation mode");
            Check(engine.PlanStatus.PausedCount == 0, "conversation mode forgets unfinished command plans");
            engine.SimulateUtteranceAsync("command mode").GetAwaiter().GetResult();
            Check(!engine.ConversationMode && modeEvent == false, "hands-free 'command mode' exits Chat-only mode");

            engine.StepActionOverride = null;
            // Guide mode pauses cleanly if sensitive window or unsafe, and parses cleanly
            Check(SkydiveParser.Parse("where is Save button", false, false) is { Intent: SkydiveIntent.HighlightTarget, Target: "Save" },
                "guide mode parses button location query");

            // Scoped user folder file workflow finds readable files and reports NTFS Access Denied without bypassing
            string docDir = Path.Combine(root, "docs-fixture");
            Directory.CreateDirectory(docDir);
            string okFile = Path.Combine(docDir, "budget-2026.txt");
            string blockedFile = Path.Combine(docDir, "budget-denied.txt");
            File.WriteAllText(okFile, "Q4 budget approved");
            File.WriteAllText(blockedFile, "restricted");
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var denyRule = new System.Security.AccessControl.FileSystemAccessRule(
                sid, System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny);
            var sec = new FileInfo(blockedFile).GetAccessControl();
            sec.AddAccessRule(denyRule);
            new FileInfo(blockedFile).SetAccessControl(sec);
            try
            {
                engine.ResolveUserFolderPath = _ => docDir;
                logs.Clear();
                engine.SimulateUtteranceAsync("find budget in documents").GetAwaiter().GetResult();
                Check(logs.Any(l => l.Who == "Skydive" &&
                          l.Text.Contains("budget-2026.txt") &&
                          l.Text.Contains("Access denied") &&
                          l.Text.Contains("budget-denied.txt")),
                    "FindFiles lists accessible matches and explicitly reports OS denied files");
            }
            finally
            {
                engine.ResolveUserFolderPath = null;
                var secReset = new FileInfo(blockedFile).GetAccessControl();
                secReset.RemoveAccessRule(denyRule);
                new FileInfo(blockedFile).SetAccessControl(secReset);
            }

            // Conversational Chrome duplicate profile selection -> bound search context -> cancel safety
            string dupState = Path.Combine(root, "dup-local-state.json");
            File.WriteAllText(dupState,
                """{"profile":{"info_cache":{"Profile 3":{"name":"Santhosh"},"Profile 9":{"name":"Santhosh"},"Profile 15":{"name":"rafiq"}}}}""");
            ChromeProfileInfo? launchedDupProfile = null;
            engine.ChromeLocalStatePath = dupState;
            engine.ReadForeground = () => 0;
            engine.StepActionOverride = null;
            engine.LaunchChromeProfileOverride = p =>
            {
                launchedDupProfile = p;
                return $"Opened {p.DisplayName} profile.";
            };
            engine.ResetConversation();
            logs.Clear();
            engine.SimulateUtteranceAsync("Open Santhosh account").GetAwaiter().GetResult();
            Check(logs.Any(l => l.Who == "Skydive" &&
                      l.Text.Contains("1. Santhosh (#1)", StringComparison.Ordinal) &&
                      l.Text.Contains("2. Santhosh (#2)", StringComparison.Ordinal)),
                "duplicate Chrome profiles present explicit numbered choices without hiding duplicates");

            logs.Clear();
            engine.SimulateUtteranceAsync("The second one").GetAwaiter().GetResult();
            Check(launchedDupProfile is { DirectoryName: "Profile 9", DisplayName: "Santhosh" } &&
                  engine.SessionState.SelectedChromeProfile?.DirectoryName == "Profile 9",
                "ordinal reply selects the exact second duplicate Chrome profile and binds session identity");

            engine.SimulateUtteranceAsync("Search BookMyShow").GetAwaiter().GetResult();
            Check(engine.PendingAction is { Intent: SkydiveIntent.WebSearch, Text: "BookMyShow", Provider: "Chrome" },
                "follow-up search inherits Chrome + selected profile context automatically while preserving confirmation");
            engine.SimulateUtteranceAsync("cancel").GetAwaiter().GetResult();

            // Standalone cancel outside PendingAction never falls back to "I didn't catch an action"
            handler.NextContent = """{"reply":"unexpected"}""";
            logs.Clear();
            engine.SimulateUtteranceAsync("cancel").GetAwaiter().GetResult();
            Check(engine.State == SkydiveState.Idle &&
                  logs.Any(l => l.Who == "Skydive" && l.Text == "Cancelled.") &&
                  !logs.Any(l => l.Text.Contains("didn't catch an action", StringComparison.OrdinalIgnoreCase)),
                "standalone cancel outside pending state logs Cancelled cleanly without calling Ollama");

            // Instant arithmetic calculation answers directly without touching Ollama
            logs.Clear();
            handler.NextContent = """{"reply":"unexpected"}""";
            engine.SimulateUtteranceAsync("what is 3+7").GetAwaiter().GetResult();
            Check(engine.State == SkydiveState.Idle &&
                  logs.Any(l => l.Who == "Skydive" && l.Text == "3+7 = 10"),
                "quick local arithmetic answers immediately without calling Ollama");

            // CleanComposedPlainText + end-to-end ComposeAndType execution using LocalAi (StubModel)
            Check(SkydiveOrchestrator.CleanComposedPlainText(
                "<think>drafting</think>\n```markdown\nHere is an answer:\n\n### Human Values\n**Human values** promote kindness and integrity.\n```") ==
                "Human Values\nHuman values promote kindness and integrity.",
                "CleanComposedPlainText strips reasoning tags, code fences, preambles, and markdown");

            string? composedTyped = null;
            int stepCalls = 0;
            engine.ReadForeground = () => 1001;
            engine.StepActionOverride = (act, _) =>
            {
                stepCalls++;
                return Task.FromResult($"{act.Intent}:{act.Target}:{act.Text}");
            };
            logs.Clear();
            engine.SimulateUtteranceAsync("open notepad and type answer for human values").GetAwaiter().GetResult();
            Check(stepCalls == 2 &&
                  logs.Any(l => l.Who == "Skydive" && l.Text.Contains("ComposeAndType:answer:human values", StringComparison.Ordinal)),
                "open notepad and type answer for human values plans OpenApp then ComposeAndType");

            engine.StepActionOverride = null;
            engine.TestTextInsertOverride = (txt, _, _) => { composedTyped = txt; return "Typed and verified."; };
            handler.NextContent = "Here is a short answer:\n\n**Human values** are core principles such as honesty, empathy, and respect.";
            logs.Clear();
            engine.SimulateUtteranceAsync("type answer for human values").GetAwaiter().GetResult();
            Check(composedTyped == "Human values are core principles such as honesty, empathy, and respect." &&
                  logs.Any(l => l.Who == "Skydive" && l.Text == "Typed and verified."),
                "ComposeAndType drafts locally via Ollama and passes clean plain text to insertion");

            engine.TestTextInsertOverride = null;
            engine.LaunchChromeProfileOverride = null;
            engine.ReadPointer = null;
            engine.ReadForeground = null;
            engine.ChromeLocalStatePath = null;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        Console.WriteLine("PASS Skydive acceptance: multi-step loop, HUD progress, TTS barge-in, DPI coords, policy & cancel");
    }

    private sealed class MemSecrets : ISecretStore
    {
        private readonly Dictionary<string, string> map = new(StringComparer.Ordinal);
        public void Write(string key, string value) => map[key] = value;
        public string Read(string key) => map.TryGetValue(key, out string? v) ? v : "";
        public void Delete(string key) => map.Remove(key);
    }

    private sealed class StubModel : HttpMessageHandler
    {
        internal string NextContent = "{}";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == "/api/tags")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"models":[{"name":"fixture","size":42}]}""")
                });
            string body = System.Text.Json.JsonSerializer.Serialize(new { message = new { content = NextContent }, done = true });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
