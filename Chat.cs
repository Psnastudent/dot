using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dot.Core;
using Dot.Assistant;

namespace Dot;

public partial class PanelWindow
{
    CancellationTokenSource? busy, listening;
    readonly LocalConversation conversation = new(3700);
    readonly SemaphoreSlim inference = new(1, 1);

    void AddSuggestion(string icon, string title, string prompt)
    {
        var content = new DockPanel();
        var glyph = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        var symbol = new TextBlock { Text = icon, FontFamily = glyph, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        symbol.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var badge = new Border { Child = symbol, Width = 28, Height = 28, CornerRadius = new CornerRadius(8), Margin = new Thickness(0,0,11,0) };
        badge.SetResourceReference(Border.BackgroundProperty, "Wash");
        content.Children.Add(badge);
        var arrow = new TextBlock { Text = "\uE76C", FontFamily = glyph, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        DockPanel.SetDock(arrow, Dock.Right);
        content.Children.Add(arrow);
        content.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Style = Theme("Prompt") };
        AutomationPropertiesName(b, title);
        b.Click += async (_, _) => { if (busy == null && listening == null) await SendRequest(prompt); };
        Suggestions.Children.Add(b);
    }
    static void AutomationPropertiesName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    string? alternateDraft;
    void InputChanged(object sender, TextChangedEventArgs args)
    {
        Hint.Visibility = ShowIf(Input.Text.Length == 0);
        ClearAlternateSpeech();
    }

    void ClearAlternateSpeech()
    {
        alternateDraft = null;
        AlternateWords.Text = "";
        AlternateSpeech.Visibility = Visibility.Collapsed;
    }

    void UseAlternateSpeech(object sender, RoutedEventArgs args)
    {
        if (alternateDraft == null || !CanUseVoice || listening != null || busy != null) return;
        Input.Text = alternateDraft;
        Input.CaretIndex = Input.Text.Length;
        FocusInput();
        Audit("Alternate dictation selected");
    }
    void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        e.Handled = true;
        if (busy == null) SendClicked(sender, e);
    }

    async void SendClicked(object sender, RoutedEventArgs e)
    {
        if (busy != null) { busy.Cancel(); return; }
        if (Online || picking || listening != null || string.IsNullOrWhiteSpace(Input.Text)) return;
        string text = Input.Text.Trim();
        Input.Clear();
        await SendRequest(text);
    }

    void StopListening() => listening?.Cancel();
    async void Dictate(object sender, RoutedEventArgs e) => await DictateOnce();
    async void TestVoice(object sender, RoutedEventArgs e) => await DictateOnce(testOnly: true);

    internal async Task DictateOnce(Func<Action, CancellationToken, Task<VoiceInput>>? recognize = null, bool testOnly = false)
    {
        if (listening != null) { StopListening(); return; }
        if (GoogleActive)
        {
            SelectTab(TabSettings);
            GoogleStatus.Text = "Turn off Google online to use voice and computer control.";
            GoogleSwitch.Focus();
            GoogleCard.BringIntoView(new Rect(0, 0, 1, SettingsView.ViewportHeight));
            return;
        }
        if (busy != null || !CanUseVoice || picking || disposed || (testOnly && (!SettingsView.IsVisible || TestingWake))) return;
        bool allowLaunch = !testOnly && CanLaunchByVoice;
        Audit(testOnly ? "Voice test started" : "Dictation started");
        VoiceTestResult.Text = "";
        MicLevel.ScaleX = 0;
        var session = listening = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        void OnPanel(Action change) => Dispatcher.BeginInvoke(() =>
        {
            if (listening == session && !session.IsCancellationRequested && !disposed) change();
        });
        recognize ??= (ready, token) => voice.DictateAsync(ready, token,
            level => OnPanel(() => MicLevel.ScaleX = Math.Clamp(level / 100d, 0, 1)),
            () => OnPanel(() =>
            {
                MicLevel.ScaleX = 0;
                VoiceState.Text = "Checking words…";
                ListeningHint.Text = testOnly ? "Voice test only. Nothing will run." : "Comparing two readings on this PC.";
            }));
        VoiceInput? heard = null;
        VoiceState.Text = "Starting microphone…";
        ListeningHint.Text = "Wait for “Listening…” before speaking.";
        SetListening(true);
        RefreshAccess();
        Send.IsEnabled = Clear.IsEnabled = false;
        try
        {
            var result = await recognize(() => OnPanel(() =>
            {
                VoiceState.Text = "Listening…";
                ListeningHint.Text = testOnly ? "Try “open Chrome”. Nothing will run."
                    : allowLaunch ? "Say “open Chrome” to launch it now. Other requests wait for review."
                    : "Pause when you’re done. Review your words before sending.";
            }), session.Token);
            if (!session.IsCancellationRequested) heard = result;
        }
        catch (OperationCanceledException) { Audit(testOnly ? "Voice test cancelled" : "Dictation cancelled"); }
        catch (Exception ex)
        {
            Audit(testOnly ? "Voice test failed" : "Dictation failed");
            if (testOnly) VoiceTestResult.Text = ex.Message;
            else Reply(ex.Message);
        }
        finally
        {
            session.Dispose();
            listening = null;
            MicLevel.ScaleX = 0;
            Send.IsEnabled = Clear.IsEnabled = true;
            SetListening(false);
            RefreshAccess();
            FocusInput();
        }
        if (heard is not VoiceInput speech || disposed || !CanUseVoice) return;
        if (testOnly)
        {
            if (!SettingsView.IsVisible) return;
            VoiceTestResult.Text = $"Heard “{speech.Text}”" +
                (speech.Alternative == null ? "" : $"\nAlso heard “{speech.Alternative}”") +
                (speech.Review ? "\nUncertain. Please try again." : "");
            VoiceTestCard.BringIntoView();
            Audit("Voice test completed");
            return;
        }
        await AcceptSpeech(speech, allowLaunch);
    }

