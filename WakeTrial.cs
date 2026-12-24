using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Dot;

public partial class PanelWindow
{
    DispatcherTimer? trialTimer;
    readonly Stopwatch trialDuration = new();
    TimeSpan trialCpu;
    int detections, repeats, lastAttempt;
    internal bool TestingWake => trialTimer != null;
    int Attempt => (int)(trialDuration.Elapsed.TotalSeconds / 6) + 1;

    void TrialClicked(object sender, RoutedEventArgs e)
    {
        if (TestingWake) { FinishTrial(false); return; }
        if (!CanWake || !SettingsView.IsVisible) return;
        detections = repeats = lastAttempt = 0;
        using var process = Process.GetCurrentProcess();
        trialCpu = process.TotalProcessorTime;
        trialDuration.Restart();
        trialTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        trialTimer.Tick += (_,_) => DisplayTrial();
        TrialButton.Content = "Stop test";
        VoiceTest.IsEnabled = false;
        TrialButton.IsEnabled = true;
        WakeSensitivity.IsEnabled = false;
        trialTimer.Start();
        Audit("Wake test started");
        DisplayTrial();
    }
    void EndTrialIfPaused()
    {
        if (TestingWake && (!CanWake || !SettingsView.IsVisible)) FinishTrial(false);
    }
    bool CountWakeTrial()
    {
        if (!TestingWake) return false;
        if (Attempt > 10) return true;
        if (lastAttempt == Attempt) repeats++;
        else { lastAttempt = Attempt; detections++; }
        DisplayTrial();
        return true;
    }
    void DisplayTrial()
    {
        if (Attempt > 10) { FinishTrial(true); return; }
        TrialResult.Text = $"Try {Attempt} of 10  ·  " + (lastAttempt == Attempt ? "Heard. Wait for the next try." : "Say “Hey Dot” once now.") +
            $"\n{detections} heard  ·  {6 - (int)trialDuration.Elapsed.TotalSeconds % 6}s left in this try";
    }
    void FinishTrial(bool complete)
    {
        trialTimer?.Stop();
        trialTimer = null;
        trialDuration.Stop();
        using var process = Process.GetCurrentProcess();
        var use = (process.TotalProcessorTime - trialCpu).TotalSeconds / (Environment.ProcessorCount * Math.Max(.1,trialDuration.Elapsed.TotalSeconds));
        TrialButton.Content = "Test 10 times";
        VoiceTest.IsEnabled = CanUseVoice && busy == null && listening == null && !picking;
        WakeSensitivity.IsEnabled = true;
        TrialResult.Text = complete ? $"{detections}/10 tries heard  ·  {repeats} extra triggers\nDot averaged {use:P1} of total CPU during this test." : "Test stopped.";
        Audit(complete ? "Wake test completed" : "Wake test stopped");
    }
}
