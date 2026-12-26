using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dot.Assistant;
using Dot.Google;

namespace Dot.Skydive;

/// <summary>Skydive panel tab providing Whisper voice automation, HUD, and quick voice helpers.</summary>
public partial class SkydiveView : UserControl, IDisposable
{
    private Preferences prefs = null!;
    private Action savePrefs = null!;
    private Action openSkydiveTab = null!;
    private Action openSkydiveGoogleSettings = null!;
    private Action<string> audit = null!;
    private Func<bool> isGoogleBusy = () => false;
    private SkydiveOrchestrator? orchestrator;
    private SkydiveHud? hud;
    private SkydiveWatch? watch;
    private CancellationTokenSource? answering;
    private CancellationTokenSource? downloadCts;
    private bool initializing;
    private bool disposed;

    public SkydiveView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) StopScreenWatch(); };
    }

    internal SkydiveOrchestrator Orchestrator =>
        orchestrator ?? throw new InvalidOperationException("SkydiveView is not initialized.");

    internal Func<bool>? CanWatchScreen { get; set; }
    internal bool IsScreenWatching => watch?.IsWatching == true;
    internal void StopScreenWatch() => watch?.Stop();

    internal void Initialize(
        Preferences preferences,
        LocalAi ai,
        Voice legacyVoice,
        GoogleService googleService,
        Action savePreferences,
        Action<string> auditAction,
        Action bringSkydiveToFront,
        Action openGoogleSettings,
        Action pauseWakeWord,
        Action refreshWakeWord,
        Func<bool> googleLoginActive,
        Action? stepAsidePanel = null)
    {
        prefs = preferences;
        savePrefs = savePreferences;
        audit = auditAction;
        openSkydiveTab = bringSkydiveToFront;
        openSkydiveGoogleSettings = openGoogleSettings;
        isGoogleBusy = googleLoginActive;

        orchestrator = new SkydiveOrchestrator(
            prefs,
            ai,
            legacyVoice,
            googleService,
            auditAction,
            () => OnUi(() =>
            {
                if (disposed) return;
                openSkydiveGoogleSettings();
            }),
            () => OnUi(pauseWakeWord),
            () => OnUi(refreshWakeWord),
            () =>
            {
                if (disposed) return;
                if (Dispatcher.CheckAccess())
                {
                    hud?.ShowHud();
                    stepAsidePanel?.Invoke();
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (disposed) return;
                        hud?.ShowHud();
                        stepAsidePanel?.Invoke();
                    });
                }
            });

        watch = new SkydiveWatch(WatchAllowed, audit);
        watch.Changed += RefreshWatch;
        WindowPrivacy.Changed += CheckProtection;
        orchestrator.StopWatching += () => OnUi(StopScreenWatch);

        hud = new SkydiveHud(
            onMic: () => OnUi(() => orchestrator.ToggleVoiceSession()),
            onStop: () => OnUi(() => orchestrator.StopAll()),
            onOpenPanel: () => OnUi(openSkydiveTab));

        orchestrator.StateChanged += (state, msg) => OnUi(() =>
        {
            if (disposed) return;
            StateBadgeText.Text = state.ToString();
            StatusLine.Text = msg;
            TestMicButton.IsEnabled = prefs.VoiceEnabled && state == SkydiveState.Idle;
            MicButton.Content = state switch
            {
                SkydiveState.Listening => "Listening… (Stop)",
                SkydiveState.Dictating => "Dictating… (Stop)",
                SkydiveState.Transcribing => "Understanding… (Stop)",
                SkydiveState.Thinking => "Thinking… (Stop)",
                SkydiveState.Acting => "Working… (Stop)",
                SkydiveState.Speaking => "Speaking… (Stop)",
                SkydiveState.Confirming => "Confirm… (Stop)",
                _ => "Talk (Ctrl+Alt+V)"
            };
            hud?.UpdateStatus(state, msg);
        });

        orchestrator.MicLevelChanged += level => OnUi(() =>
        {
            if (!disposed) MicLevelBar.ScaleX = Math.Clamp(level / 100.0, 0, 1);
        });

        orchestrator.LogEntry += (role, text) => OnUi(() =>
        {
            if (disposed || string.IsNullOrWhiteSpace(text)) return;
            if (TranscriptBox.Text.Length > 0) TranscriptBox.AppendText("\n");
            TranscriptBox.AppendText($"{role}: {text}\n");
            if (TranscriptBox.Text.Length > 5000)
                TranscriptBox.Text = TranscriptBox.Text[^4000..];
            TranscriptBox.ScrollToEnd();
        });

        orchestrator.PendingChanged += (action, summary) => OnUi(() =>
        {
            if (disposed) return;
            PendingSummaryText.Text = summary;
            PendingApproveButton.Tag = action;
            ChoiceList.Children.Clear();
            bool choosing = action?.Choices != null;
            bool closing = ActionPolicy.IsCloseConfirmation(action);
            PendingTitle.Text = choosing ? "Choose a contact"
                : closing ? "Confirm before closing"
                : "Confirm before sending";
            PendingApproveButton.Visibility = choosing ? Visibility.Collapsed : Visibility.Visible;
            PendingApproveButton.Content = action is { Intent: SkydiveIntent.EmailSend, Sender: "" } ? "Approve & Open Gmail"
                : closing ? "Approve & Close"
                : "Approve & Send";
            if (action?.Choices is { } choices)
            {
                for (int i = 0; i < choices.Count; i++)
                {
                    string number = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var choice = choices[i];
                    var label = choice.DisplayName + (choice.PhoneDigits.Length > 0 ? $"  ·  +{choice.PhoneDigits}" : "");
                    var button = new Button { Content = new TextBlock { Text = $"{number}.  {label}", TextWrapping = TextWrapping.Wrap },
                        HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6) };
                    System.Windows.Automation.AutomationProperties.SetName(button, label);
                    button.Click += async (_, _) => await orchestrator.RunTypedCommandAsync(number, action);
                    ChoiceList.Children.Add(button);
                }
            }
            PendingCard.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
            if (action != null)
            {
                if (!IsVisible) openSkydiveTab();
                PendingCard.BringIntoView();
            }
        });

        initializing = true;
        WhisperModelPicker.ItemsSource = WhisperSpeechEngine.SupportedModels;
        WhisperModelPicker.SelectedValue = WhisperSpeechEngine.FindOption(prefs.Skydive.WhisperModelName).FileName;
        if (!Enum.TryParse(prefs.Skydive.ConversationLanguageName, out ConversationLanguage initialLang))
            initialLang = ConversationLanguage.Auto;
        foreach (ComboBoxItem item in ConversationLanguagePicker.Items)
        {
            if (string.Equals(item.Tag as string, initialLang.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                ConversationLanguagePicker.SelectedItem = item;
                break;
            }
        }
        if (ConversationLanguagePicker.SelectedIndex < 0) ConversationLanguagePicker.SelectedIndex = 0;
        ConversationModeCheck.IsChecked = prefs.Skydive.ConversationMode;
        ConversationLanguagePicker.Visibility = prefs.Skydive.ConversationMode ? Visibility.Visible : Visibility.Collapsed;
        orchestrator.SetConversation(prefs.Skydive.ConversationMode, initialLang);

        initializing = false;
        UpdateCommandHint();
        RefreshVoiceGate();
        RefreshModelStatus();
        RefreshContacts();
        RefreshNames();
    }

    private bool WatchAllowed() =>
        !disposed && IsVisible && !isGoogleBusy() &&
        Window.GetWindow(this) is { IsVisible: true, WindowState: not WindowState.Minimized } &&
        WindowPrivacy.Enabled && WindowPrivacy.Available && (CanWatchScreen?.Invoke() ?? true);

    private void CheckProtection()
    {
        if (IsScreenWatching && !WatchAllowed()) StopScreenWatch();
    }

    private async void ToggleWatchClicked(object sender, RoutedEventArgs e)
    {
        if (disposed || watch == null || orchestrator == null) return;
        if (watch.IsWatching) { watch.Pause(); return; }
        if (orchestrator.ConversationMode)
        {
            StatusLine.Text = "Turn off Conversation mode before starting Watch.";
            return;
        }
        if (orchestrator.IsBusy || orchestrator.InDictationMode || orchestrator.PendingAction != null)
        {
            StatusLine.Text = "Finish or stop the current command before starting Watch.";
            return;
        }
        WindowPrivacy.VerifyAll();
        orchestrator.SilenceReplies();
        if (watch.IsPaused) await watch.ResumeAsync();
        else await watch.StartAsync();
        if (watch.IsWatching) CommandInput.Focus();
    }

    private void StopWatchClicked(object sender, RoutedEventArgs e) => StopScreenWatch();

    private void RefreshWatch()
    {
        if (watch == null || orchestrator == null) return;
        if (!watch.IsWatching && orchestrator.AskWatchedWindow != null) orchestrator.EndWatchInput();
        answering?.Cancel();
        WatchAnswer.Clear();
        WatchAnswer.Visibility = Visibility.Collapsed;
        WatchToggle.Content = watch.IsWatching ? "Pause" : watch.IsPaused ? "Resume" : "Watch window";
        WatchStop.Visibility = watch.IsWatching || watch.IsPaused ? Visibility.Visible : Visibility.Collapsed;
        WatchStatus.Text = watch.Status.Length == 0 ? "Watch off · local only" : watch.Status;
        var session = watch.SessionToken;
        orchestrator.AskWatchedWindow = watch.IsWatching || watch.IsPaused
            ? (question, ct) => Dispatcher.CheckAccess() ? AskWindowAsync(question, session, ct)
                : Dispatcher.InvokeAsync(() => AskWindowAsync(question, session, ct)).Task.Unwrap()
            : null;
        UpdateCommandHint();
    }

    private void UpdateCommandHint()
    {
        if (CommandHint == null) return;
        CommandHint.Text = watch?.IsWatching == true ? "Ask about the active window…"
            : orchestrator?.ConversationMode == true ? "Chat locally in English, Tamil, or Tanglish…"
            : "Try “open Chrome”";
    }

    private void ConversationOptionChanged(object sender, RoutedEventArgs e)
    {
        if (initializing || orchestrator == null || prefs == null || disposed) return;
        bool wantChat = ConversationModeCheck.IsChecked == true;
        var selectedTag = (ConversationLanguagePicker.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!Enum.TryParse(selectedTag, out ConversationLanguage lang))
            lang = ConversationLanguage.Auto;

        if (!orchestrator.SetConversation(wantChat, lang))
        {
            initializing = true;
            ConversationModeCheck.IsChecked = orchestrator.ConversationMode;
            foreach (ComboBoxItem item in ConversationLanguagePicker.Items)
            {
                if (string.Equals(item.Tag as string, orchestrator.ReplyLanguage.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    ConversationLanguagePicker.SelectedItem = item;
                    break;
                }
            }
            initializing = false;
            StatusLine.Text = "Finish or stop the current task before switching conversation mode.";
            return;
        }

        prefs.Skydive.ConversationMode = wantChat;
        prefs.Skydive.ConversationLanguageName = lang.ToString();
        savePrefs();
        ConversationLanguagePicker.Visibility = wantChat ? Visibility.Visible : Visibility.Collapsed;
        UpdateCommandHint();
        StatusLine.Text = wantChat
            ? "Conversation mode on (local chat only; desktop actions paused)."
            : "Try Test voice to see what I hear. No commands will run.";
    }

    private async Task AskWindowAsync(string question, CancellationToken session, CancellationToken ct)
    {
        if (disposed || watch == null || session != watch.SessionToken) return;
        if (watch.IsPaused)
        {
            ShowWatchAnswer("Resume Watch to ask about the active window.");
            return;
        }
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(session, ct);
        byte[]? pixels = null;
        try
        {
            var (image, text) = await watch.ReadAsync(turn.Token);
            pixels = image.Bytes;
            turn.Token.ThrowIfCancellationRequested();
            answering = turn;
            ShowWatchAnswer("Answering locally…");
            var answer = await Orchestrator.AnswerWindowAsync(question, text, pixels, turn.Token);
            turn.Token.ThrowIfCancellationRequested();
            if (!WatchAllowed()) { watch.Stop(); return; }
            if (!watch.IsCurrentWindow) throw new OperationCanceledException();
            ShowWatchAnswer(answer);
            audit("Skydive answered a window question locally");
        }
        catch (Exception) when (turn.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            ShowWatchAnswer("The window changed. Ask again to read the new window.");
        }
        catch (Exception)
        {
            watch.Stop();
            WatchStatus.Text = "Watch stopped. Check the active window and your local model's image support.";
        }
        finally
        {
            if (pixels != null) CryptographicOperations.ZeroMemory(pixels);
            if (answering == turn) answering = null;
        }
    }

    private void ShowWatchAnswer(string message)
    {
        WatchAnswer.Text = message;
        WatchAnswer.Visibility = Visibility.Visible;
        WatchAnswer.ScrollToHome();
        WatchAnswer.BringIntoView();
    }

    internal void RefreshVoiceGate()
    {
        if (prefs == null) return;
        MicButton.IsEnabled = prefs.VoiceEnabled;
        TestMicButton.IsEnabled = prefs.VoiceEnabled && orchestrator?.State == SkydiveState.Idle;
        if (!prefs.VoiceEnabled && orchestrator?.IsBusy == true)
            orchestrator.StopAll();
    }

    internal void ToggleVoiceFromHotkey()
    {
        if (disposed || orchestrator == null) return;
        if (!prefs.VoiceEnabled)
        {
            StatusLine.Text = "Microphone is muted in Dot. Unmute the microphone icon to use Skydive voice.";
            return;
        }
        hud?.ShowHud();
        orchestrator.ToggleVoiceSession();
    }

    internal void StartVoiceFromWake()
    {
        if (disposed || orchestrator == null || !prefs.VoiceEnabled) return;
        if (prefs.Skydive.AllowDesktopControl) hud?.ShowHud();
        orchestrator.StartVoiceIfIdle();
    }

    internal void HideHud() => hud?.Hide();

    internal void RefreshModelStatus()
    {
        if (orchestrator == null || prefs == null) return;
        var opt = WhisperSpeechEngine.FindOption(prefs.Skydive.WhisperModelName);
        bool ready = orchestrator.IsWhisperReady;
        WhisperStatusText.Text = ready
            ? $"{opt.DisplayName} ready"
            : $"{opt.DisplayName} not downloaded (uses Windows Speech fallback)";
        DownloadWhisperButton.Content = opt.DownloadText;
        DownloadWhisperButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private void WhisperModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || prefs == null || orchestrator == null || WhisperModelPicker.SelectedValue is not string file) return;
        prefs.Skydive.WhisperModelName = file;
        savePrefs();
        orchestrator.RefreshWhisperSelection();
        RefreshModelStatus();
    }

    private void TestMicClicked(object sender, RoutedEventArgs e)
    {
        if (!disposed) orchestrator?.ToggleVoiceSession(testOnly: true);
    }

    private void MicClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator == null) return;
        if (!prefs.VoiceEnabled)
        {
            StatusLine.Text = "Microphone is muted in Dot. Unmute the microphone icon to use Skydive voice.";
            return;
        }
        if (prefs.Skydive.AllowDesktopControl) hud?.ShowHud();
        orchestrator.ToggleVoiceSession();
    }

    private void StopClicked(object sender, RoutedEventArgs e) => orchestrator?.StopAll();

    private void ToggleHud(object sender, RoutedEventArgs e)
    {
        if (hud == null) return;
        if (hud.IsVisible) hud.Hide();
        else hud.ShowHud();
    }

    private void CommandInputChanged(object sender, TextChangedEventArgs e)
    {
        if (CommandHint != null)
            CommandHint.Visibility = CommandInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CommandKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RunCommandInputAsync();
    }

    private async void RunTyped(object sender, RoutedEventArgs e) => await RunCommandInputAsync();

    private async Task RunCommandInputAsync()
    {
        if (orchestrator == null || disposed) return;
        string text = CommandInput.Text.Trim();
        if (text.Length == 0) return;
        CommandInput.Clear();
        try
        {
            await orchestrator.RunTypedCommandAsync(text);
        }
        catch (Exception ex)
        {
            if (!disposed) StatusLine.Text = ex.Message;
        }
    }

    private async void ApprovePendingClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator == null || disposed) return;
        if (PendingApproveButton.Tag is not SkydiveAction displayed) return;
        try { await orchestrator.ConfirmPendingAsync(displayed); }
        catch (OperationCanceledException) { if (!disposed) StatusLine.Text = "Cancelled."; }
        catch (Exception ex) { if (!disposed) StatusLine.Text = ex.Message; }
    }

    private void CancelPendingClicked(object sender, RoutedEventArgs e) => orchestrator?.CancelPending();

    private void ClearLogClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator?.ConversationMode == true) orchestrator.ResetConversation();
        TranscriptBox.Clear();
    }

    private async void DownloadWhisperClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator == null || downloadCts != null || disposed) return;
        var cts = new CancellationTokenSource();
        downloadCts = cts;
        var opt = WhisperSpeechEngine.FindOption(prefs?.Skydive.WhisperModelName);
        DownloadWhisperButton.IsEnabled = false;
        WhisperProgress.Visibility = Visibility.Visible;
        WhisperProgress.Value = 0;
        WhisperStatusText.Text = $"Downloading {opt.DisplayName} {opt.SizeText}…";
        try
        {
            var progress = new Progress<double>(p => { if (!disposed) WhisperProgress.Value = p; });
            await orchestrator.DownloadWhisperModelAsync(progress, cts.Token);
            if (!disposed) RefreshModelStatus();
        }
        catch (OperationCanceledException)
        {
            if (!disposed) WhisperStatusText.Text = "Download cancelled.";
        }
        catch (Exception ex)
        {
            if (!disposed) WhisperStatusText.Text = "Download failed: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(downloadCts, cts)) downloadCts = null;
            cts.Dispose();
            if (!disposed)
            {
                DownloadWhisperButton.IsEnabled = true;
                WhisperProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void SaveNameClicked(object sender, RoutedEventArgs e)
    {
        string heard = SkydiveSettings.NameKey(HeardName.Text), spelling = SkydiveSettings.NameKey(CorrectName.Text);
        if (!SkydiveSettings.IsName(heard) || !SkydiveSettings.IsName(spelling) ||
            heard.Equals(spelling, StringComparison.OrdinalIgnoreCase))
        {
            NameHint.Text = "Enter two different names, without numbers or commands.";
            return;
        }
        var names = prefs.Skydive.NameCorrections;
        if (names.TryGetValue(heard, out string? previous) && previous != spelling &&
            !PrivatePrompt.Confirm(Window.GetWindow(this), $"Change “{heard}” from “{previous}” to “{spelling}”?", "Update name")) return;
        prefs.Skydive.NameCorrections = new(names, StringComparer.OrdinalIgnoreCase) { [heard] = spelling };
        savePrefs();
        audit("Skydive name correction saved");
        HeardName.Clear();
        CorrectName.Clear();
        NameHint.Text = "Saved on this PC.";
        RefreshNames();
    }

    private void RefreshNames()
    {
        NameList.Children.Clear();
        foreach (var (heard, spelling) in prefs.Skydive.NameCorrections.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var remove = new Button { Content = "Remove", Padding = new Thickness(8, 4, 8, 4) };
            remove.Click += (_, _) =>
            {
                if (!PrivatePrompt.Confirm(Window.GetWindow(this), $"Forget the correction “{heard}” → “{spelling}”?", "Remove name")) return;
                var updated = new System.Collections.Generic.Dictionary<string, string>(prefs.Skydive.NameCorrections, StringComparer.OrdinalIgnoreCase);
                updated.Remove(heard);
                prefs.Skydive.NameCorrections = updated;
                savePrefs();
                audit("Skydive name correction removed");
                NameHint.Text = "Correction removed.";
                RefreshNames();
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = $"{heard}  →  {spelling}", FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            NameList.Children.Add(row);
        }
    }

    private void AddContactClicked(object sender, RoutedEventArgs e)
    {
        string name = ContactNameInput.Text.Trim();
        string val = ContactValueInput.Text.Trim();
        if (name.Length == 0 || val.Length == 0) return;
        prefs.Skydive.Contacts[name] = val;
        savePrefs();
        ContactNameInput.Clear();
        ContactValueInput.Clear();
        RefreshContacts();
    }

    private void RefreshContacts()
    {
        ContactsList.Children.Clear();
        foreach (var (name, val) in prefs.Skydive.Contacts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var del = new Button { Content = "Remove", Padding = new Thickness(8, 3, 8, 3) };
            del.Click += (_, _) =>
            {
                prefs.Skydive.Contacts.Remove(name);
                savePrefs();
                RefreshContacts();
            };
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            row.Children.Add(new TextBlock { Text = $"{name}  →  {val}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            ContactsList.Children.Add(row);
        }
    }

    private void OnUi(Action action)
    {
        if (disposed) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (disposed) return;
        WindowPrivacy.Changed -= CheckProtection;
        watch?.Dispose();
        disposed = true;
        try { downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        orchestrator?.Dispose();
        hud?.AllowClose();
        hud?.Close();
    }
}
