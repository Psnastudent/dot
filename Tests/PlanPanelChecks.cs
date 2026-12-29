using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using Dot.Skydive;

namespace Dot;

internal static partial class SkydiveUpgradeChecks
{
    // Exercise the real protected WPF review and buttons. Only the desktop boundary is mocked.
    private static void CheckPlanPanel(SkydiveView view, Action<string> render)
    {
        var engine = view.Orchestrator;
        var originalForeground = engine.ReadForeground;
        var originalPointer = engine.ReadPointer;
        var originalAction = engine.StepActionOverride;
        var actions = new ConcurrentQueue<SkydiveAction>();
        var firstStep = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.ReadForeground = () => 701;
        engine.ReadPointer = () => (120, 120);
        engine.StepActionOverride = (step, ct) =>
        {
            actions.Enqueue(step);
            return actions.Count == 1 ? firstStep.Task.WaitAsync(ct) : Task.FromResult("Simulated step complete.");
        };
        static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Task Preview(string request)
        {
            var task = engine.RunTypedCommandAsync(request);
            WaitFor(() => view.ProviderReview.IsVisible && view.StepOnce.IsVisible);
            return task;
        }
        void WaitForPause(Task task, int total)
        {
            WaitFor(() => task.IsCompleted && view.PausedPlanCard.IsVisible && view.ResumePlanButton.IsEnabled);
            task.GetAwaiter().GetResult();
            Check(engine.PlanStatus.PausedCount == total && engine.PlanStatus.Remaining == 1, "paused plan count");
        }
        try
        {
            var first = Preview("open Notepad and type Sample text");
            render("SkydiveStepOnce");
            Click(view.ApproveShare);
            WaitFor(() => actions.Count == 1 && view.PausePlanButton.IsVisible);
            Check(view.RunCommandButton.Content is "Interrupt", "running plan accepts an interruption");
            var mini = Application.Current.Windows.OfType<SkydiveHud>()
                .Single(h => h.HudPausePlanButton.Visibility == Visibility.Visible);
            render("SkydiveRunning");
            Click(view.PausePlanButton);
            WaitFor(() => !view.PausePlanButton.IsEnabled && !mini.HudPausePlanButton.IsEnabled);
            Check(actions.Count == 1, "pause waits until the current step completes");
            firstStep.SetResult("Simulated Notepad ready.");
            WaitForPause(first, 1);
            Check(view.RunCommandButton.Content is "Run", "a paused plan leaves normal commands available");
            Check(mini.HudPausedPlansButton.Visibility == Visibility.Visible && !view.PausePlanButton.IsVisible,
                "main and mini panels report the paused plan");
            render("SkydivePaused");

            var second = Preview("open Calculator then open Notepad");
            Click(view.StepOnce);
            WaitForPause(second, 2);
            Check(actions.Count == 2 && view.PausedPlanTitle.Text.Contains("2 paused"), "step once keeps the older plan");
            render("SkydivePausedStack");
            Click(view.DiscardPlanButton);
            WaitFor(() => engine.PlanStatus.PausedCount == 1 && view.ResumePlanButton.IsEnabled);
            Click(view.ResumePlanButton);
            WaitFor(() => view.ProviderReview.IsVisible);
            Check(actions.Count == 2 && view.ApproveShare.Content is "Resume plan" &&
                  view.ReviewBody.Text.Contains("Sample text", StringComparison.OrdinalIgnoreCase) &&
                  !view.StepOnce.IsVisible, "resume requests approval for the one remaining step");
            render("SkydiveResume");
            Click(view.ApproveShare);
            WaitFor(() => !engine.IsBusy && !view.PausedPlanCard.IsVisible && actions.Count == 3);
            Check(actions.Select(a => a.Intent).SequenceEqual(
                [SkydiveIntent.OpenApp, SkydiveIntent.OpenApp, SkydiveIntent.TypeText]),
                "resumed only unfinished work");
            Console.WriteLine("PASS Skydive Pause plan, mini state, Step once, nested discard and reviewed resume");
        }
        finally
        {
            engine.StopAll();
            engine.StepActionOverride = originalAction;
            engine.ReadPointer = originalPointer;
            engine.ReadForeground = originalForeground;
        }
    }
}
