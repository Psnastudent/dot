using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Dot.Core;

namespace Dot;

public partial class PanelWindow
{
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    void Tick(object? sender, EventArgs args)
    {
        if (disposed) return;
        try
        {
            if (!store.Jobs.Any(j => j.Enabled && j.Next <= DateTime.Now && MayRun(j))) return;
            var due = store.TakeDue(DateTime.Now, MayRun);
            UpdateJobs();
            foreach (var job in due) _ = RunRoutine(Plan.From(job));
        }
        catch (Exception ex)
        {
            timer.Stop();
            Reply($"Scheduling stopped. {ex.Message} Reopen Dot after fixing the problem.");
            bubble?.Notify("Scheduling stopped", "Check Dot for details.");
        }
    }

    static string DescribeWorkflow(Plan plan)
    {
        var start = plan.Next ?? DateTime.Now;
        return string.Join("\n", Workflows.Steps(plan.Text, start).Select((step,i) => $"{i+1}. " + (step.Action switch
        {
            "open" => "Open " + step.Text,
            "minimize" or "maximize" or "restore" => char.ToUpperInvariant(step.Action[0]) + step.Action[1..] + " " + step.Text,
            "note" => "Save a local note · " + step.Text,
            "status" => "Read battery, memory and D: space",
            "reminder" => $"Remind after {(step.Next!.Value - start).TotalMinutes:0.##} min · {step.Text}",
            _ => throw new ArgumentException("Unknown local step.")
        })));
    }

    string ExecuteWorkflow(Plan workflow)
    {
        var results = new List<string>();
        foreach (var step in Workflows.Steps(workflow.Text, DateTime.Now))
        {
            if (!CanControl) throw new InvalidOperationException("Local control paused.");
            Audit("Workflow step · " + step.Action);
            switch (step.Action)
            {
                case "open": results.Add(Requests.Launch(step.Text)); break;
                case "minimize" or "maximize" or "restore": results.Add(DesktopApps.ChangeWindow(step)); break;
                case "status": results.Add(Workflows.SystemStatus()); break;
                case "note":
                    prefs.Notes.Insert(0, step.Text);
                    prefs.Save(directory);
                    results.Add("Note saved under Routines.");
                    break;
                case "reminder":
                    var job = store.Add("reminder", step.Text, "", step.Next!.Value, "once");
                    results.Add($"Reminder set for {job.Next:ddd d MMM, h:mm:ss tt} · {step.Text}");
                    break;
                default: throw new InvalidOperationException("Unknown step.");
            }
        }
        UpdateJobs();
        return string.Join("\n",results);
    }

    async Task RunRoutine(Plan plan)
    {
        var title = plan.Action == "reminder" ? "Reminder" : plan.Title;
        string result;
        bool success;
        try
        {
            result = await RunAction(plan, lifetime.Token);
            success = true;
        }
        catch (OperationCanceledException) when (disposed) { return; }
        catch (Exception ex)
        {
            success = false;
            result = "Could not run this routine. " + ex.Message;
        }
        if (disposed) return;
        prefs.History.Insert(0, new Run(DateTime.Now, title, result));
        Audit((success ? "Routine completed · " : "Routine failed · ") + plan.Action);
        if (prefs.History.Count > 20) prefs.History.RemoveRange(20, prefs.History.Count - 20);
        SavePreferences();
        UpdateRuns();
        Reply(title + "\n" + result);
        bubble?.Notify(success ? "Dot  ·  " + plan.Label : "Dot  ·  Routine failed",
            success && plan.Action == "reminder" ? result : "Open Dot to see the result in Routines.");
    }

    void EditRoutine(object sender, RoutedEventArgs e)
    {
        FormHint.Text = "";
        TimeInput.Text = "Every weekday at 9 am";
        Payload.Clear();
        ActionPicker.SelectedIndex = 0;
        Editor.Visibility = Visibility.Visible;
        JobsView.ScrollToHome();
        Payload.Focus();
    }

    void CancelRoutine(object sender, RoutedEventArgs e) => Editor.Visibility = Visibility.Collapsed;

