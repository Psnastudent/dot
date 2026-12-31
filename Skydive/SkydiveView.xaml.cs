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
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible || disposed) return;
            CancelShare();
            StopScreenWatch();
            if (currentPage != Workspace.Voice) CloseWorkspace();
            if (hud?.IsVisible != true && orchestrator?.IsBusy == true) orchestrator.CancelCurrentTurn();
        };
    }

    internal SkydiveOrchestrator Orchestrator =>
        orchestrator ?? throw new InvalidOperationException("SkydiveView is not initialized.");

    internal Func<bool>? CanWatchScreen { get; set; }
    internal void SetLocalAccess(bool enabled)
    {
        if (orchestrator == null || disposed || orchestrator.LocalAccess == enabled) return;
        orchestrator.LocalAccess = enabled;
        RefreshPlanControls();
        if (!enabled) orchestrator.StopAll();
        else if (!orchestrator.IsBusy && orchestrator.PendingAction == null)
            StatusLine.Text = orchestrator.ConversationMode ? "Talk naturally. Desktop actions are paused." :
                "Try Test voice to check what I hear.";
    }
    internal Action? OpenVoiceSettings { get; set; }
    private int transcriptVersion;
    private string displayedConfirmation = "";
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
        orchestrator.ConversationModeChanged += enabled => OnUi(() =>
        {
            if (disposed || initializing) return;
            initializing = true;
            ConversationModeCheck.IsChecked = enabled;
            ConversationLanguagePicker.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            initializing = false;
            prefs.Skydive.ConversationMode = enabled;
            savePrefs();
            RefreshPlanControls();
            RefreshModelStatus();
        });

        hud = new SkydiveHud(
            onMic: () => OnUi(() => orchestrator.ToggleVoiceSession()),
            onStop: () => OnUi(() => orchestrator.StopAll()),
            onOpenPanel: () => OnUi(openSkydiveTab),
            onPausePlan: PauseActivePlan);
        hud.HudPausedPlansButton.Click += (_, _) =>
        {
            if (!disposed && decision == null && OptionsPane.IsVisible) ShowOptions(false);
        };
        orchestrator.PlanChanged += () => OnUi(RefreshPlanControls);
        hud.IsVisibleChanged += (_, _) =>
        {
            if (!disposed && !hud.IsVisible && !IsVisible && orchestrator.IsBusy)
                orchestrator.CancelCurrentTurn();
        };

        orchestrator.StateChanged += (state, msg) => OnUi(() =>
        {
            if (disposed) return;
            ShowVoiceState(state);
            DrawingMic.Content = state == SkydiveState.Listening ? "Listening…" :
                state == SkydiveState.Transcribing ? "Decoding…" : "Voice edit";
            if (currentPage == Workspace.Drawing && state != SkydiveState.Idle) DrawingHint.Text = msg;
            StatusLine.Text = msg == "Stopped." && state == SkydiveState.Idle ? "Stopped. Start a new turn when ready." : msg;
            TestMicButton.IsEnabled = prefs.VoiceEnabled && state == SkydiveState.Idle;
            hud?.UpdateStatus(state, msg);
            RefreshPlanControls();
        });

        orchestrator.MicLevelChanged += level => OnUi(() =>
        {
            if (!disposed) MicLevelBar.ScaleX = Math.Clamp(level / 100.0, 0, 1);
            if (orchestrator.State != SkydiveState.Speaking) Pulse.SetLevel(level);
        });
        orchestrator.OutputLevelChanged += level => OnUi(() => Pulse.SetLevel(level));
        orchestrator.ReplyPreview += text => QueuePreview(text, false);
        orchestrator.Timing.Changed += summary => OnUi(() => DiagnosticsText.Text = summary);
        orchestrator.PartialChanged += text => QueuePreview(text, true);
        orchestrator.LogEntry += (role, text) =>
        {
            int generation = Volatile.Read(ref transcriptVersion);
            OnUi(() =>
            {
                if (disposed || generation != transcriptVersion || string.IsNullOrWhiteSpace(text)) return;
                if (TranscriptBox.Text.Length > 0) TranscriptBox.AppendText("\n");
                TranscriptBox.AppendText($"{role}: {text}\n");
                if (TranscriptBox.Text.Length > 5000)
                    TranscriptBox.Text = TranscriptBox.Text[^4000..];
                TranscriptBox.ScrollToEnd();
            });
        };

        orchestrator.PendingChanged += (action, summary) => OnUi(() =>
        {
            if (disposed || !ReferenceEquals(orchestrator.PendingAction, action)) return;
            PendingSummaryText.Text = displayedConfirmation = summary;
            PendingApproveButton.Tag = action;
            ChoiceList.Children.Clear();
            bool choosing = action?.Choices != null;
            bool closing = ActionPolicy.IsCloseConfirmation(action);
            PendingTitle.Text = choosing ? "Choose a contact"
                : closing ? "Confirm before closing"
                : action is { UseApi: false, Intent: SkydiveIntent.AskAiProvider or SkydiveIntent.DictateToAiApp }
                    ? "Check the provider first" : "Confirm before sending";
            PendingApproveButton.Visibility = choosing ? Visibility.Collapsed : Visibility.Visible;
            PendingApproveButton.Content = action is { Intent: SkydiveIntent.EmailSend, Sender: "" } ? "Approve & Open Gmail"
                : action is { UseApi: false, Intent: SkydiveIntent.AskAiProvider or SkydiveIntent.DictateToAiApp } ? "Open & review"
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
            RefreshPlanControls();
            if (action != null)
            {
                ShowOptions(false);
                if (!IsVisible) openSkydiveTab();
                PendingCard.BringIntoView();
            }
        });

        initializing = true;
        WhisperModelPicker.ItemsSource = WhisperSpeechEngine.SupportedModels;
        WhisperModelPicker.SelectedValue = WhisperSpeechEngine.FindOption(prefs.Skydive.WhisperModelName).FileName;
        if (!Enum.TryParse(prefs.Skydive.ConversationLanguageName, out ConversationLanguage initialLang))
            initialLang = ConversationLanguage.Auto;
        foreach (ListBoxItem item in ConversationLanguagePicker.Items)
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
        RefreshPlanControls();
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

    internal Action? ShowBriefing { get; set; }
    private void OpenBriefingClicked(object sender, RoutedEventArgs e)
    {
        if (disposed || orchestrator is not { LocalAccess: true, Provider: "Local", PendingAction: null,
            IsBusy: false, InDictationMode: false, AskWatchedWindow: null, PlanStatus.Running: false }) return;
        ShowBriefing?.Invoke();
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
        WatchStatus.SetResourceReference(TextBlock.ForegroundProperty,
            watch.IsWatching ? "Success" : watch.IsPaused ? "Warning" : "Secondary");
        var session = watch.SessionToken;
        orchestrator.AskWatchedWindow = watch.IsWatching || watch.IsPaused
            ? (question, ct) => Dispatcher.CheckAccess() ? AskWindowAsync(question, session, ct)
                : Dispatcher.InvokeAsync(() => AskWindowAsync(question, session, ct)).Task.Unwrap()
            : null;
        RefreshPlanControls();
    }

    private void UpdateCommandHint(bool running)
    {
        if (CommandHint == null) return;
        bool chat = orchestrator?.ConversationMode == true;
        VisionBar.Visibility = chat ? Visibility.Collapsed : Visibility.Visible;
        RunCommandButton.Content = running ? "Interrupt" : chat || IsScreenWatching ? "Ask" : "Run";
        if (running)
        {
            CommandHint.Text = "New command after this step…";
            return;
        }
        if (chat) CommandHint.Text = "Chat only (PC actions paused) · say “command mode” to control apps";
        if (chat) return;
        CommandHint.Text = watch?.IsWatching == true ? "Ask about the active window…"
            : "Try “open Chrome” or “open Santhosh profile”";
    }

    private void ConversationOptionChanged(object sender, RoutedEventArgs e)
    {
        if (initializing || orchestrator == null || prefs == null || disposed) return;
        bool wantChat = ConversationModeCheck.IsChecked == true;
        var selectedTag = (ConversationLanguagePicker.SelectedItem as ListBoxItem)?.Tag as string;
        if (!Enum.TryParse(selectedTag, out ConversationLanguage lang))
            lang = ConversationLanguage.Auto;

        if (!orchestrator.SetConversation(wantChat, lang))
        {
            initializing = true;
            ConversationModeCheck.IsChecked = orchestrator.ConversationMode;
            foreach (ListBoxItem item in ConversationLanguagePicker.Items)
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
        RefreshPlanControls();
        StatusLine.Text = wantChat
            ? "Talk naturally. Desktop actions are paused."
            : "Try Test voice to see what I hear. No commands will run.";
        RefreshModelStatus();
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

    private void ShowVoiceState(SkydiveState state)
    {
        bool muted = !prefs.VoiceEnabled;
        var tone = SkydiveHud.StateBrushes(state);
        StateBadgeText.Text = state == SkydiveState.Idle ? (muted ? "Muted" : "Ready") : state.ToString();
        StateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, tone.Text);
        StateBadge.SetResourceReference(Border.BackgroundProperty, tone.Fill);
        Pulse.SetState(state, muted);
    }

    internal void RefreshVoiceGate()
    {
        if (prefs == null) return;
        MicButton.IsEnabled = prefs.VoiceEnabled;
        ShowVoiceState(orchestrator?.State ?? SkydiveState.Idle);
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
        if (!IsVisible || prefs.Skydive.AllowDesktopControl) hud?.ShowHud();
        orchestrator.StartVoiceIfIdle();
    }

    internal void HideHud() => hud?.Hide();

    internal void RefreshModelStatus()
    {
        if (orchestrator == null || prefs == null) return;
        RefreshServiceBadge();
        var opt = orchestrator.ActiveModel;
        bool ready = orchestrator.IsWhisperReady;
        WhisperStatusText.Text = ready
            ? $"{opt.DisplayName} ready"
            : $"{opt.DisplayName} missing. Download before speaking.";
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
        finally { RefreshPlanControls(); }
    }

    private async void ApprovePendingClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator == null || disposed) return;
        if (PendingApproveButton.Tag is not SkydiveAction displayed) return;
        if (!IsVisible || !PendingCard.IsVisible || PendingSummaryText.Text != displayedConfirmation ||
            !ReferenceEquals(displayed, orchestrator.PendingAction))
        {
            orchestrator.CancelPending();
            StatusLine.Text = "This preview changed. Review a new request.";
            return;
        }
        try { await orchestrator.ConfirmPendingAsync(displayed); }
        catch (OperationCanceledException) { if (!disposed) StatusLine.Text = "Cancelled."; }
        catch (Exception ex) { if (!disposed) StatusLine.Text = ex.Message; }
    }

    private void CancelPendingClicked(object sender, RoutedEventArgs e) => orchestrator?.CancelPending();

    private void ClearLogClicked(object sender, RoutedEventArgs e)
    {
        Interlocked.Increment(ref transcriptVersion);
        orchestrator?.ResetConversation();
        PreviewLine.Visibility = Visibility.Collapsed;
        TranscriptBox.Clear();
    }

    private void ToggleOptions(object sender, RoutedEventArgs e)
    {
        if (currentPage != Workspace.Voice) { CloseWorkspace(); return; }
        if (orchestrator?.PendingAction != null) return;
        ShowOptions(OptionsPane.Visibility != Visibility.Visible);
    }

    private void QueuePreview(string text, bool speech)
    {
        int page = Volatile.Read(ref pageGeneration), log = Volatile.Read(ref transcriptVersion);
        OnUi(() =>
        {
            if (disposed || page != pageGeneration || log != transcriptVersion) return;
            if (speech && currentPage == Workspace.Notes) { NotesPage.SetPartial(text); return; }
            if (speech && currentPage == Workspace.Drawing && text.Length != 0) DrawingHint.Text = text;
            if (currentPage != Workspace.Voice || TranscriptBox.Visibility != Visibility.Visible) return;
            PreviewLine.Text = text;
            PreviewLine.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
    }

    private void ShowOptions(bool show)
    {
        if (!show) CancelShare();
        OptionsPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SessionPanel.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        OptionsButton.Content = show ? "\uE72B" : "\uE713";
    }

    private void VoiceSettingsClicked(object sender, RoutedEventArgs e) => OpenVoiceSettings?.Invoke();

    private void ToggleTranscript(object sender, RoutedEventArgs e)
    {
        bool show = TranscriptBox.Visibility != Visibility.Visible;
        HideTranscript.Content = show ? "Hide" : "Show";
        TranscriptBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) PreviewLine.Visibility = Visibility.Collapsed;
    }

    private async void DownloadWhisperClicked(object sender, RoutedEventArgs e)
    {
        if (orchestrator == null || downloadCts != null || disposed) return;
        var cts = new CancellationTokenSource();
        downloadCts = cts;
        var opt = orchestrator.ActiveModel;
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
        if (prefs.Skydive.Contacts.TryGetValue(name, out string? old) && old != val &&
            !PrivatePrompt.Confirm(Window.GetWindow(this), $"Replace the saved destination for {name}?\n{old}\n→ {val}", "Update contact")) return;
        orchestrator?.CancelPending();
        prefs.Skydive.Contacts[name] = val;
        savePrefs();
        audit("Skydive contact saved");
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
                if (!PrivatePrompt.Confirm(Window.GetWindow(this), $"Remove {name} · {val} from Skydive contacts?", "Remove contact")) return;
                orchestrator?.CancelPending();
                prefs.Skydive.Contacts.Remove(name);
                savePrefs();
                audit("Skydive contact removed");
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
        CancelShare();
        DocumentsPage.Stop();
        DeskPage.Stop();
        NotesPage.Dispose();
        watch?.Dispose();
        disposed = true;
        try { downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        orchestrator?.Dispose();
        hud?.AllowClose();
        hud?.Close();
    }
}
