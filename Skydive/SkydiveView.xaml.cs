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

/// <summary>Skydive panel tab providing Whisper voice automation, HUD, and integrated Google setup.</summary>
public partial class SkydiveView : UserControl, IDisposable
{
    private Preferences prefs = null!;
    private GoogleService google = null!;
    private Action savePrefs = null!;
    private Action refreshGoogleGlobal = null!;
    private Action openSkydiveTab = null!;
    private Action<string> audit = null!;
    private Func<bool> isClassicGoogleBusy = () => false;
    private SkydiveOrchestrator? orchestrator;
    private SkydiveHud? hud;
    private SkydiveWatch? watch;
    private CancellationTokenSource? answering;
    private CancellationTokenSource? googleSignInCts;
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

    internal bool IsGoogleBusy => googleSignInCts != null;
    internal Func<bool>? CanWatchScreen { get; set; }
    internal bool IsScreenWatching => watch?.IsWatching == true;
    internal void StopScreenWatch() => watch?.Stop();

    internal void Initialize(
        Preferences preferences,
        LocalAi ai,
        Voice legacyVoice,
        GoogleService googleService,
        Action savePreferences,
        Action onGoogleChanged,
        Action<string> auditAction,
        Action bringSkydiveToFront,
        Action pauseWakeWord,
        Action refreshWakeWord,
        Func<bool> classicGoogleLoginActive,
        Action? stepAsidePanel = null)
    {
        prefs = preferences;
        google = googleService;
        savePrefs = savePreferences;
        refreshGoogleGlobal = onGoogleChanged;
        audit = auditAction;
        openSkydiveTab = bringSkydiveToFront;
        isClassicGoogleBusy = classicGoogleLoginActive;

        orchestrator = new SkydiveOrchestrator(
            prefs,
            ai,
            legacyVoice,
            google,
            auditAction,
            () => OnUi(() =>
            {
                if (disposed) return;
                openSkydiveTab();
                SkydiveGoogleSection.BringIntoView();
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
            PendingTitle.Text = choosing ? "Choose a contact" : "Confirm before sending";
            PendingApproveButton.Visibility = choosing ? Visibility.Collapsed : Visibility.Visible;
            PendingApproveButton.Content = action is { Intent: SkydiveIntent.EmailSend, Sender: "" } ? "Approve & Open Gmail" : "Approve & Send";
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
        ContinuousCheck.IsChecked = prefs.Skydive.ContinuousMode;
        SpeakRepliesCheck.IsChecked = prefs.Skydive.SpeakReplies;
        DesktopControlCheck.IsChecked = prefs.Skydive.AllowDesktopControl;
        AutoOnlineApiCheck.IsChecked = prefs.Skydive.AutoQueryOnlineProviders;
        WakeSkydiveCheck.IsChecked = prefs.Skydive.WakeToSkydive;
        VoiceFocusPicker.SelectedIndex = Math.Clamp(prefs.Skydive.VoiceFocus, 0, 2);
        WhisperModelPicker.ItemsSource = WhisperSpeechEngine.SupportedModels;
        WhisperModelPicker.SelectedValue = WhisperSpeechEngine.FindOption(prefs.Skydive.WhisperModelName).FileName;
        RateSlider.Value = prefs.Skydive.SpeechRate;

        var voices = SkydiveSpeaker.InstalledVoices();
        VoicePicker.ItemsSource = voices;
        if (!string.IsNullOrWhiteSpace(prefs.Skydive.VoiceName) && voices.Contains(prefs.Skydive.VoiceName))
            VoicePicker.SelectedItem = prefs.Skydive.VoiceName;
        else if (voices.Count > 0)
            VoicePicker.SelectedIndex = 0;

        initializing = false;
        RefreshVoiceGate();
        RefreshModelStatus();
        RefreshGoogleCard();
        RefreshContacts();
        RefreshNames();
    }

    private bool WatchAllowed() =>
        !disposed && IsVisible && !IsGoogleBusy && !isClassicGoogleBusy() &&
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
        CommandHint.Text = watch.IsWatching ? "Ask about the active window…" : "Try “open Chrome”";
        var session = watch.SessionToken;
        orchestrator.AskWatchedWindow = watch.IsWatching || watch.IsPaused
            ? (question, ct) => Dispatcher.CheckAccess() ? AskWindowAsync(question, session, ct)
                : Dispatcher.InvokeAsync(() => AskWindowAsync(question, session, ct)).Task.Unwrap()
            : null;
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

    internal void RefreshGoogleCard()
    {
        if (google == null) return;
        var status = SkydiveGoogleBridge.GetStatus(google, prefs.Account);
        if (!status.IsConfigured)
            GoogleAccountSummary.Text = "One-time setup: open Setup guide, save your Desktop OAuth JSON, then click Import JSON.";
        else if (status.Accounts.Count == 0)
            GoogleAccountSummary.Text = "OAuth JSON imported. Click Sign in with Google below (keeps Skydive voice active).";
        else
            GoogleAccountSummary.Text = $"Connected: {string.Join(", ", status.Accounts)}";

        GoogleConnectedList.Children.Clear();
        foreach (string email in status.Accounts)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var remove = new Button { Content = "Disconnect", Padding = new Thickness(8, 4, 8, 4) };
            remove.Click += (_, _) =>
            {
                google.Disconnect(email);
                refreshGoogleGlobal();
                savePrefs();
                RefreshGoogleCard();
                GoogleInlineStatus.Text = $"Disconnected {email}.";
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock
            {
                Text = $"{email} · {google.AccessLabel(email)}",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            GoogleConnectedList.Children.Add(row);
        }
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

    private void ClearLogClicked(object sender, RoutedEventArgs e) => TranscriptBox.Clear();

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

    private void GoogleGuideClicked(object sender, RoutedEventArgs e)
    {
        StopScreenWatch();
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "GoogleSetup.html");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            GoogleInlineStatus.Text = "Open GoogleSetup.html in the Dot folder.";
        }
    }

    private void GoogleImportClicked(object sender, RoutedEventArgs e)
    {
        StopScreenWatch();
        if (googleSignInCts != null || isClassicGoogleBusy())
        {
            GoogleInlineStatus.Text = "Finish or cancel the active Google sign-in before importing a new client.";
            return;
        }
        var owner = Window.GetWindow(this);
        var path = PrivatePicker.Choose(owner, "Google Desktop OAuth client", [".json"]);
        if (path == null) return;
        try
        {
            LocalAttachment.CheckLocalPath(path);
            google.ImportClient(path);
            audit("Google OAuth client imported");
            refreshGoogleGlobal();
            RefreshGoogleCard();
            GoogleInlineStatus.Text = "Google OAuth JSON imported. Click Sign in with Google.";
        }
        catch (Exception ex)
        {
            GoogleInlineStatus.Text = ex.Message;
        }
    }

    private async void GoogleSignInClicked(object sender, RoutedEventArgs e)
    {
        StopScreenWatch();
        if (googleSignInCts != null || isClassicGoogleBusy() || disposed)
        {
            if (!disposed) GoogleInlineStatus.Text = "Finish or cancel the active Google sign-in first.";
            return;
        }
        if (!google.IsConfigured)
        {
            GoogleInlineStatus.Text = "Import your Google Desktop OAuth JSON first (click Setup guide for instructions).";
            return;
        }

        bool read = GoogleReadCheck.IsChecked == true;
        bool mail = GoogleMailCheck.IsChecked == true;
        bool cal = GoogleCalendarCheck.IsChecked == true;

        var cts = new CancellationTokenSource();
        googleSignInCts = cts;
        GoogleSignInButton.IsEnabled = false;
        GoogleCancelButton.Visibility = Visibility.Visible;
        GoogleInlineStatus.Text = "Finish signing in with Google in your browser…";
        try
        {
            string email = await google.ConnectAsync(read, mail, cal, cts.Token);
            if (!disposed)
            {
                audit("Google account connected");
                refreshGoogleGlobal();
                RefreshGoogleCard();
                GoogleInlineStatus.Text = $"Signed in as {email} ({google.AccessLabel(email)}).";
            }
        }
        catch (OperationCanceledException)
        {
            if (!disposed) GoogleInlineStatus.Text = "Google sign-in cancelled.";
        }
        catch (Exception ex)
        {
            if (!disposed) GoogleInlineStatus.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(googleSignInCts, cts)) googleSignInCts = null;
            cts.Dispose();
            if (!disposed)
            {
                GoogleSignInButton.IsEnabled = true;
                GoogleCancelButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void GoogleCancelClicked(object sender, RoutedEventArgs e)
    {
        try { googleSignInCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (initializing || prefs == null) return;
        prefs.Skydive.ContinuousMode = ContinuousCheck.IsChecked == true;
        prefs.Skydive.SpeakReplies = SpeakRepliesCheck.IsChecked == true;
        prefs.Skydive.AllowDesktopControl = DesktopControlCheck.IsChecked == true;
        prefs.Skydive.AutoQueryOnlineProviders = AutoOnlineApiCheck.IsChecked == true;
        prefs.Skydive.WakeToSkydive = WakeSkydiveCheck.IsChecked == true;
        savePrefs();
    }

    private void VoiceFocusChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || prefs == null || VoiceFocusPicker.SelectedIndex < 0) return;
        prefs.Skydive.VoiceFocus = Math.Clamp(VoiceFocusPicker.SelectedIndex, 0, 2);
        savePrefs();
    }

    private void VoiceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || prefs == null || VoicePicker.SelectedItem is not string v) return;
        prefs.Skydive.VoiceName = v;
        savePrefs();
    }

    private void RateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (initializing || prefs == null) return;
        prefs.Skydive.SpeechRate = (int)RateSlider.Value;
        savePrefs();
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
        try { googleSignInCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        orchestrator?.Dispose();
        hud?.AllowClose();
        hud?.Close();
    }
}