    void ActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActionPicker.SelectedValue is not string key) return;
        Payload.Clear();
        PayloadLabel.Text = key switch
        {
            "reminder" => "What should I remind you about?",
            "open" => "Choose up to six names, separated by commas. " + Requests.AppList,
            "workflow" => "Join up to six local steps with “then”. Try “open Notepad then remind me to stretch in 25 minutes”.",
            "ai" => "What should I write or explain?",
            "gmail" => "Optional Gmail search. Leave blank for unread mail.",
            "drive" => "Optional filename prefix. Leave blank for recent files.",
            _ => ""
        };
        PayloadLabel.Visibility = Payload.Visibility = ShowIf(PayloadLabel.Text.Length > 0);
        PreviewTime(sender, null);
    }

    void PreviewTime(object sender, TextChangedEventArgs? e)
    {
        if (TimeHint == null || TimeInput == null) return;
        var plan = new Plan(ActionPicker.SelectedValue as string ?? "", "", prefs.Account);
        var example = "Try “in 10 minutes”, “Tuesday at 4 pm” or “daily at 8 am”.";
        TimeHint.Text = When.TryParse(TimeInput.Text, DateTime.Now, out var next, out var repeat)
            ? (plan with { Next = next, Repeat = repeat }).Details : example;
    }

    void SaveRoutine(object sender, RoutedEventArgs e)
    {
        try
        {
            string action = (string)ActionPicker.SelectedValue;
            string text = Payload.Text.Trim();
            if (action is "ai" or "reminder" && text.Length == 0) throw new ArgumentException("Enter a message first.");
            if (action is "open" or "workflow" && !CanControl)
                throw new ArgumentException("Enable local computer control in Settings. Turn off Google online and remove any attachment first.");
            if (action == "open") text = Requests.NormalizeTargets(text);
            if (!When.TryParse(TimeInput.Text, DateTime.Now, out var next, out var repeat))
                throw new ArgumentException("Enter a future time such as tomorrow at 9 am.");
            bool cloud = new Plan(action).IsGoogle;
            if (cloud && !CanRead(new Plan(action, text, prefs.Account))) throw new ArgumentException("Enable Google online and sign in with service access in Settings first.");
            if (action == "workflow")
            {
                var plan = new Plan(action, text, "", next, repeat);
                string details = DescribeWorkflow(plan);
                Editor.Visibility = Visibility.Collapsed;
                SelectTab(TabChat);
                Preview(plan);
                return;
            }
            store.Add(action, text, cloud ? prefs.Account : "", next, repeat);
            Audit("Routine scheduled · " + action);
            Editor.Visibility = Visibility.Collapsed;
            UpdateJobs();
        }
        catch (Exception ex) { FormHint.Text = ex.Message; }
    }

    void UpdateJobs()
    {
        JobList.Children.Clear();
        var jobs = store.Jobs;
        if (jobs.Count == 0)
            JobList.Children.Add(new Border { Style = Theme("Box"), Child = new TextBlock { Text = "No routines yet. Add one here or ask Dot in chat.", Style = Theme("Muted") } });
        foreach (Job job in jobs)
        {
            var plan = Plan.From(job);
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = plan.Title, FontWeight = FontWeights.SemiBold });
            body.Children.Add(new TextBlock { Text = (!job.Enabled ? "Paused  ·  " : !MayRun(job) ? "Waiting for access  ·  " : "") + plan.Details,
                Style = Theme("Muted"), Margin = new Thickness(0,4,0,10) });
            var controls = new WrapPanel();
            void Add(string label, Action click)
            {
                var button = new Button { Content = label, Padding = new Thickness(11,6,11,6), Margin = new Thickness(0,0,5,0) };
                button.SetResourceReference(Control.BackgroundProperty, label == "Remove" ? "DangerWash" : "Wash");
                button.SetResourceReference(Control.ForegroundProperty, label == "Remove" ? "Danger" : "Accent");
                button.Click += (_, _) =>
                {
                    try { click(); Audit("Routine option · " + label); UpdateJobs(); }
                    catch (Exception ex) { PrivatePrompt.Inform(this, ex.Message); }
                };
                controls.Children.Add(button);
            }
            Add("Run now", () =>
            {
                SelectTab(TabChat);
                if (plan.Action is "workflow" or "open" || plan.IsGoogle) Preview(plan with { Next = null, Repeat = "once" });
                else _ = RunRoutine(plan);
            });
            Add(job.Enabled ? "Pause" : "Resume", () => store.SetEnabled(job.Id, !job.Enabled));
            Add("Remove", () =>
            {
                if (PrivatePrompt.Confirm(this, $"Remove this routine?\n\n{plan.Title}"))
                    store.Remove(job.Id);
            });
            body.Children.Add(controls);
            JobList.Children.Add(new Border { Style = Theme("Box"), Child = body });
        }
        UpdateRuns();
        Notes.Children.Clear();
        if (prefs.Notes.Count == 0)
            Notes.Children.Add(new TextBlock { Style = Theme("Muted"), Text = "Say “Take a note” followed by your message." });
        foreach (var note in prefs.Notes)
        {
            var body = new DockPanel();
            var remove = new Button { Content = "Remove", Padding = new Thickness(9,5,9,5), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(remove,Dock.Right);
            remove.Click += (_,_) =>
            {
                if (!PrivatePrompt.Confirm(this, "Remove this note?\n\n" + note)) return;
                prefs.Notes.Remove(note);
                Audit("Local note removed");
                SavePreferences();
                UpdateJobs();
            };
            body.Children.Add(remove);
            body.Children.Add(new TextBox { Text = note, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Padding = new Thickness(3), Margin = new Thickness(0,0,7,0) });
            Notes.Children.Add(new Border { Style = Theme("Box"), Child = body });
        }
    }

    void ClearRuns(object sender, RoutedEventArgs e)
    {
        if (!PrivatePrompt.Confirm(this, "Clear the local activity list? This keeps scheduled routines.")) return;
        prefs.History.Clear();
        Audit("Routine activity cleared");
        SavePreferences();
        UpdateRuns();
    }

    void UpdateRuns()
    {
        Runs.Children.Clear();
        ClearHistory.Visibility = ShowIf(prefs.History.Count > 0);
        if (prefs.History.Count == 0)
            Runs.Children.Add(new TextBlock { Text = "The last 20 results will appear here.", Style = Theme("Muted") });
        foreach (var run in prefs.History)
        {
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = run.At.ToString("ddd d MMM  ·  h:mm tt"), Style = Theme("Muted") });
            body.Children.Add(new TextBlock { Text = run.Title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,3,0,5) });
            body.Children.Add(new TextBox { Text = run.Result, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(0) });
            Runs.Children.Add(new Border { Style = Theme("Box"), Child = body });
        }
    }
}
