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
        foreach (string label in new[] { "Send", "Delete", "Buy Now", "Place order", "Submit form", "Empty trash" })
        {
            var click = new SkydiveAction(SkydiveIntent.ClickTarget, Target: label, Text: "left");
            Check(!ActionPolicy.EvaluatePlan(click, enabled).Allowed, $"blocks dangerous control '{label}'");
            Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(click, enabled, 0), "confirm"),
                $"ValidateExecution blocks dangerous control '{label}'");
        }
        Check(ActionPolicy.EvaluatePlan(new SkydiveAction(SkydiveIntent.ClickTarget, Target: "Santhosh"), enabled).Allowed,
            "allows safe UI control click");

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
        var freshStamp = new ApprovalStamp(now - TimeSpan.FromSeconds(30), "15550102");
        ActionPolicy.ValidateExecution(sendWa, enabled, 0, freshStamp, now);

        var expiredStamp = new ApprovalStamp(now - TimeSpan.FromMinutes(3), "15550102");
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(sendWa, enabled, 0, expiredStamp, now), "expired"),
            "rejects >2 minute expired approval stamp");

        var tamperedStamp = new ApprovalStamp(now - TimeSpan.FromSeconds(10), "15559999");
        Check(ThrowsInvalidOp(() => ActionPolicy.ValidateExecution(sendWa, enabled, 0, tamperedStamp, now), "destination"),
            "rejects destination change after preview");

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

            orchestrator.SimulateUtteranceAsync("close chrome").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.CloseApp, Target: "Chrome" } &&
                  orchestrator.State == SkydiveState.Confirming,
                "orchestrator stages confirmation before closing Chrome");
            orchestrator.CancelPending();
            Check(orchestrator.PendingAction == null && orchestrator.State == SkydiveState.Idle,
                "CancelPending clears staged close confirmation");

            orchestrator.SimulateUtteranceAsync("close tab").GetAwaiter().GetResult();
            Check(orchestrator.PendingAction is { Intent: SkydiveIntent.KeyAction, Target: "close_tab" } &&
                  orchestrator.State == SkydiveState.Confirming,
                "orchestrator stages confirmation before closing tab");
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
