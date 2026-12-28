using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Dot.Assistant;
using Dot.Core;

namespace Dot.Skydive;

public partial class SkydiveView
{
    private Workspace currentPage;
    private int pageGeneration;
    private Action<string> reminder = null!;
    private Func<string> calendar = null!;

    internal void InitializeWorkspaces(string directory, LocalAi ai, Knowledge facts, ScheduleStore jobs,
        Action refreshJobs, Func<string> showCalendar)
    {
        calendar = showCalendar;
        NotesPage.Initialize(directory, ai, () => prefs.Model, audit);
        Sketch.Initialize(audit);
        DocumentsPage.Initialize(ai, () => prefs.Model, audit);
        DeskPage.Initialize(prefs, facts, () => prefs.Save(directory), audit);
        DeskPage.CanUseLocal = () => CanWatchScreen?.Invoke() == true;
        DeskPage.MemoryChanged += Orchestrator.ResetConversation;
        ConfigureServices(() => prefs.Save(directory));
        MemoryCheck.IsChecked = prefs.Skydive.UseMemory;
        Orchestrator.SavedContext = query => PersonalMemory.Context(facts.Search("").Select(f => f.Text), query);
        NotesPage.StartRequested += () => CanWatchScreen?.Invoke() == true && Orchestrator.StartNotes();
        NotesPage.FinishRequested += Orchestrator.FinishNotesAsync;
        NotesPage.StopRequested += Orchestrator.AbortNotes;
        Orchestrator.NoteReady += text =>
        {
            int version = Volatile.Read(ref pageGeneration);
            OnUi(() =>
            {
                if (version == pageGeneration && currentPage == Workspace.Notes && !disposed)
                    NotesPage.AppendFinal(text);
            });
        };
        Orchestrator.DrawingReady += text =>
        {
            int version = Volatile.Read(ref pageGeneration);
            OnUi(() =>
            {
                if (version == pageGeneration && currentPage == Workspace.Drawing && !disposed)
                    DrawingHint.Text = Sketch.ApplyCommand(text);
            });
        };
        Orchestrator.Aborted += () => OnUi(() =>
        {
            if (disposed) return;
            Interlocked.Increment(ref pageGeneration);
            PreviewLine.Text = "";
            PreviewLine.Visibility = Visibility.Collapsed;
            NotesPage.Abort();
            Sketch.CancelReview();
            DocumentsPage.Stop();
            DeskPage.Stop();
            CancelShare();
        });
        Orchestrator.WorkspaceRequested += (page, text) =>
        {
            int generation = Volatile.Read(ref pageGeneration);
            OnUi(() =>
            {
                if (!disposed && generation == pageGeneration)
                {
                    if (!IsVisible) openSkydiveTab();
                    OpenWorkspace(page, text);
                }
            });
        };
        reminder = text =>
        {
            var plan = Requests.Parse(text, DateTime.Now, prefs.Account);
            if (plan?.Action != "reminder" || plan.Next is not DateTime at || at <= DateTime.Now)
            {
                StatusLine.Text = "Include a future time, like “Remind me to stretch in 20 minutes”.";
                return;
            }
            var preview = $"{plan.Text}\n{at:ddd, d MMM yyyy · h:mm tt} (PC time)\nRepeat · {plan.Repeat}";
            if (!PrivatePrompt.Confirm(Window.GetWindow(this), preview, "Save reminder")) return;
            if (at <= DateTime.Now) { StatusLine.Text = "That time has passed."; return; }
            jobs.Add("reminder", plan.Text, "", at, plan.Repeat);
            refreshJobs();
            audit("Skydive reminder saved");
            StatusLine.Text = $"Reminder saved for {at:ddd d MMM, h:mm tt}.";
        };
    }

    private void MemoryToggled(object sender, RoutedEventArgs e)
    {
        prefs.Skydive.UseMemory = MemoryCheck.IsChecked == true;
        Orchestrator.ResetConversation();
        savePrefs();
        audit(prefs.Skydive.UseMemory ? "Skydive memory enabled" : "Skydive memory disabled");
    }

    private void DrawingMicClicked(object sender, RoutedEventArgs e)
    {
        if (!prefs.VoiceEnabled) { DrawingHint.Text = "Unmute Dot to edit by voice."; return; }
        Orchestrator.ToggleVoiceSession();
    }

    private void WorkspaceClicked(object sender, RoutedEventArgs e)
    {
        if (sender == MemoryButton || sender == SortButton)
            OpenWorkspace(Workspace.Desk, sender == MemoryButton ? "show my memories" : "organize my files");
        else OpenWorkspace(sender == DrawButton ? Workspace.Drawing :
            sender == DocumentsButton ? Workspace.Documents : Workspace.Notes, "");
    }

    private void OpenWorkspace(Workspace target, string request)
    {
        if (disposed || !IsVisible || currentPage != Workspace.Voice) return;
        if (Orchestrator.PendingAction != null || Orchestrator.InDictationMode)
        {
            StatusLine.Text = "Finish your pending action or dictation first.";
            return;
        }
        StopScreenWatch();
        ShowOptions(false);
        try
        {
            if (target == Workspace.Calendar) { StatusLine.Text = calendar(); return; }
            if (CanWatchScreen?.Invoke() != true)
            {
                StatusLine.Text = "Return to local mode to use this workspace.";
                return;
            }
            if (target == Workspace.Reminder) { reminder(request); return; }
            if (!Orchestrator.SwitchWorkspace(target)) return;
            Interlocked.Increment(ref pageGeneration);
            currentPage = target;
            PreviewLine.Text = "";
            PreviewLine.Visibility = Visibility.Collapsed;
            ProviderBadge.Text = target.ToString();
            OptionsButton.Content = "\uE72B";
            System.Windows.Automation.AutomationProperties.SetName(OptionsButton, "Back to Skydive");
            SessionPanel.Visibility = Visibility.Collapsed;
            HudButton.Visibility = Visibility.Collapsed;
            if (target == Workspace.Desk)
            {
                DeskPage.Visibility = Visibility.Visible;
                DeskPage.Open(request);
            }
            if (target == Workspace.Documents)
            {
                DocumentsPage.Visibility = Visibility.Visible;
                DocumentsPage.Open(request);
            }
            if (target == Workspace.Notes)
            {
                NotesPage.Visibility = Visibility.Visible;
                if (request.Length != 0) NotesPage.Start();
            }
            if (target == Workspace.Drawing)
            {
                CanvasPage.Visibility = Visibility.Visible;
                DrawingHint.Text = "Select a shape to edit it.";
                if (request.Length != 0) Sketch.ApplyCommand(request);
            }
            audit("Skydive opened " + target);
        }
        catch (Exception ex) { CloseWorkspace(); StatusLine.Text = ex.Message; }
    }

    private void CloseWorkspace()
    {
        Interlocked.Increment(ref pageGeneration);
        NotesPage.Pause();
        DeskPage.Visibility = DocumentsPage.Visibility = Visibility.Collapsed;
        Sketch.CancelReview();
        Orchestrator.SwitchWorkspace(Workspace.Voice);
        currentPage = Workspace.Voice;
        NotesPage.Visibility = CanvasPage.Visibility = Visibility.Collapsed;
        SessionPanel.Visibility = HudButton.Visibility = Visibility.Visible;
        OptionsButton.Content = "\uE713";
        System.Windows.Automation.AutomationProperties.SetName(OptionsButton, "Skydive options");
        RefreshServiceBadge();
        StatusLine.Text = "Ready for your next question.";
    }
}