    bool CanLaunchByVoice => CanUseVoice && CanControl && prefs.HandsFreeApps && !disposed &&
        IsVisible && ChatView.IsVisible && busy == null && !TestingWake && Input.Text.Length == 0 &&
        !OwnedWindows.OfType<Window>().Any(w => w.IsVisible);

    internal async Task AcceptSpeech(VoiceInput speech, bool allowedAtStart)
    {
        if (disposed || !CanUseVoice || !ChatView.IsVisible || busy != null || picking) return;
        if (Input.Text.Length == 0 && attachment == null && VoiceApps.Match(speech.Text) is string app)
        {
            Reply(speech.Text, true);
            var plan = new Plan("open", app);
            bool confident = !speech.Review && speech.Confidence is >= .70f and <= 1f;
            if (allowedAtStart && CanLaunchByVoice && confident)
            {
                Audit("Voice launch · " + app);
                await ExecuteForeground(plan);
            }
            else
            {
                Audit("Voice app request awaiting review");
                if (speech.Alternative != null) Reply($"I also heard “{speech.Alternative}”. Please check the app.");
                else if (!confident) Reply("I’m unsure I heard that correctly. Please check the app.");
                Preview(plan);
            }
            return;
        }
        string prefix = Input.Text.TrimEnd();
        Input.Text = (prefix + " " + speech.Text).Trim();
        Input.CaretIndex = Input.Text.Length;
        if (speech.Alternative != null)
        {
            alternateDraft = (prefix + " " + speech.Alternative).Trim();
            AlternateWords.Text = $"Use “{speech.Alternative}” instead";
            AlternateSpeech.Visibility = Visibility.Visible;
        }
        Audit("Dictation ready for review");
        Caption.Text = "Review · Enter to send";
    }

    void ClearChat(object sender, RoutedEventArgs e)
    {
        if (busy != null || listening != null) return;
        voice.Stop();
        DropAttachment();
        Messages.Children.Clear();
        conversation.Clear();
        Input.Clear();
        Welcome.Visibility = Visibility.Visible;
        FocusInput();
        UpdateCaption();
    }

    void Help()
    {
        Reply("Try typing or dictating a request.\n\n" +
            "Open Routines → My briefing or ask “How is my laptop?”, “இன்று என்ன வேலை?” or “notifications kaatu”. Counts need a separate click.\n\n" +
            "“Draft a polite follow-up email.”\n“Remind me to take a break in 15 minutes.”\n“Open Notepad and Calculator every weekday at 9 am.”\n“Ask Dot for a writing prompt every day at 7 pm.”\n\n" +
            "Select Share screen to ask local questions. Remove the attachment before requesting actions. Click Add file for a local image or short text file.\n\n" +
            "Save a fact with “Remember that my project is Acorn”. Review saved facts, file moves and your action log in Tools.\n\n" +
            "Settings includes private mode, the offline wake word and a ten-try microphone test. Ctrl + Shift + Space hides or opens Dot.\n\n" +
            "For voice launches, turn off Google online and enable local computer control and Open apps by voice in Settings. From an empty chat input, press Ctrl + M, wait for Listening, then say “open Chrome”.\n\n" +
            "Try “Start focus mode for 25 minutes” or “Open Notepad then check my PC then remind me to stretch in 20 minutes”.\n\n" +
            "In Settings → Google, choose only the services you want. Use Write email or New event to draft and approve a request. Online text chat uses separate API keys.\n\n" +
            "Local apps I can open\n" + Requests.AppList + ". Routines run while Dot is open. Use + for a new chat.");
    }

