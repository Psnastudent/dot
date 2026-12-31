using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace Dot;

public partial class PanelWindow
{
    bool sensingInitialized, sessionLocked;
    CancellationTokenSource? wakeSession;
    string? wakeIssue;
    volatile int wakeThreshold = 50;
    bool readyForWake;

    bool CanUseVoice => prefs.VoiceEnabled && LocalOnly && !sessionLocked;
    bool CanWake => !disposed && CanUseVoice && prefs.WakeWord && !picking &&
        bubble is { IsVisible: true, HiddenByUser: false } &&
        busy == null && listening == null && !voice.Speaking &&
        !SkydiveView.Orchestrator.IsBusy;

    internal void PauseWakeForSkydive()
    {
        wakeSession?.Cancel();
        RefreshSensing();
    }

    void WakeChanged(object sender, RoutedEventArgs e)
    {
        wakeIssue = null;
        prefs.WakeWord = CanUseVoice && WakeSwitch.IsChecked == true;
        Audit(prefs.WakeWord ? "Wake word enabled" : "Wake word disabled");
        RefreshSensing();
        SavePreferences();
    }

    internal void RefreshSensing()
    {
        if (disposed) return;
        if (!sensingInitialized && bubble != null)
        {
            sensingInitialized = true;
            WakeSensitivity.Value = wakeThreshold = Math.Clamp(prefs.WakeSensitivity,0,100);
            WakeSensitivity.ValueChanged += (_,_) =>
            {
                prefs.WakeSensitivity = wakeThreshold = (int)WakeSensitivity.Value;
                SavePreferences();
            };
            voice.PlaybackEnded += () => Dispatcher.BeginInvoke(RefreshSensing);
            SystemEvents.SessionSwitch += SessionChanged;
            lifetime.Token.Register(() => SystemEvents.SessionSwitch -= SessionChanged);
        }
        RefreshWatch();
        if (!CanUseVoice)
        {
            StopListening();
            VoiceTestResult.Text = "";
            ClearAlternateSpeech();
            voice.Stop();
        }
        VoiceTest.IsEnabled = CanUseVoice && busy == null && listening == null && !picking && !TestingWake;
        VoiceTestHint.Text = GoogleActive ? "Turn off Google online to test voice."
            : !prefs.VoiceEnabled ? "Enable the microphone to test voice."
            : "See what Dot hears. No actions run.";
        if (!prefs.VoiceEnabled) prefs.WakeWord = false;
        WakeSwitch.IsEnabled = CanUseVoice;
        WakeSwitch.IsChecked = prefs.WakeWord;
        EndTrialIfPaused();
        bubble?.SetWakeIndicator(readyForWake && CanWake);
        WakeHint.Text = wakeIssue ?? (!CanUseVoice ? "Available with voice on in local mode."
            : !prefs.WakeWord ? "Keeps the microphone on in local mode, even with chat closed."
            : !CanWake ? "“Hey Dot” is paused."
            : !readyForWake ? "Starting the local wake detector…"
            : "Say “Hey Dot”, wait for “Listening…”, then speak. " +
              (CanControl && prefs.HandsFreeApps ? "Try “open Chrome”." : "Review your words before sending."));
        if (!CanWake) wakeSession?.Cancel();
        else if (wakeSession == null) _ = WaitForWake();
    }

    void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        bool? locked = e.Reason switch
        {
            SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or
                SessionSwitchReason.RemoteDisconnect => true,
            SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or
                SessionSwitchReason.RemoteConnect => false,
            _ => null
        };
        if (locked == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            sessionLocked = locked.Value;
            RefreshBriefingAccess();
            SkydiveView.SetLocalAccess(LocalOnly && !sessionLocked && !picking);
            if (sessionLocked)
            {
                CancelPicker();
                DropAttachment();
                SkydiveView.StopScreenWatch();
                ProviderView.SignOut();
                if (ProviderView.Visibility == System.Windows.Visibility.Visible) SelectTab(TabChat);
                SkydiveView.Orchestrator.StopAll();
            }
            RefreshSensing();
        });
    }

    async Task WaitForWake()
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        wakeSession = session;
        try
        {
            await voice.WaitForWakeAsync(() => wakeThreshold, () => Dispatcher.BeginInvoke(() =>
            {
                if (wakeSession == session && !session.IsCancellationRequested)
                {
                    readyForWake = true;
                    RefreshSensing();
                }
            }), session.Token);
            if (session.IsCancellationRequested || !CanWake ||
                OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return;
            Audit("Wake word heard");
            if (CountWakeTrial()) return;
            if (prefs.Skydive.WakeToSkydive)
            {
                Dot.Skydive.InputDriver.CaptureForegroundIfExternal();
                SkydiveView.StartVoiceFromWake();
                return;
            }
            bubble!.OpenPanel();
            SelectTab(TabChat);
            if (CanWake && !session.IsCancellationRequested && ChatView.IsVisible)
                Dictate(this, new RoutedEventArgs());
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (session.IsCancellationRequested || disposed) return;
            prefs.WakeWord = false;
            wakeIssue = ex.Message;
            SavePreferences();
        }
        finally
        {
            readyForWake = false;
            wakeSession = null;
            RefreshSensing();
        }
    }
}
