using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

internal static class PlanInterruptionChecks
{
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("A deterministic plan should not need a network or model request.");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Skydive interrupted plan: " + detail);
    }

    private static void Finish(Task task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("DotPlanChecks");
        try
        {
            var prefs = Preferences.Load(root.FullName, new FakeSecretStore());
            prefs.Skydive.AllowDesktopControl = true;
            prefs.Skydive.SpeakReplies = false;
            using var ai = new LocalAi(new Offline());
            using var voice = new Voice(_ => throw new Exception("Unexpected microphone"), _ => { });
            using var http = new HttpClient(new Offline());
            var google = new GoogleService(root.FullName, http, _ => throw new Exception("Unexpected browser"), prefs.Secrets);
            using var engine = new SkydiveOrchestrator(prefs, ai, voice, google, _ => { }, () => { });
            engine.ChromeLocalStatePath = Path.Combine(root.FullName, "no-browser-profile");
            engine.ReadPointer = () => (24, 50);
            nint foreground = 1000;
            engine.ReadForeground = () => foreground;
            engine.DescribeDisplay = _ => "fixture";
            engine.ResolveClose = action => new AppWindow(foreground, action.Target, "Synthetic document", 123);

            // Drive each interruption from the fake action itself. No sleep, external input or live desktop.
            var performed = new List<SkydiveAction>();
            var reviews = new List<string>();
            Action? duringStep = null;
            Func<bool>? duringReview = null;
            engine.StepActionOverride = (step, _) =>
            {
                performed.Add(step);
                duringStep?.Invoke();
                return Task.FromResult("Fixture completed " + step.Intent);
            };
            engine.ReviewSteps = (description, _) =>
            {
                reviews.Add(description);
                return Task.FromResult(duringReview?.Invoke() ?? true);
            };

            const string outer = "scroll down then type amber";
            const string inner = "scroll up then type cobalt";
            void Park(string command = outer)
            {
                engine.StopAll();
                performed.Clear();
                reviews.Clear();
                duringReview = null;
                duringStep = engine.RequestPlanPause;
                Finish(engine.SimulateUtteranceAsync(command));
                duringStep = null;
                Check(performed is [{ Intent: SkydiveIntent.Scroll }] && reviews.Count == 1 &&
                      engine.PlanStatus is { Running: false, PausedCount: 1, Remaining: 1 },
                    "only the first step completed before pause");
            }

            bool sawRunning = false, sawPause = false;
            engine.PlanChanged += () =>
            {
                sawRunning |= engine.PlanStatus.Running;
                sawPause |= engine.PlanStatus.PauseRequested;
            };
            duringStep = () => Finish(engine.RunTypedCommandAsync("pause plan"));
            Finish(engine.SimulateUtteranceAsync(outer));
            duringStep = null;
            Check(sawRunning && sawPause && performed.Count == 1 && engine.PlanStatus.PausedCount == 1,
                "typed pause targets the running plan and reports status to the panel");
            Finish(engine.SimulateUtteranceAsync("resume plan"));
            Check(reviews.Count == 2 && reviews[1].Contains("amber") &&
                  !reviews[1].Contains("scroll down", StringComparison.OrdinalIgnoreCase),
                "a final resume command reviews the remaining payload alone");
            Check(performed is [{ Intent: SkydiveIntent.Scroll }, { Intent: SkydiveIntent.TypeText, Text: "amber" }]
                  && engine.PlanStatus.PausedCount == 0, "voice resume runs the remainder exactly once");
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 2 && reviews.Count == 2, "completed work cannot be replayed");

            performed.Clear();
            reviews.Clear();
            duringStep = () =>
            {
                if (performed.Count == 1) Finish(engine.RunTypedCommandAsync(inner));
                if (performed.Count == 2) Finish(engine.RunTypedCommandAsync("Actually, open Calculator first."));
            };
            Finish(engine.SimulateUtteranceAsync(outer));
            duringStep = null;
            Check(engine.PlanStatus.PausedCount == 2 && performed is
                [{ Intent: SkydiveIntent.Scroll, Amount: < 0 }, { Intent: SkydiveIntent.Scroll, Amount: > 0 },
                 { Intent: SkydiveIntent.OpenApp, Target: "Calculator" }], "nested interruptions park both unfinished plans");
            Finish(engine.ResumePlanAsync());
            Check(engine.PlanStatus.PausedCount == 1 && performed.Count == 4 && performed[^1].Text == "cobalt" &&
                  reviews[^1].Contains("cobalt"), "only the newest plan resumes");
            Finish(engine.ResumePlanAsync());
            Check(engine.PlanStatus.PausedCount == 0 && performed.Count == 5 && performed[^1].Text == "amber" &&
                  reviews[^1].Contains("amber"), "the older plan needs its own resume");

            Park();
            duringReview = () => false;
            Finish(engine.ResumePlanAsync());
            Check(reviews.Count == 2 && performed.Count == 1 && engine.PlanStatus.PausedCount == 1,
                "declining a resume review does not consume the plan or run an action");
            duringReview = null;
            engine.DiscardPausedPlan();
            Finish(engine.ResumePlanAsync());
            Check(engine.PlanStatus.PausedCount == 0 && performed.Count == 1 && reviews.Count == 2,
                "discarded work cannot be resumed");

            Park();
            foreground = 2000;
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 1 && engine.PlanStatus.PausedCount == 1, "different destination blocks resume");
            foreground = 1000;
            int priorReviews = reviews.Count;
            duringReview = () => { foreground = 3000; return true; };
            Finish(engine.ResumePlanAsync());
            Check(reviews.Count == priorReviews + 1 && performed.Count == 1 && engine.PlanStatus.PausedCount == 1,
                "focus is revalidated after resume approval");
            foreground = 1000;
            duringReview = null;
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 2 && performed[^1].Text == "amber" && engine.PlanStatus.PausedCount == 0,
                "a fresh review in the original window can resume");

            Park();
            prefs.Skydive.AllowDesktopControl = false;
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 1, "revoked computer control blocks remaining input");
            prefs.Skydive.AllowDesktopControl = true;

            Park("scroll down then close Notepad");
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 1 && engine.PendingAction is { Intent: SkydiveIntent.CloseApp },
                "resuming a plan cannot approve a separate close action");
            engine.CancelPending();

            Park();
            duringReview = () => { engine.StopAll(); return true; };
            Finish(engine.ResumePlanAsync());
            Check(reviews.Count == 2 && engine.PlanStatus is { Running: false, PausedCount: 0 } &&
                  performed.Count == 1, "Stop invalidates even a late approval");
            duringReview = null;
            Finish(engine.ResumePlanAsync());
            Check(performed.Count == 1 && reviews.Count == 2, "Stop clears parked work");
            duringReview = null;
            engine.AskWatchedWindow = (_, _) => throw new InvalidOperationException("No Watch data needed");
            Finish(engine.RunTypedCommandAsync(outer));
            Check(performed.Count == 1 && reviews.Count == 2, "Watch cannot start a plan or bypass interruption checks");
            engine.AskWatchedWindow = null;

            engine.StopAll();
            reviews.Clear();
            performed.Clear();
            duringStep = () =>
            {
                engine.RequestPlanPause();
                Finish(engine.RunTypedCommandAsync("open Calculator"));
            };
            for (int i = 0; i < 5; i++) Finish(engine.RunTypedCommandAsync(outer));
            Check(engine.PlanStatus.PausedCount == 4 && reviews.Count == 4 && performed.Count == 4,
                "four-plan limit and repeated interruption never trigger a second action");
            duringStep = null;
            Finish(engine.RunTypedCommandAsync("discard paused plan"));
            Check(engine.PlanStatus.PausedCount == 3, "discard removes only the latest plan");
            engine.StopAll();
            Check(engine.PlanStatus.PausedCount == 0, "Stop clears the entire stack");

            prefs.VoiceEnabled = true;
            foreach (bool stop in new[] { false, true })
            {
                engine.StopAll();
                performed.Clear();
                var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var transcript = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.ReadInterruptionSpeech = _ =>
                {
                    waiting.SetResult();
                    return transcript.Task;
                };
                duringStep = () =>
                {
                    if (performed.Count == 1) engine.ToggleVoiceSession();
                };
                var running = engine.RunTypedCommandAsync(outer);
                Finish(waiting.Task);
                Check(engine.PlanStatus.PausedCount == 1 && performed.Count == 1,
                    "interruption waits for a final utterance after the step boundary");
                if (stop) engine.StopAll();
                transcript.SetResult("Actually, open Calculator first.");
                Finish(running);
                Check(stop ? performed.Count == 1 && engine.PlanStatus.PausedCount == 0
                           : performed.Count == 2 && performed[^1] is { Intent: SkydiveIntent.OpenApp, Target: "Calculator" }
                             && engine.PlanStatus.PausedCount == 1,
                    "only a current, finalized voice interruption can redirect the plan");
            }
            Console.WriteLine("PASS Skydive typed and voice interruption, nested steering, review, focus, permissions, discard and Stop");
        }
        finally { root.Delete(); }
    }
}