    TextBox Reply(string text, bool mine = false)
    {
        Welcome.Visibility = Visibility.Collapsed;
        var box = new TextBox
        {
            IsReadOnly = true, IsReadOnlyCaretVisible = false, IsTabStop = false, Text = text,
            BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap,
            FontSize = 14.5
        };
        box.SetResourceReference(Control.ForegroundProperty, mine ? "OnPrimary" : "Ink");
        if (mine) box.SetResourceReference(TextBox.SelectionBrushProperty, "OnPrimary");
        var frame = new Border
        {
            Child = box, CornerRadius = mine ? new CornerRadius(17,17,4,17) : new CornerRadius(5,17,17,17),
            Padding = new Thickness(11,10,11,11), Margin = new Thickness(mine ? 35 : 0,3,mine ? 3 : 10,8),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = Math.Max(160, Width - (mine ? 122 : 98))
        };
        frame.SetResourceReference(Border.BackgroundProperty, mine ? "Primary" : "Card");
        Messages.Children.Add(frame);
        if (Messages.Children.Count > 80) Messages.Children.RemoveAt(0);
        Scroll.ScrollToEnd();
        return box;
    }

    void Options(params (string Title, Action Click)[] buttons)
    {
        var bar = new WrapPanel { Margin = new Thickness(0,0,0,10) };
        foreach (var (title, click) in buttons)
        {
            var b = new Button { Content = title, Margin = new Thickness(0,0,7,0) };
            if (bar.Children.Count == 0) b.Style = Theme("Solid");
            b.Click += (_, _) =>
            {
                if (busy != null || listening != null || picking || Online) return;
                if (attachment != null) { Caption.Text = "Remove the attachment first."; return; }
                bar.Visibility = Visibility.Collapsed;
                try { click(); }
                catch (Exception ex) { Reply(ex.Message); }
            };
            bar.Children.Add(b);
        }
        Messages.Children.Add(bar);
        Scroll.ScrollToEnd();
    }

    bool NeedsAccount(Plan plan)
    {
        if (!plan.IsGoogle || CanRead(plan)) return false;
        Reply("Enable Google online in Settings, then sign in with “Include read-only services” checked. You can add multiple accounts.");
        Options(("Google settings", () => SelectTab(TabSettings)), ("Setup guide", () => Guide(this, new RoutedEventArgs())));
        return true;
    }

    void Preview(Plan plan)
    {
        if (NeedsAccount(plan)) return;
        if (plan.Action is "workflow" or "open" && !CanControl)
        {
            if (LocalOnly && !prefs.ComputerControl && attachment == null)
            {
                Reply("Allow local computer control? Dot can run reviewed workflows and approved apps. You can switch it off in Settings at any time.");
                Options(("Allow & review", () =>
                {
                    if (!LocalOnly) { Preview(plan); return; }
                    ControlSwitch.IsChecked = true;
                    Preview(plan);
                }), ("Cancel", () => Reply("Computer control stays off.")));
            }
            else
            {
                Reply("Computer control is paused. Turn off Google online and remove any attachment first.");
                Options(("Settings", () => SelectTab(TabSettings)));
            }
            return;
        }
        bool scheduled = plan.Next != null;
        string what = plan.Action == "workflow" ? DescribeWorkflow(plan) : plan.Title;
        Reply((scheduled ? "Save this routine?" : "Run this action?") + "\n\n" + what +
            (plan.IsGoogle ? "\nThis sends a request to Google." : "") +
            (string.IsNullOrEmpty(plan.Details) ? "" : "\n" + plan.Details));
        Options((scheduled ? "Save routine" : "Run now", () =>
        {
            if (NeedsAccount(plan)) return;
            if (plan.Action is "workflow" or "open" && !CanControl) { Preview(plan); return; }
            if (plan.Next is DateTime time)
            {
                if (time <= DateTime.Now) { Reply("That time has passed. Please choose a new time."); return; }
                var job = store.Add(plan.Action, plan.Text, plan.Account, time, plan.Repeat);
                Audit("Routine scheduled · " + plan.Action);
                Reply("Saved. You can manage this in Routines.");
                Options(("View routines", ShowJobs), ("Undo", () =>
                {
                    if (!PrivatePrompt.Confirm(this, "Remove this routine?\n\n" + plan.Title + "\n" + plan.Details)) return;
                    store.Remove(job.Id);
                    Audit("Routine removed");
                    UpdateJobs();
                    Reply("Removed.");
                }));
                UpdateJobs();
            }
            else _ = ExecuteForeground(plan);
        }), ("Cancel", () => Reply("Cancelled.")));
    }

