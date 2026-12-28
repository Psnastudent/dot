using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Core;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

internal static class ActionPolicyChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException("ActionPolicy check failed: " + detail);
        }

        static bool ThrowsInvalidOp(Action act, string expectedPart)
        {
            try { act(); return false; }
            catch (InvalidOperationException ex)
            {
                return ex.Message.Contains(expectedPart, StringComparison.OrdinalIgnoreCase);
            }
        }

        var enabled = new SkydiveSettings { AllowDesktopControl = true, ConfirmExternalActions = false };
        var disabled = new SkydiveSettings { AllowDesktopControl = false, ConfirmExternalActions = false };

        // 1. Dangerous UI controls blocked before click planning or execution
        foreach (string label in new[] { "Send", "Delete", "Buy Now", "Place order", "Submit form", "Empty trash",
            "", "  ", "➤", "🗑️", "\uE724", "IconButton", "Button", "➤ Send message", "Confirm and pay",
            "Ｓｅｎｄ", "Se\u200Bnd", "btnSend", "Delete_Button", "செய்தியை அனுப்பு", "நீக்கவும்",
            "பணம் செலுத்து", "வாங்கு", "பகிரவும்", "அழிக்கவும்", "Enviar", "Supprimer", "भेजें", "发送" })
        {
            var click = new SkydiveAction(SkydiveIntent.ClickTarget, Target: label, Text: "left");
            Check(!ActionPolicy.EvaluatePlan(click, enabled).Allowed, $"blocks dangerous control '{label}'");
            Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(click, enabled, 0), "confirm"),
                $"ValidateExecution blocks dangerous control '{label}'");
        }
        Check(ActionPolicy.EvaluatePlan(new SkydiveAction(SkydiveIntent.ClickTarget, Target: "Santhosh"), enabled).Allowed,
            "allows safe UI control click");
        // Discovery alone never authorizes a coordinate. Use only synthetic accessibility observations here.
        var control = new ScreenTarget("அமைப்புகள்", "Button", new(-1700, 100, 200, 50), "UIA", "42.1.8");
        Check(UiInspector.VerifiedControl(control, control, "test"), "known Tamil navigation at negative monitor coordinates");
        var english = control with { Label = "Settings" };
        Check(UiInspector.VerifiedControl(english, english, "test"), "known English navigation");
        foreach (var changed in new[] {
            control with { Role = "Edit" }, control with { Label = "Home" },
            control with { RuntimeId = "42.1.9" }, control with { UnsafeMetadata = true },
            control with { Bounds = new(-1699, 100, 200, 50) }, control with { Bounds = new(-1700, 100, 300, 75) }
        })
            Check(!UiInspector.VerifiedControl(control, changed, "test"), "moved, rescaled or replaced control refused");
        foreach (var unknown in new[] {
            control with { Label = "" }, control with { Label = "✈️" }, control with { Label = "நீக்கு" },
            control with { Label = "Unknown operation" }, control with { Label = "Wyślij" },
            control with { RuntimeId = "" }, control with { Source = "OCR" }, control with { UnsafeMetadata = true }
        })
            Check(!UiInspector.VerifiedControl(unknown, unknown, "test"), "unverified control refused even if stable");
        var profile = control with { Label = "Open Example profile" };
        Check(UiInspector.VerifiedControl(profile, profile, "chrome") &&
            !UiInspector.VerifiedControl(profile, profile, "test"), "profile exception is app-specific");

        // 2. Desktop control disabled blocks immediate PC input + CloseApp
        Check(!ActionPolicy.EvaluatePlan(new SkydiveAction(SkydiveIntent.TypeText, Text: "hi"), disabled).Allowed,
            "AllowDesktopControl=false blocks typing");
        Check(!ActionPolicy.EvaluatePlan(new SkydiveAction(SkydiveIntent.CloseApp, Target: "Chrome"), disabled).Allowed,
            "AllowDesktopControl=false blocks CloseApp");
        Check(ActionPolicy.EvaluatePlan(new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_pause"), disabled).Allowed,
            "global media keys remain allowed when desktop typing disabled");

        // 3. Risky close actions always require confirmation
        var closeChrome = new SkydiveAction(SkydiveIntent.CloseApp, Target: "Chrome");
        var closeTab = new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_tab");
        var closeWindow = new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_window");
        Check(ActionPolicy.EvaluatePlan(closeChrome, enabled).RequiresConfirmation, "CloseApp requires confirmation");
        Check(ActionPolicy.EvaluatePlan(closeTab, enabled).RequiresConfirmation, "close_tab requires confirmation");
        Check(ActionPolicy.EvaluatePlan(closeWindow, enabled).RequiresConfirmation, "close_window requires confirmation");

        // 4. Execution validation enforces C# confirmation stamp, 2-minute expiry, and destination match
        var sendWa = new SkydiveAction(SkydiveIntent.WhatsAppSend,
            Recipient: "Sam", Body: "hi",
            Destination: new WhatsAppRecipient("Sam", "15550102"),
            RequiresConfirmation: false); // explicitly false to verify C# ignores bool spoofing
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(sendWa, enabled, 0, stamp: null), "Confirm"),
            "rejects unapproved WhatsAppSend even when RequiresConfirmation=false");

        var now = new DateTimeOffset(2026, 12, 26, 12, 5, 0, TimeSpan.Zero);
        var freshStamp = ApprovalStamp.Create(sendWa, now - TimeSpan.FromSeconds(30));
        ActionPolicy.ValidateExecution(sendWa, enabled, 0, freshStamp, now);

        var expiredStamp = ApprovalStamp.Create(sendWa, now - TimeSpan.FromMinutes(3));
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(sendWa, enabled, 0, expiredStamp, now), "expired"),
            "rejects >2 minute expired approval stamp");

        var tamperedStamp = ApprovalStamp.Create(sendWa with { Destination = new("Sam", "15559999") }, now);
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(sendWa, enabled, 0, tamperedStamp, now), "destination"),
            "rejects destination change after preview");
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateApproval(sendWa, freshStamp, freshStamp.StagedAt + ActionPolicy.ApprovalLifetime), "expired"),
            "rechecks expiry at the final send boundary, including the exact deadline");
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateApproval(sendWa, freshStamp, freshStamp.StagedAt.AddTicks(-1)), "expired"),
            "a clock rollback cannot extend approval");
        foreach (var changed in new[] {
            sendWa with { Body = "Hi" }, sendWa with { Body = "hi " }, sendWa with { Recipient = "Sam2" },
            sendWa with { Destination = new("Sam2", "15550102") }, sendWa with { Amount = 1 },
            sendWa with { Intent = SkydiveIntent.WhatsAppOpen }, sendWa with { Choices = [new("Sam", "15550102")] }
        })
            Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(changed, enabled, 0, freshStamp, now), "changed"),
                "approval binds exact WhatsApp payload and intent");
        var email = new SkydiveAction(SkydiveIntent.EmailSend, Sender: "me@example.test", Recipient: "you@example.test",
            Subject: "தமிழ்", Body: "Line one\nLine two");
        var ask = new SkydiveAction(SkydiveIntent.AskAiProvider, Provider: "Gemini", Text: "Question", UseApi: true);
        var search = new SkydiveAction(SkydiveIntent.WebSearch, Text: "Original search");
        var closeNamedTab = new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_tab", Text: "news");
        Check(ActionPolicy.EvaluatePlan(closeNamedTab, enabled) is { RequiresConfirmation: true } pNamed &&
              pNamed.ConfirmationSummary.Contains("news", StringComparison.OrdinalIgnoreCase),
            "named tab close requires confirmation and names the tab");
        foreach (var (original, changed) in new[] {
            (email, email with { Sender = "" }), (email, email with { Recipient = "YOU@example.test" }),
            (email, email with { Subject = "Changed" }), (email, email with { Body = "Line one" }),
            (ask, ask with { Provider = "Claude" }), (ask, ask with { UseApi = false }),
            (ask, ask with { Text = "question" }), (search, search with { Text = "Changed search" }),
            (closeTab, closeWindow), (closeTab, closeNamedTab),
            (closeChrome, closeChrome with { Target = "Edge" })
        })
        {
            var stamp = ApprovalStamp.Create(original, now);
            ActionPolicy.ValidateApproval(original with { }, stamp, now);
            Check(ThrowsInvalidOp(() => ActionPolicy.ValidateApproval(changed, stamp, now), "changed"),
                "final approval binds draft, service, route, search and close targets");
        }

        // 5. Orchestrator end-to-end gate: CloseApp & close_tab enter Confirming state instead of closing immediately
        string root = Path.Combine(AppContext.BaseDirectory, "policy-checks");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(root);
        try
        {
            var prefs = Preferences.Load(root, new PolicySecretStore());
            prefs.Model = "fixture";
            prefs.Skydive.AllowDesktopControl = true;
            var logs = new List<(string Who, string Text)>();
            using var ai = new LocalAi(new NoopModelHandler());
            using var voice = new Voice(_ => throw new Exception("Unexpected microphone"), _ => { });
            using var http = new HttpClient(new NoopModelHandler());
            var google = new GoogleService(root, http, _ => { }, prefs.Secrets);
            using var orchestrator = new SkydiveOrchestrator(prefs, ai, voice, google, _ => { }, () => { });
            orchestrator.LogEntry += (who, txt) => logs.Add((who, txt));
            var window = new AppWindow(999, "chrome", "Test tab", 101, "1.2.3");
            orchestrator.ResolveClose = _ => window;

            orchestrator.SimulateUtteranceAsync("close chrome").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.CloseApp, Target: "Chrome" } &&
                  orchestrator.State == SkydiveState.Confirming,
                "orchestrator stages confirmation before closing Chrome");
            orchestrator.SimulateUtteranceAsync("close it").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction?.CloseDestination == window, "voice cannot approve close");
            window = window with { Handle = 998 };
            Check(ThrowsInvalidOp(() => orchestrator.ConfirmPendingAsync().GetAwaiter().GetResult(), "changed"),
                "close approval cannot select a replacement window");
            Check(orchestrator.PendingAction == null, "changed window consumes pending approval");

            orchestrator.SimulateUtteranceAsync("close tab").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.KeyAction, Target: "close_tab" } &&
                  orchestrator.State == SkydiveState.Confirming,
                "orchestrator stages confirmation before closing tab");
            orchestrator.CancelPending();

            // Two Calculator phrasings stage UWP Calculator with display info & preserve unsaved work notice
            string? stagedSummary = null;
            orchestrator.PendingChanged += (_, text) => stagedSummary = text;
            var calcWin = new AppWindow(777, "ApplicationFrameHost", "Calculator", 707, HostedProcessName: "CalculatorApp");
            orchestrator.ResolveClose = _ => calcWin;
            orchestrator.DescribeDisplay = h => h == 777 ? "Display 2/2 (1920x1080)" : "";

            orchestrator.SimulateUtteranceAsync("close Calculator").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.CloseApp, Target: "Calculator", CloseDestination: { Handle: 777 } } &&
                  stagedSummary != null && stagedSummary.Contains("CalculatorApp · Calculator · Display 2/2") &&
                  stagedSummary.Contains("unsaved", StringComparison.OrdinalIgnoreCase),
                "close Calculator stages UWP window + display label + unsaved work note");
            orchestrator.CancelPending();

            stagedSummary = null;
            orchestrator.SimulateUtteranceAsync("close the Calculator window").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.CloseApp, Target: "Calculator", CloseDestination: { Handle: 777 } } &&
                  stagedSummary != null && stagedSummary.Contains("CalculatorApp · Calculator · Display 2/2"),
                "close the Calculator window resolves identically to Calculator close preview");
            // HostedProcessName swap after preview invalidates confirmation
            calcWin = calcWin with { HostedProcessName = "SystemSettings" };
            Check(ThrowsInvalidOp(() => orchestrator.ConfirmPendingAsync().GetAwaiter().GetResult(), "changed"),
                "close approval rejects changed hosted UWP app");

            // Named tab close ("close the news tab") stages exact TabTitle and validates TabId
            var chromeTab = new AppWindow(888, "chrome", "BBC News - Google Chrome", 808, TabId: "10.1", TabTitle: "BBC News");
            orchestrator.ResolveClose = _ => chromeTab;
            orchestrator.DescribeDisplay = h => h == 888 ? "Display 1/2 (1920x1080)" : "";
            orchestrator.SimulateUtteranceAsync("close the news tab").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.KeyAction, Target: "close_tab", Text: "news", CloseDestination: { Handle: 888, TabId: "10.1" } } &&
                  stagedSummary != null && stagedSummary.Contains("Tab: BBC News") && stagedSummary.Contains("Display 1/2"),
                "close the news tab stages named tab and display without CloseApp");
            orchestrator.CancelPending();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        Console.WriteLine("PASS Skydive ActionPolicy confirmation, expiry, destination and desktop gates");
    }

    private sealed class PolicySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> store = new(StringComparer.Ordinal);
        public void Write(string key, string value) => store[key] = value;
        public string Read(string key) => store.TryGetValue(key, out string? v) ? v : "";
        public void Delete(string key) => store.Remove(key);
    }

    private sealed class NoopModelHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"models":[{"name":"fixture","size":42}]}""")
            });
    }
}
