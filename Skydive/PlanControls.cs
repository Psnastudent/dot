using System;
using System.Windows;

namespace Dot.Skydive;

public partial class SkydiveView
{
    // A queued UI notification may belong to a finished run. Always read the latest state.
    private void RefreshPlanControls()
    {
        if (disposed || orchestrator == null) return;
        var plan = orchestrator.PlanStatus;
        bool commands = currentPage == Workspace.Voice && orchestrator.LocalAccess && !orchestrator.ConversationMode;
        bool running = commands && plan.Running;
        bool paused = commands && !running && plan.PausedCount > 0;
        OpenBriefingButton.Visibility = commands && !running && orchestrator.AskWatchedWindow == null &&
            orchestrator.Provider == "Local" ? Visibility.Visible : Visibility.Collapsed;
        OpenBriefingButton.IsEnabled = orchestrator.State == SkydiveState.Idle && orchestrator.PendingAction == null;
        UpdateCommandHint(running);
        PausePlanButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        PausePlanButton.Content = plan.PauseRequested ? "Pausing…" : "Pause plan";
        PausePlanButton.IsEnabled = running && !plan.PauseRequested;
        hud?.UpdatePlanControls(running, plan.PauseRequested, paused ? plan.PausedCount : 0);

        MicButton.Content = running ? "Interrupt by voice" : orchestrator.State switch
        {
            SkydiveState.Listening => "Listening… (Stop)",
            SkydiveState.Dictating => "Dictating… (Stop)",
            SkydiveState.Transcribing => "Understanding… (Stop)",
            SkydiveState.Thinking => "Thinking… (Stop)",
            SkydiveState.Acting => "Working… (Stop)",
            SkydiveState.Speaking => "Speaking… (Stop)",
            SkydiveState.Confirming => "Confirm… (Stop)",
            _ => "Talk (Ctrl+Alt+V)"
        };

        PausedPlanCard.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        bool quiet = paused && orchestrator.State == SkydiveState.Idle;
        Pulse.Visibility = quiet ? Visibility.Collapsed : Visibility.Visible;
        StateBadge.Margin = quiet ? new Thickness(0, 9, 0, 0) : default;
        ResumePlanButton.IsEnabled = DiscardPlanButton.IsEnabled = paused && CanReviewPausedPlan();
        if (!paused) return;
        string count = plan.PausedCount == 1 ? "Paused" : $"{plan.PausedCount} paused";
        PausedPlanTitle.Text = $"{count} · {plan.Remaining} {(plan.Remaining == 1 ? "step" : "steps")} left";
        PausedPlanHint.Text = orchestrator.AskWatchedWindow != null ? "Stop Watch to return to this plan."
            : plan.PausedCount > 1 ? "Latest plan first. You can run another command."
            : "You can run another command before resuming.";
    }

    private bool CanReviewPausedPlan() =>
        !disposed && currentPage == Workspace.Voice && decision == null &&
        orchestrator is { LocalAccess: true, ConversationMode: false, IsBusy: false,
            InDictationMode: false, PendingAction: null, AskWatchedWindow: null,
            PlanStatus: { Running: false, PausedCount: > 0 } };

    private void PauseActivePlan()
    {
        if (!disposed && orchestrator is { LocalAccess: true, ConversationMode: false,
            PlanStatus: { Running: true, PauseRequested: false } })
            orchestrator.RequestPlanPause();
    }

    private void PausePlanClicked(object sender, RoutedEventArgs e) => PauseActivePlan();

    private async void ResumePlanClicked(object sender, RoutedEventArgs e)
    {
        if (!PausedPlanCard.IsVisible || !CanReviewPausedPlan()) return;
        ResumePlanButton.IsEnabled = DiscardPlanButton.IsEnabled = false;
        try { await Orchestrator.ResumePlanAsync(); }
        catch (OperationCanceledException) { /* Stop already updates the status. */ }
        catch (Exception ex) { if (!disposed) StatusLine.Text = ex.Message; }
        finally { RefreshPlanControls(); }
    }

    private void DiscardPlanClicked(object sender, RoutedEventArgs e)
    {
        if (PausedPlanCard.IsVisible && CanReviewPausedPlan()) Orchestrator.DiscardPausedPlan();
    }
}