    async Task SendRequest(string input)
    {
        if (Online || picking) return;
        voice.Stop();
        if (attachment == null && Briefing.BriefingRequest.Match(input) is { } topic)
        {
            if (!OpenBriefing(topic)) Reply("Return to local mode and check Private mode before opening My briefing.");
            return;
        }
        Reply(input, true);
        if (attachment == null && input.Trim().ToLowerInvariant().TrimEnd('?', '.', '!') is
            "what is this error" or "what's this error" or "what is on my screen" or "what's on my screen")
        {
            if (!LocalOnly) { Reply("Turn off Google and return to local chat before sharing a screen region."); return; }
            await TakeSnapshot(false);
            if (attachment?.Picture == null || !LocalOnly || !ChatView.IsVisible) return;
        }
        if (attachment != null)
        {
            watchRead?.Cancel();
            await ExecuteForeground(new Plan("attachment",input));
            return;
        }
        if (input.ToLowerInvariant().Trim(' ','.','?') is "help" or "what can you do" or "/help") { Help(); return; }
        if (input.ToLowerInvariant().Trim(' ','.','?') is "show my reminders" or "show my routines" or "list reminders" or "my routines" or "my reminders" or "show routines")
        { ShowJobs(); return; }
        if (input.Trim().ToLowerInvariant() is "show my notes" or "list my notes") { ShowJobs(); JobsView.ScrollToEnd(); return; }
        if (input.ToLowerInvariant().Trim(' ','.','?') is "organize my files" or "organise my files" or "organize files" or "organize a folder")
        {
            Reply("Folder sorting was removed with the Tools page.");
            return;
        }
        if (MemoryCommand(input)) return;
        Plan? plan;
        try { plan = Workflows.Parse(input, DateTime.Now) ?? Requests.Parse(input, DateTime.Now, prefs.Account); }
        catch (ArgumentException error) { Reply(error.Message); return; }
        if (plan?.Action == "clarify") { Reply(plan.Text); return; }
        if (plan != null && (plan.Next != null || plan.Action is "open" or "workflow" || plan.IsGoogle)) { Preview(plan); return; }
        await ExecuteForeground(plan ?? new Plan("chat", input), input);
    }

