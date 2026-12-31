using System;
using System.Windows;
using System.Windows.Threading;
using Dot.Briefing;

namespace Dot;

public partial class PanelWindow
{
    bool BriefingAllowed => !disposed && !sessionLocked && !picking && !IsListening && LocalOnly &&
        !SkydiveSettingsView.IsGoogleBusy && WindowState != WindowState.Minimized &&
        (!WindowPrivacy.Enabled || WindowPrivacy.Available);

    void InitializeBriefing()
    {
        BriefingHost.Allowed = () => BriefingAllowed && IsVisible;
        BriefingHost.Audit = Audit;
        BriefingHost.ReadAgenda = () => WorkAgenda.Read(store.Jobs, DateTime.Now, MayRun);
        BriefingHost.BackRequested += ShowJobs;
        SkydiveView.ShowBriefing = () => OpenBriefing(BriefingTopic.Overview);
        var engine = SkydiveView.Orchestrator;
        engine.PresentBriefing = (topic, token) => Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || !BriefingAllowed || !engine.LocalAccess ||
                engine.Provider != "Local" || engine.PendingAction != null || SkydiveView.IsScreenWatching ||
                bubble?.HiddenByUser == true) return false;
            if (!IsVisible) bubble?.OpenPanel();
            return OpenBriefing(topic);
        }, DispatcherPriority.Background, token).Task;
        engine.Aborted += () =>
        {
            if (Dispatcher.CheckAccess()) CloseBriefing();
            else Dispatcher.BeginInvoke(CloseBriefing);
        };
    }

    void BriefingClick(object sender, RoutedEventArgs e) => OpenBriefing(BriefingTopic.Overview);

    bool OpenBriefing(BriefingTopic topic)
    {
        if (!BriefingAllowed || !IsVisible || SkydiveView.Orchestrator.PendingAction != null)
            return false;
        ShowJobs();
        if (!BriefingAllowed) return false;
        JobsView.Visibility = Visibility.Collapsed;
        BriefingHost.Open(topic);
        return true;
    }

    void RefreshBriefingAccess()
    {
        if (!BriefingAllowed) CloseBriefing();
        BriefingButton.IsEnabled = BriefingAllowed;
        BriefingHint.Text = BriefingAllowed ? "PC health, routines and notifications" :
            "Return to local mode and check privacy settings";
    }

    void CloseBriefing()
    {
        if (BriefingHost.Visibility != Visibility.Visible) return;
        BriefingHost.Close();
        JobsView.Visibility = Visibility.Visible;
    }
}
