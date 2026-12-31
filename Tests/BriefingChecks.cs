using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Dot.Briefing;
using Dot.Core;

namespace Dot;

internal static class BriefingChecks
{
    static void Check(bool passed, string detail)
    {
        if (!passed) throw new InvalidOperationException("Briefing: " + detail);
    }

    static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    internal static void Panel(PanelWindow panel, Preferences prefs, Action<string> snap)
    {
        var now = new DateTime(2026, 6, 3, 10, 12, 0);
        Job Item(string action, int hours, bool enabled = true) =>
            new(hours.ToString(), action, "Secret payload", "fixture@example.org", now.AddHours(hours), "once", enabled);
        var plan = WorkAgenda.Read([Item("ai", 48), Item("reminder", 2), Item("gmail", -1),
            Item("Secret label", 20), Item("workflow", 1, false)], now, job => job.Action != "gmail");
        Check(plan.Rows.Count == 3 && plan.Rows[0] is { Time: "Due now", Waiting: true, Label: "Gmail" } &&
            plan.Rows[1].Label == "Reminder" && plan.Rows[2].Label == "Routine" &&
            plan.Summary.Contains("2 due") && plan.Summary.Contains("1 paused") &&
            plan.Rows.All(r => !r.ToString().Contains("Secret") && !r.ToString().Contains("@")),
            "agenda order, visibility, waiting for access, no account or payload");
        Check(WorkAgenda.Read([], now, _ => throw new Exception()).Rows.Count == 0, "empty agenda");

        var host = panel.BriefingHost;
        var getVitals = host.ReadVitals;
        var getCounts = host.ReadCounts;
        var writeAudit = host.Audit;
        var log = new List<string>();
        int checks = 0, reads = 0, history = prefs.History.Count, messages = panel.Messages.Children.Count;
        var pc = new PcVitals(23, 62, 3.0, 8.0, 78, true, [new("C:", 14.9, 120), new("D:", 108, 450)], new(0, 3, 14, 0));
        var counts = new NotificationSummary(7, [new("Mail", 5), new("செய்திகள்", 2)]);
        host.ReadVitals = _ => { checks++; return Task.FromResult(pc); };
        host.ReadCounts = _ => { reads++; return Task.FromResult(counts); };
        host.Audit = log.Add;
        try
        {
            Click(panel.BriefingButton);
            Check(host.IsVisible && !panel.JobsView.IsVisible && checks == 1 && reads == 0 &&
                host.AgendaItems.Items.Count == 1 && host.Metrics.Items.Count == 3 && host.Live.IsChecked == false,
                "local entry and no implicit notification read");
            snap("Briefing");
            host.Live.IsChecked = true;
            Click(host.RefreshButton);
            Check(checks == 2 && reads == 0, "live mode and refresh do not touch notifications");
            Click(host.Back);
            Check(!host.IsVisible && host.Live.IsChecked == false && host.Metrics.Items.Count == 0 &&
                panel.JobsView.IsVisible, "back closes and clears");
            Click(panel.BriefingButton);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            host.Back.RaiseEvent(escape);
            Check(escape.Handled && panel.JobsView.IsVisible && !host.IsVisible, "Escape returns to routines");
            Click(panel.TabChat);
            panel.Input.Text = "Show my notifications";
            Click(panel.Send);
            Check(host.IsVisible && host.Sections.Children[0] == host.NotificationCard && reads == 0 &&
                panel.Messages.Children.Count == messages, "chat opens opt-in without a chat transcript");
            Click(host.ShowCounts);
            Check(reads == 1 && host.Apps.Items.Count == 2 && !host.ShowCounts.IsVisible, "one click, one check");
            snap("BriefingCounts");
            Click(host.RefreshButton);
            Check(reads == 1, "PC refresh does not repeat consent");
            Click(host.ClearCounts);
            Check(host.Apps.Items.Count == 0 && host.ShowCounts.IsVisible, "clear removes counts");
            var pending = new TaskCompletionSource<NotificationSummary>();
            CancellationToken token = default;
            host.ReadCounts = ct => { token = ct; return pending.Task; };
            Click(host.ShowCounts);
            Click(panel.TabSettings);
            Check(token.IsCancellationRequested && !host.IsVisible, "tab switch cancels pending access");
            Click(panel.TabJobs);
            Click(panel.BriefingButton);
            pending.SetResult(counts);
            Pump();
            Check(host.Apps.Items.Count == 0 && host.ShowCounts.IsVisible, "discard late counts on reopen");
            var cancelled = new TaskCompletionSource<NotificationSummary>();
            host.ReadCounts = ct => { token = ct; return cancelled.Task; };
            Click(host.ShowCounts);
            Click(host.ClearCounts);
            Check(token.IsCancellationRequested, "Cancel revokes the pending one-shot check");
            cancelled.SetResult(counts);
            Pump();
            Check(host.Apps.Items.Count == 0 && host.ShowCounts.IsVisible, "ignore results after Cancel");
            var late = new TaskCompletionSource<PcVitals>();
            host.ReadVitals = ct => { token = ct; return late.Task; };
            Click(host.RefreshButton);
            panel.Hide();
            Check(token.IsCancellationRequested && host.Metrics.Items.Count == 0, "hide cancels PC checks");
            panel.Show();
            late.SetResult(pc);
            Pump();
            Check(!host.IsVisible && host.Metrics.Items.Count == 0, "no stale readings on restore");
            host.ReadVitals = _ => Task.FromResult(pc with { BatteryPercent = 10, PluggedIn = false,
                MemoryUsedPercent = 95, Drives = [new("C:", 1, 100)] });
            Click(panel.TabSkydive);
            panel.UpdateLayout();
            var sky = panel.SkydiveView;
            Check(sky.OpenBriefingButton.IsVisible, $"shortcut {sky.OpenBriefingButton.Visibility}, " +
                $"bar {sky.VisionBar.IsVisible}, local {sky.Orchestrator.LocalAccess}, " +
                $"chat {sky.Orchestrator.ConversationMode}, provider {sky.Orchestrator.Provider}");
            Click(panel.SkydiveView.OpenBriefingButton);
            Check(host.IsVisible && host.Sections.Children[0] == host.ComputerCard, "Skydive shortcut opens overview");
            Click(panel.TabSkydive);
            var turn = panel.SkydiveView.Orchestrator.SimulateUtteranceAsync("இன்று என்ன வேலை?");
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (!turn.IsCompleted && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(5); }
            Check(turn.IsCompletedSuccessfully && host.IsVisible && host.Sections.Children[0] == host.TodayCard &&
                host.Advice.Text.Contains("charger") && host.Advice.Text.Contains("C:") && host.Advice.Text.Contains("Memory"),
                "final Tamil voice request and low resource hints");
            panel.SkydiveView.Orchestrator.StopAll();
            Check(!host.IsVisible && panel.JobsView.IsVisible, "Stop closes the panel");
            Check(prefs.History.Count == history && log.Count > 0 &&
                !log.Any(x => x.Contains("Mail") || x.Contains("செய்திகள்") || x.Contains("GiB") || x.Contains("stretch")),
                "no personal readings in audit or history");
        }
        finally
        {
            Click(panel.TabJobs);
            host.Audit = writeAudit;
            host.ReadVitals = getVitals;
            host.ReadCounts = getCounts;
        }
        Console.WriteLine("PASS briefing UI, local schedule, refresh, opt-in, delayed replies, Tamil final turn, hide and Stop");
    }
}