    async Task ExecuteForeground(Plan plan, string? original = null)
    {
        if (busy != null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        busy = request;
        Audit("Started · " + plan.Action);
        RefreshAccess();
        Send.Content = "\uE71A";
        Send.ToolTip = "Stop";
        AutomationPropertiesName(Send, "Stop");
        Caption.Text = plan.IsGoogle ? "Reading Google…" : plan.Action is "chat" or "ai" or "attachment" ? "Thinking on this PC…" : "Working…";
        Clear.IsEnabled = Mic.IsEnabled = false;
        var answer = Reply(plan.Action == "attachment" ? "Reading locally. This can take a moment…" :
            plan.Action is "chat" or "ai" ? "Loading local AI. The first reply may take a minute…" : "One moment…");
        try
        {
            string output;
            if (plan.Action == "attachment")
            {
                var source = attachment ?? throw new OperationCanceledException();
                var fragments = new StringBuilder();
                output = await AskAttachment(source, plan.Text, request.Token, new Progress<string>(piece =>
                {
                    if (busy != request || request.IsCancellationRequested || attachment != source) return;
                    answer.Text = fragments.Append(piece).ToString();
                    Scroll.ScrollToEnd();
                }));
            }
            else if (plan.Action == "chat")
            {
                var tokens = new StringBuilder();
                var progress = new Progress<string>(piece =>
                {
                    if (busy != request || request.IsCancellationRequested) return;
                    tokens.Append(piece);
                    string part = tokens.ToString().TrimStart();
                    if (part.StartsWith('{') || part.StartsWith("\u0060\u0060\u0060json")) answer.Text = "Preparing an action for review…";
                    else answer.Text = part;
                    if (Scroll.ScrollableHeight - Scroll.VerticalOffset < 70) Scroll.ScrollToEnd();
                });
                var intent = Requests.Intent(plan.Text);
                var quick = intent == null ? conversation.QuickReply(plan.Text, ConversationLanguage.Auto) : null;
                if (quick != null) output = quick;
                else
                {
                    var turns = intent == null ? conversation.Turns(plan.Text) : [("user", plan.Text)];
                    var context = intent == null && LocalOnly ? PersonalMemory.Context(knowledge.Search("").Select(f => f.Text), plan.Text) : "";
                    string style = intent == null ? conversation.Instructions(plan.Text, ConversationLanguage.Auto) : "";
                    output = await Ask(Requests.SystemPrompt(DateTime.Now, intent) + style + context, turns, request.Token, progress);
                }
                request.Token.ThrowIfCancellationRequested();
                if (intent != null && Requests.Proposal(output, DateTime.Now, prefs.Account) is Plan proposed && proposed.Action == intent)
                {
                    Messages.Children.Remove((UIElement)answer.Parent);
                    Preview(proposed);
                    return;
                }
                if (output.Contains("\"action\"") && (output.TrimStart().StartsWith('{') || output.TrimStart().StartsWith("\u0060\u0060\u0060")))
                    output = "I couldn’t turn that into a supported action. Nothing ran. Try a more specific request or type help.";
            }
            else output = await RunAction(plan, request.Token);
            request.Token.ThrowIfCancellationRequested();
            answer.Text = output;
            Audit("Completed · " + plan.Action);
            if (plan.Action is "chat" or "ai") conversation.Remember(original ?? plan.Text, output, ConversationLanguage.Auto);
            // Direct Google output is rendered as inert text and never supplied to the model.
            if (!WindowPrivacy.Enabled && prefs.VoiceEnabled && prefs.Speak && IsVisible && ChatView.IsVisible)
            {
                try { voice.Speak(output); }
                catch (Exception ex) { Reply(ex.Message); }
            }
        }
        catch (OperationCanceledException) { Audit("Stopped · " + plan.Action); answer.Text = "Stopped."; }
        catch (Exception ex)
        {
            Audit("Failed · " + plan.Action);
            answer.Text = ex is HttpRequestException ? "The local AI connection stopped. Open Settings and refresh the model list." : ex.Message;
            if (plan.Action is "chat" or "ai") Options(("AI settings", () => SelectTab(TabSettings)));
        }
        finally
        {
            busy = null;
            Send.Content = "\uE74A";
            Send.ToolTip = "Send (Enter)";
            AutomationPropertiesName(Send, "Send");
            Clear.IsEnabled = Mic.IsEnabled = true;
            RefreshAccess();
            Scroll.ScrollToEnd();
            FocusInput();
        }
    }

    async Task<string> Ask(string system, IReadOnlyList<(string Role, string Content)> input, CancellationToken ct, IProgress<string>? progress = null, byte[]? image = null)
    {
        await inference.WaitAsync(ct);
        try
        {
            if (string.IsNullOrEmpty(prefs.Model)) await RefreshModels().WaitAsync(ct);
            if (string.IsNullOrEmpty(prefs.Model)) throw new InvalidOperationException(ModelStatus.Text);
            return await ai.ChatAsync(prefs.Model, system, input, ct, progress, image);
        }
        finally { inference.Release(); }
    }

    async Task<string> RunAction(Plan plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (plan.Action)
        {
            case "open" or "workflow":
                if (!CanControl) throw new InvalidOperationException("Computer control is paused. Return to local mode and enable it in Settings.");
                return plan.Action == "workflow" ? ExecuteWorkflow(plan) : launchApp(plan.Text);
            case "reminder": return plan.Text;
            case "ai":
                return await Ask($"You are Dot. It is {DateTime.Now:f}. Answer directly and concisely in plain text. You can only generate text, with no access to accounts or apps.",
                    [("user", plan.Text)], ct);
        }
        if (!plan.IsGoogle) throw new InvalidOperationException("Unknown action.");
        return await ReadGoogle(plan,ct);
    }
}
