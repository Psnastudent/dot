using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dot.Capture;

namespace Dot.Skydive;

internal readonly record struct PlanStatus(bool Running, bool PauseRequested, int PausedCount, int Remaining);

internal sealed partial class SkydiveOrchestrator
{
    // Only final user commands enter the plan. Never serialize a parked action, an
    // approval stamp or a screen image. Each resume starts a new review.
    private const int MaxPausedPlans = 4;
    private readonly object planGate = new();
    private readonly Stack<PausedPlan> pausedPlans = new();
    private PlanRun? activePlan;
    private sealed record PlanBreak(string? Command = null, bool Listen = false);
    private sealed class PlanRun
    {
        internal PlanBreak? Request;
    }
    private sealed record Destination(nint Window, uint Process, string Title, TargetDisplay? Display, string? Field);
    private sealed record PausedPlan(SkydiveAction[] Remaining, Destination? Target, ConversationSession Session,
        ChromeProfileInfo? Profile, nint ChromeWindow, string Browser);

    internal event Action? PlanChanged;
    internal Func<CancellationToken, Task<string>>? ReadInterruptionSpeech;
    internal int ReviewingStepCount { get; private set; }
    internal bool ReviewingResume { get; private set; }
    internal bool StepOnceRequested { get; set; }

    internal PlanStatus PlanStatus
    {
        get
        {
            lock (planGate)
                return new(activePlan != null, activePlan?.Request != null, pausedPlans.Count,
                    pausedPlans.TryPeek(out var plan) ? plan.Remaining.Length : 0);
        }
    }

    private void ResetPlans()
    {
        lock (planGate)
        {
            activePlan = null;
            pausedPlans.Clear();
        }
        PlanChanged?.Invoke();
    }

    private void FinishPlan(PlanRun run)
    {
        lock (planGate)
        {
            if (!ReferenceEquals(activePlan, run)) return;
            activePlan = null;
        }
        PlanChanged?.Invoke();
    }

    private bool QueueInterruption(PlanBreak request)
    {
        bool added;
        lock (planGate)
        {
            if (activePlan == null || disposed || !LocalAccess) return false;
            // A double tap must not replace the user's first instruction.
            added = activePlan.Request == null;
            if (added) activePlan.Request = request;
        }
        if (added)
        {
            audit(request.Listen ? "Skydive voice interruption requested" : "Skydive plan interruption requested");
            PlanChanged?.Invoke();
        }
        else LogEntry?.Invoke("Skydive", "Already pausing. Give the next command after this step.");
        return true;
    }

    internal void RequestPlanPause() => QueueInterruption(new());

    internal Task ResumePlanAsync() =>
        PlanStatus.PausedCount == 0 || IsBusy || !CanManagePlans ? Task.CompletedTask : RunTypedCommandAsync("resume plan");

    internal void DiscardPausedPlan()
    {
        lock (planGate)
        {
            if (activePlan != null || !pausedPlans.TryPop(out _)) return;
        }
        audit("Skydive paused plan discarded");
        PlanChanged?.Invoke();
        SetState(SkydiveState.Idle, "Discarded the unfinished steps. Completed work is unchanged.");
    }

    private bool CanManagePlans => !disposed && LocalAccess && workspace == Workspace.Voice &&
        !ConversationMode && !dictationMode && PendingAction == null && AskWatchedWindow == null;

    private enum PlanCommand { None, Pause, Resume, Discard }

