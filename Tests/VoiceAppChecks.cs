using System;
using System.Collections.Generic;
using System.Linq;
using System.Speech.Recognition;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Dot;

internal static class VoiceAppChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Voice app check failed: " + message);
    }

    internal static void Run()
    {
        var agree = VoiceInput.Resolve("Open Google Chrome.", .93f, "open chrome", .91f);
        Check(!agree.Review && agree.Alternative == null, "agreeing command aliases");
        var correction = VoiceInput.Resolve("Open crumb", .81f, "open chrome", .92f);
        Check(correction.Review && correction.Text == "open chrome" && correction.Alternative == "Open crumb",
            "alternate short command needs approval");
        var conflict = VoiceInput.Resolve("open Chrome", .95f, "open Word", .94f);
        Check(conflict.Review && conflict.Alternative == "open Word", "conflicting apps cannot launch");
        Check(VoiceInput.Resolve("open Chrome", .94f, "do not open chrome", .96f).Review, "missing negation");
        Check(VoiceInput.Resolve("", 0, "open chrome", .99f).Review, "Windows rejected the words");
        Check(VoiceInput.Resolve("open crumb", .65f, "", 0, ["open chrome"]).Review,
            "a Windows alternative never launches directly");
        Check(VoiceInput.Resolve("open Chrome", .92f, "", 0).Text == "open Chrome", "Windows-only fallback");
        Check(VoiceInput.Resolve("a blue tree", .43f, "a blue train", .96f).Text == "a blue train",
            "second reading can correct unclear dictation");
        foreach (var phrase in new[] { "Open Chrome", "Hey Dot, open Google Chrome.", "launch chrome browser", "please start Calculator" })
            Check(VoiceApps.Match(phrase) == (phrase.EndsWith("Calculator") ? "Calculator" : "Chrome"), phrase);
        foreach (var phrase in new[] { "open", "open chrome and paint", "open Chrome, Chrome", "open chrome.exe",
            "schedule open chrome", "do not open Chrome", "open https://example.test", "open Chrome example.com",
            "open chrome --incognito", "open Chrome then check my pc", "open Chrome tomorrow", "open chrome\nopen calc" })
            Check(VoiceApps.Match(phrase) == null, "rejected " + phrase);
        foreach (var info in SpeechRecognitionEngine.InstalledRecognizers().Where(r => r.Culture.TwoLetterISOLanguageName == "en"))
        {
            using var engine = new SpeechRecognitionEngine(info);
            engine.SetInputToNull();
            engine.LoadGrammar(new DictationGrammar());
            engine.LoadGrammar(VoiceApps.Grammar(info.Culture));
            var recognized = engine.EmulateRecognize("open google chrome");
            Check(recognized != null && VoiceApps.Match(recognized.Text) == "Chrome", "Windows speech grammar");
            Console.WriteLine($"PASS Windows {info.Culture.Name} recognized simulated open Google Chrome");
        }
    }

    internal static void CheckPanel(PanelWindow panel, List<string> opened, Preferences prefs, string folder, Action<string> snap)
    {
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Say(string text, float confidence = .95f, bool allowedAtStart = true) =>
            panel.AcceptSpeech(new VoiceInput(text, confidence), allowedAtStart).GetAwaiter().GetResult();
        void Reset() => Click(panel.Clear);
        Reset();
        panel.ControlSwitch.IsChecked = true;
        Check(!prefs.HandsFreeApps, "requires separate opt-in");
        Say("Open Chrome");
        Check(opened.Count == 0 && panel.Messages.Children.OfType<WrapPanel>().Any(), "review when opt-in is off");
        Reset();
        panel.HandsFreeSwitch.IsChecked = true;
        Check(prefs.HandsFreeApps && Preferences.Load(folder, prefs.Secrets).HandsFreeApps, "opt-in saved");
        Click(panel.TabSettings);
        panel.DictateOnce((ready, token) =>
        {
            ready();
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(panel.ListeningHint.Text.Contains("Nothing will run"), "safe test indicator");
            return Task.FromResult(new VoiceInput("open Chrome", .99f));
        }, testOnly: true).GetAwaiter().GetResult();
        Check(opened.Count == 0 && panel.Input.Text == "" && panel.VoiceTestResult.Text.Contains("open Chrome")
            && panel.Messages.Children.Count == 0, "voice test is isolated even with hands-free enabled");
        snap("VoiceTest");
        Click(panel.TabChat);
        Check(panel.VoiceTestResult.Text == "", "test transcript cleared on exit");
        panel.AcceptSpeech(VoiceInput.Resolve("Open crumb", .92f, "open chrome", .94f), true).GetAwaiter().GetResult();
        Check(opened.Count == 0 && panel.Messages.Children.OfType<WrapPanel>().Any(), "correction stays a preview");
        Reset();
        panel.AcceptSpeech(new VoiceInput("my blue tree", .72f, "my blue train"), true).GetAwaiter().GetResult();
        Check(panel.AlternateSpeech.IsVisible, "alternative offered");
        Click(panel.AlternateSpeech);
        Check(panel.Input.Text == "my blue train" && !panel.AlternateSpeech.IsVisible && opened.Count == 0,
            "selecting a reading only edits the draft");
        Reset();
        panel.AcceptSpeech(new VoiceInput("my blue tree", .72f, "my blue train"), true).GetAwaiter().GetResult();
        panel.Input.Text = "edited";
        Click(panel.AlternateSpeech);
        Check(panel.Input.Text == "edited" && !panel.AlternateSpeech.IsVisible, "editing dismisses stale alternative");
        Reset();
        panel.DictateOnce((ready, token) =>
        {
            Check(panel.IsListening && !panel.Send.IsEnabled && panel.VoiceState.Text.StartsWith("Starting"), "starting microphone");
            ready();
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Check(panel.VoiceState.Text == "Listening…" && !token.IsCancellationRequested, "listening after ready");
            return Task.FromResult(new VoiceInput("Open Google Chrome.", .95f));
        }).GetAwaiter().GetResult();
        Check(opened.SequenceEqual(["Chrome"]) && panel.Input.Text.Length == 0, "one immediate app launch");
        Reset();
        panel.DictateOnce((_, token) =>
        {
            Click(panel.Mic);
            Check(token.IsCancellationRequested, "cancel stops dictation");
            return Task.FromResult(new VoiceInput("open Chrome", .96f));
        }).GetAwaiter().GetResult();
        Check(opened.Count == 1 && !panel.IsListening, "cancelled command cannot launch");
        Say("open Chrome", .23f);
        Check(opened.Count == 1 && panel.Messages.Children.OfType<WrapPanel>().Any(), "review low confidence");
        Reset();
        Say("open Chrome", allowedAtStart: false);
        Check(opened.Count == 1, "no permission at start");
        Reset();
        Say("open Chrome then open Notepad");
        Check(panel.Input.Text.Contains("then") && opened.Count == 1, "workflows stay in the editor");
        Reset();
        panel.Input.Text = "my draft";
        Say("open Chrome");
        Check(panel.Input.Text.StartsWith("my draft") && opened.Count == 1, "do not replace a draft");
        Reset();
        panel.Input.Text = "open Chrome";
        Click(panel.Send);
        Check(opened.Count == 1 && panel.Messages.Children.OfType<WrapPanel>().Any(), "typed request still requires review");
        Reset();
        typeof(PanelWindow).GetMethod("SetAttachment", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(panel, [PrivacyChecks.Example()]);
        Say("open Chrome");
        Check(opened.Count == 1 && panel.Input.Text == "open Chrome", "voice over an attachment is dictation only");
        Reset();
        panel.GoogleSwitch.IsChecked = true;
        Say("open Chrome");
        Check(opened.Count == 1 && !panel.HandsFreeSwitch.IsEnabled && !panel.VoiceTest.IsEnabled &&
            panel.VoiceTestHint.Text.Contains("Turn off Google"), "Google pauses hands-free control");
        Click(panel.TapToTalk);
        Check(panel.SettingsView.IsVisible && panel.GoogleStatus.Text.Contains("Turn off Google"), "online voice explains pause");
        panel.GoogleSwitch.IsChecked = false;
        Click(panel.TabChat);
        panel.ControlSwitch.IsChecked = false;
        Say("open Chrome");
        Check(opened.Count == 1 && !prefs.HandsFreeApps, "revoking local control clears hands-free approval");
        Reset();
        Console.WriteLine("PASS hands-free Chrome, permission, confidence, draft and online gates");
    }
}
