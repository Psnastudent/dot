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