    // Strip conversational framing only for a single app launch. Dictation,
    // questions, draft bodies and compound commands retain their original words.
    private static string NormalizeInterruption(string text)
    {
        var match = Regex.Match(text, @"^(?:actually[,\s]+)?(?<action>(?:open|launch|start)\s+[\p{L}\d -]{1,90}?)\s+first[.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return text;
        string action = match.Groups["action"].Value;
        return SkydiveParser.TryParseMultiStep(action, false, false) == null &&
            SkydiveParser.Parse(action, false, false)?.Intent == SkydiveIntent.OpenApp ? action : text;
    }

    private static PlanCommand ParsePlanCommand(string text) => text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant() switch
    {
        "pause plan" or "pause the plan" or "pause task" or "pause this task" or "pause the task" => PlanCommand.Pause,
        "resume plan" or "resume the plan" or "resume task" or "resume the task" or "resume previous task"
            or "continue the plan" or "continue previous task" => PlanCommand.Resume,
        "discard paused plan" or "discard plan" or "drop previous task" or "cancel previous task" => PlanCommand.Discard,
        _ => PlanCommand.None
    };

    private async Task HandlePlanCommandAsync(PlanCommand command, ConversationSession session,
        bool speakReply, CancellationToken ct)
    {
        if (!CanManagePlans || !ReferenceEquals(session, conversation)) return;
        if (command == PlanCommand.Pause)
        {
            SetState(SkydiveState.Idle, PlanStatus.PausedCount > 0
                ? "Plan paused. Review the remaining steps when you are ready." : "There is no running plan to pause.");
            return;
        }
        PausedPlan? plan;
        lock (planGate) pausedPlans.TryPeek(out plan);
        if (plan == null)
        {
            SetState(SkydiveState.Idle, "There is no paused plan.");
            return;
        }
        if (command == PlanCommand.Discard) { DiscardPausedPlan(); return; }
        if (activeClarification != null)
        {
            SetState(SkydiveState.Idle, "Answer or cancel the pending choice before resuming.");
            return;
        }
        VerifyPausedPlan(plan);
        await ExecuteStepsAsync(plan.Remaining, session, speakReply, ct, plan).ConfigureAwait(false);
    }

    private static bool UsesCurrentWindow(SkydiveAction step) =>
        step.Intent is SkydiveIntent.TypeText or SkydiveIntent.ComposeAndType or SkydiveIntent.ClickTarget or SkydiveIntent.Scroll
            or SkydiveIntent.PaintDraw or SkydiveIntent.BrowserControl or SkydiveIntent.WindowControl
            or SkydiveIntent.HighlightTarget or SkydiveIntent.ScreenAnnotate or SkydiveIntent.ExplainScreen ||
        step.Intent == SkydiveIntent.KeyAction && !InputDriver.IsGlobalMediaKey(step.Target);

    private static SkydiveAction? FirstWindowAction(IEnumerable<SkydiveAction> steps) =>
        steps.TakeWhile(s => s.Intent is not (SkydiveIntent.OpenApp or SkydiveIntent.SwitchWindow or
            SkydiveIntent.OpenUrl or SkydiveIntent.SignInHelper or SkydiveIntent.WhatsAppOpen)).FirstOrDefault(UsesCurrentWindow);

    private Destination ReadDestination(nint? expected, bool typing, string? originalField = null)
    {
        nint hwnd = ReadForeground?.Invoke() ?? InputDriver.WatchWindow();
        if (hwnd == 0 || expected is { } window && window != 0 && hwnd != window)
            throw new InvalidOperationException("The original window is no longer in front. Return to it before resuming.");
        if (ReadForeground != null) return new(hwnd, 0, "", null, null);
        using var pixels = new ScreenPicker.PhysicalPixels();
        InputDriver.EnsureSafeTarget(hwnd);
        var display = UiInspector.DisplayFor(UiInspector.ReadWindowBounds(hwnd));
        uint pid = InputDriver.WindowProcessId(hwnd);
        if (pid == 0 || pid == Environment.ProcessId || display == null)
            throw new InvalidOperationException("I couldn't verify the original app and display. Start a new plan.");
        // The protected review can hold focus. In that case verify the field
        // again in InsertText immediately after activation and before input.
        string? field = typing && (originalField == null || InputDriver.IsForeground(hwnd))
            ? TextInputService.ReadFieldIdentity(hwnd) : originalField;
        return new(hwnd, pid, UiInspector.ReadWindowTitle(hwnd), display, field);
    }

    private void VerifyPausedPlan(PausedPlan plan)
    {
        if (!CanManagePlans || !ReferenceEquals(plan.Session, conversation))
            throw new InvalidOperationException("The local command session changed. Start a new plan.");
        if (plan.Remaining.Any(ActionPolicy.UsesDesktopInput)) EnsureDesktopControl();
        if (plan.Remaining.Any(s => s.Intent is SkydiveIntent.OpenUrl or SkydiveIntent.WebSearch or
            SkydiveIntent.BrowserControl or SkydiveIntent.SignInHelper))
        {
            var now = sessionContext.Snapshot();
            if (now.SelectedChromeProfile != plan.Profile || now.SelectedChromeWindow != plan.ChromeWindow ||
                now.ActiveBrowser != plan.Browser)
                throw new InvalidOperationException("The browser or profile changed. Review a new command.");
        }
        if (plan.Target is not { } expected) return;
        if (ReadDestination(expected.Window, expected.Field != null, expected.Field) != expected)
            throw new InvalidOperationException("The destination changed. Return to the original window and field before resuming.");
        if (ReadForeground == null)
        {
            // Dot's own preview can have focus. Bind the driver to the verified app just below it.
            InputDriver.SetLastExternal(expected.Window);
            if (InputDriver.ResolveExternalTargetOrThrow() != expected.Window)
                throw new InvalidOperationException("The destination changed before resuming.");
        }
    }

    // Called before dispatch and after verification. The current action is never
    // retried. A command interrupting the last step has no remainder to park.
    private async Task<bool> InterruptAtBoundaryAsync(PlanRun run, IReadOnlyList<SkydiveAction> steps,
        int next, nint? anchor, ConversationSession session, bool speakReply, CancellationToken ct)
    {
        PlanBreak? request;
        lock (planGate)
        {
            if (activePlan != run) return true;
            request = run.Request;
            if (request == null)
            {
                if (next < steps.Count) return false;
                activePlan = null;
            }
        }
        if (request == null) { PlanChanged?.Invoke(); return false; }
        ct.ThrowIfCancellationRequested();
        var remaining = steps.Skip(next).ToArray();
        var target = FirstWindowAction(remaining) is { } first
            ? ReadDestination(anchor, first.Intent is SkydiveIntent.TypeText or SkydiveIntent.ComposeAndType) : null;
        var context = sessionContext.Snapshot();
        lock (planGate)
        {
            if (activePlan != run || !LocalAccess || !ReferenceEquals(session, conversation) || ct.IsCancellationRequested)
                return true;
            activePlan = null;
            if (remaining.Length > 0)
                pausedPlans.Push(new(remaining, target, session, context.SelectedChromeProfile, context.SelectedChromeWindow, context.ActiveBrowser));
        }
        PlanChanged?.Invoke();
        if (remaining.Length > 0)
        {
            audit("Skydive plan paused");
            Trace.Record("pause plan", 0, $"{remaining.Length} remaining");
            LogEntry?.Invoke("Skydive", $"Paused with {remaining.Length} {(remaining.Length == 1 ? "step" : "steps")} left. Review before resuming.");
        }
        string? command = request.Command;
        if (request.Listen && prefs.VoiceEnabled && CanManagePlans)
        {
            ct.ThrowIfCancellationRequested();
            pauseWakeWord();
            try
            {
                command = await (ReadInterruptionSpeech?.Invoke(ct) ?? ListenOnceAsync(ct, false, session, null))
                    .ConfigureAwait(false);
            }
            finally
            {
                MicLevelChanged?.Invoke(0);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(command) || request.Listen && !prefs.VoiceEnabled)
        {
            SetState(SkydiveState.Idle, remaining.Length == 0 ? "Plan finished." : target != null
                ? "Return to the original window before resuming." : "The remaining steps need your approval.");
            return true;
        }
        if (!CanManagePlans || !ReferenceEquals(session, conversation)) return true;
        audit("Skydive steered mid-task");
        LogEntry?.Invoke("Skydive", request.Listen ? "Voice interruption received." : "Switching to your new command.");
        Trace.Record("steer mid-task", 0, request.Listen ? "voice" : "typed");
        await ProcessUtteranceCoreAsync(NormalizeInterruption(command.Trim()), speakReply, ct, session, null,
            fromVoice: request.Listen).ConfigureAwait(false);
        return true;
    }
}
