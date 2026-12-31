using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Dot.Core;

namespace Dot;

public partial class PanelWindow
{
    // Internet access is scoped to the selected provider. Never persisted across launches.
    CancellationTokenSource? googleSession;
    bool Online => ProviderView.Visibility == Visibility.Visible;
    bool GoogleActive => !Online && googleSession is { IsCancellationRequested: false };
    bool LocalOnly => !Online && !ProviderView.IsSending && googleSession == null && login == null && googleRequests == 0;
    int googleRequests;
    bool CanControl => LocalOnly && prefs.ComputerControl && !picking && attachment == null;
    bool CanRead(Plan plan) => GoogleActive &&
        google.Accounts.Any(e => (plan.Account == "*" || plan.Account == e) && google.CanRead(e));

    bool MayRun(Job job)
    {
        var plan = Plan.From(job);
        if (plan.IsGoogle) return CanRead(plan);
        return job.Action switch
        {
            "open" or "workflow" => CanControl,
            "reminder" or "ai" => true,
            _ => false
        };
    }

    void RefreshAccess()
    {
        bool local = LocalOnly;
        RefreshBriefingAccess();
        SkydiveView.SetLocalAccess(local && !sessionLocked && !picking && !disposed);
        ModeText.Text = Online ? "Online" : GoogleActive ? "Google online" : local ? "Local" : "Disconnecting";
        ModeText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, local ? "Success" : "Warning");
        ModeLight.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, local ? "Success" : "Warning");
        ModeBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, local ? "SuccessWash" : "WarningWash");
        bool hasRegion = attachment?.Picture?.RefreshArea != null;
        Share.Visibility = ShowIf(local);
        Attach.Visibility = ShowIf(local && !hasRegion);
        Retake.Visibility = ShowIf(local && hasRegion);
        Share.IsEnabled = Attach.IsEnabled = Retake.IsEnabled = local && !picking && busy == null && listening == null;
        RefreshGoogleControls();
        ControlSwitch.IsEnabled = local;
        HandsFreeSwitch.IsEnabled = local && prefs.ComputerControl;
        ControlHint.Text = !local ? "Paused. Return to local mode and turn off Google to control this PC."
            : !prefs.ComputerControl ? "Allow local control to use reviewed actions or open apps by voice."
            : prefs.HandsFreeApps ? "Say “open Chrome” to launch one app immediately. Other actions still need review."
            : "Review app launches before they run. Turn on voice launches to skip review for one spoken app name.";
        SoundButton.Visibility = ShowIf(!Online);
        Mic.Visibility = ShowIf(prefs.VoiceEnabled && local);
        UpdateVoiceHint();
        UpdateCaption();
        RefreshSensing();
    }

    void ControlChanged(object sender, RoutedEventArgs e)
    {
        if (prefs.ComputerControl == (ControlSwitch.IsChecked == true)) return;
        if (!LocalOnly) { ControlSwitch.IsChecked = prefs.ComputerControl; return; }
        prefs.ComputerControl = ControlSwitch.IsChecked == true;
        if (!prefs.ComputerControl) HandsFreeSwitch.IsChecked = false;
        Audit(prefs.ComputerControl ? "Local control enabled" : "Local control disabled");
        SavePreferences();
        RefreshAccess();
        UpdateJobs();
    }

    void HandsFreeChanged(object sender, RoutedEventArgs e)
    {
        bool enable = HandsFreeSwitch.IsChecked == true;
        if (enable == prefs.HandsFreeApps) return;
        if (enable && (!LocalOnly || !prefs.ComputerControl)) { HandsFreeSwitch.IsChecked = false; return; }
        prefs.HandsFreeApps = enable;
        Audit(enable ? "Voice app launches enabled" : "Voice app launches disabled");
        SavePreferences();
        RefreshAccess();
    }

    void CancelAccess()
    {
        SkydiveView.SetLocalAccess(false);
        SkydiveView.StopScreenWatch();
        busy?.Cancel();
        StopListening();
        voice.Stop();
        DropAttachment();
    }

    void RefreshGoogleControls()
    {
        bool enabled = GoogleActive && login == null;
        bool configured = google.IsConfigured;
        GoogleSetup.Visibility = ShowIf(!configured);
        GoogleForm.Visibility = ShowIf(enabled);
        CancelLogin.Visibility = ShowIf(GoogleActive && login != null);
        GooglePermissions.Visibility = ShowIf(configured && GoogleActive);
        GoogleActions.Visibility = ShowIf(Accounts.Children.Count > 0);
        ConnectButton.IsEnabled = EmailButton.IsEnabled = enabled;
        ImportButton.IsEnabled = GoogleEmail.IsEnabled = enabled;
        Accounts.IsEnabled = login == null;
        ReadServices.IsEnabled = SendMailGrant.IsEnabled = CreateEventGrant.IsEnabled =
            MailButton.IsEnabled = EventButton.IsEnabled = enabled && configured;
    }

    void GoogleChanged(object sender, RoutedEventArgs e)
    {
        bool enable = GoogleSwitch.IsChecked == true;
        if (enable != GoogleActive) SetGoogle(enable);
    }
    void SetGoogle(bool enable)
    {
        if (enable && !picking && !Online && googleSession == null)
        {
            CancelAccess();
            googleSession = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            GoogleStatus.Text = "";
        }
        else if (!enable && googleSession != null)
        {
            googleSession.Cancel();
            googleSession.Dispose();
            googleSession = null;
            GoogleEmail.Clear();
            ReadServices.IsChecked = SendMailGrant.IsChecked = CreateEventGrant.IsChecked = false;
            GoogleStatus.Text = "Google offline. Scheduled Google reads are paused.";
        }
        GoogleSwitch.IsChecked = GoogleActive;
        Audit(GoogleActive ? "Google enabled" : "Google disabled");
        RefreshAccess();
        if (GoogleActive && SettingsView.IsVisible)
            GoogleCard.BringIntoView(new Rect(0, 0, 1, SettingsView.ViewportHeight));
        UpdateJobs();
    }

    async Task<string> ReadGoogle(Plan plan, CancellationToken ct)
    {
        if (!CanRead(plan)) throw new InvalidOperationException("Enable Google online and sign in with read access in Settings.");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct, googleSession!.Token);
        var accounts = google.Accounts.Where(email => (plan.Account == "*" || email == plan.Account) && google.CanRead(email)).ToList();
        googleRequests++;
        try
        {
            var sections = new System.Collections.Generic.List<string>();
            foreach (string email in accounts)
            {
                session.Token.ThrowIfCancellationRequested();
                string result;
                try { result = await google.ReadAsync(email, plan.Action, plan.Text, session.Token); }
                catch (InvalidOperationException e) when (accounts.Count > 1) { result = e.Message; }
                session.Token.ThrowIfCancellationRequested();
                sections.Add(email + "\n" + result);
            }
            return string.Join("\n\n", sections);
        }
        finally
        {
            googleRequests--;
            if (!disposed) RefreshAccess();
        }
    }

    void ToggleSound(object sender, RoutedEventArgs e)
    {
        prefs.VoiceEnabled = sender == VoiceSwitch ? VoiceSwitch.IsChecked == true : !prefs.VoiceEnabled;
        if (!prefs.VoiceEnabled)
        {
            prefs.Speak = false;
            Speak.IsChecked = false;
            StopListening();
            voice.Stop();
            SkydiveView.Orchestrator.StopAll();
        }
        SkydiveView.RefreshVoiceGate();
        SkydiveSettingsView.RefreshSampleHint();
        UpdateVoice();
        Audit(prefs.VoiceEnabled ? "Microphone enabled" : "Microphone muted");
        SavePreferences();
    }

    void UpdateVoice()
    {
        var on = prefs.VoiceEnabled;
        VoiceSwitch.IsChecked = on;
        Speak.IsEnabled = on && !WindowPrivacy.Enabled;
        Speak.IsChecked = Speak.IsEnabled && prefs.Speak;
        Mic.Visibility = ShowIf(on && LocalOnly);
        TapToTalk.IsHitTestVisible = TapToTalk.IsTabStop = on;
        UpdateVoiceHint();
        SoundButton.Content = on ? "\uE720" : "\uE74F";
        SoundButton.ToolTip = on ? "Turn off microphone and speech" : "Voice off · Click to enable microphone";
        AutomationPropertiesName(SoundButton, SoundButton.ToolTip.ToString()!);
        RefreshSensing();
    }

    void UpdateVoiceHint()
    {
        WelcomeHint.Text = !prefs.VoiceEnabled ? "Voice is off. Type a question below."
            : GoogleActive ? "Voice paused. Tap the orb for Google settings."
            : !LocalOnly ? "Voice is available in local mode."
            : prefs.HandsFreeApps && CanControl ? "Tap the orb and say “open Chrome”."
            : "Type below or tap the orb to talk.";
    }
}
