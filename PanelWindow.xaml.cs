using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Dot.Assistant;
using Dot.Core;
using Dot.Google;
using Microsoft.Win32;

namespace Dot;

public partial class PanelWindow : Window, IDisposable
{
    readonly string directory;
    readonly Preferences prefs;
    readonly GoogleService google;
    readonly Func<string, string> launchApp;
    readonly ScheduleStore store;
    readonly LocalAi ai = new();
    readonly Voice voice = new();
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? login;
    Bubble? bubble;
    bool updating, disposed;
    const string AllAccounts = "All connected accounts";
    Style Theme(string name) => (Style)FindResource(name);
    static Visibility ShowIf(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    internal PanelWindow(string directory, Preferences prefs, GoogleService? googleService = null, Func<string, string>? launch = null)
    {
        this.directory = directory;
        this.prefs = prefs;
        knowledge = new Knowledge(directory);
        google = googleService ?? new GoogleService(directory,prefs.Secrets);
        launchApp = launch ?? Requests.Launch;
        store = new ScheduleStore(directory);
        ((App)Application.Current).ChooseAppearance(prefs.Appearance);
        InitializeComponent();
        var choice = prefs.Appearance switch
        {
            AppearanceMode.Dark => ThemeDark,
            AppearanceMode.Light => ThemeLight,
            _ => ThemeWindows
        };
        choice.IsChecked = true;
        ThemeWindows.Checked += AppearanceChanged;
        ThemeDark.Checked += AppearanceChanged;
        ThemeLight.Checked += AppearanceChanged;
        WindowPrivacy.Protect(this);
        IsVisibleChanged += (_,_) => { if (!IsVisible) { StopOpeningMotion(); CloseBriefing(); } };
        WindowPrivacy.Changed += DisplayPrivacy;
        PrivateSwitch.IsChecked = prefs.PrivateMode;
        PrivateSwitch.Checked += PrivateChanged;
        PrivateSwitch.Unchecked += PrivateChanged;
        GoogleSwitch.Checked += GoogleChanged;
        GoogleSwitch.Unchecked += GoogleChanged;
        WindowPrivacy.Set(prefs.PrivateMode);
        Logo.Children.Add(App.Art());
        WelcomeOrb.Children.Add(App.Art());
        VoiceOrb.Children.Add(App.Art());
        VoiceOrb.CacheMode = new BitmapCache(1.5);
        SkydiveSettingsView.Initialize(prefs, google, SavePreferences, RefreshAccounts, Audit,
            () => login != null, () => SkydiveView?.StopScreenWatch());
        SkydiveView.Initialize(prefs, ai, voice, google, SavePreferences, Audit,
            () => { bubble?.OpenPanel(); SelectTab(TabSkydive); },
            () => { bubble?.OpenPanel(); SelectTab(TabSettings); SkydiveSettingsView.RevealGoogleSection(); },
            PauseWakeForSkydive,
            RefreshSensing,
            () => login != null || SkydiveSettingsView.IsGoogleBusy,
            () => { if (IsVisible) Collapse(); });
        SkydiveView.CanWatchScreen = () => LocalOnly && !sessionLocked && !picking && !disposed;
        SkydiveSettingsView.SilenceRequested += SkydiveView.Orchestrator.SilenceReplies;
        SkydiveSettingsView.PlaySample = SkydiveView.Orchestrator.PreviewSampleAsync;
        SkydiveView.OpenVoiceSettings = () => { SelectTab(TabSettings); SkydiveSettingsView.ContinuousCheck.BringIntoView(); };
        SkydiveView.InitializeWorkspaces(directory, ai, knowledge, store, UpdateJobs, () =>
        {
            if (!GoogleActive || login != null || !google.Accounts.Any(email => google.CanWrite(email, false)))
                return "Calendar needs a connected Google account with event creation enabled in Settings.";
            OpenGoogleComposer(false);
            return GoogleStatus.Text;
        });
        ProviderView.Initialize(prefs, google, () => prefs.Save(directory), Audit,
            () => !disposed && !sessionLocked && !picking && login == null && googleRequests == 0 &&
                !SkydiveSettingsView.IsGoogleBusy && WindowState != WindowState.Minimized,
            () => { if (!disposed) RefreshAccess(); }, RefreshAccounts, Path.Combine(directory, "web-browser"));
        InitializeBriefing();
        Audit("Dot opened");
        AddSuggestion("\uE8FD", "Help me plan my day", "Help me plan my day. Ask me what I need to get done first.");
        AddSuggestion("\uE916", "Remind me to stretch in 20 minutes", "Remind me to stretch in 20 minutes");
        AddSuggestion("\uE787", "Start focus mode for 25 minutes", "Start focus mode for 25 minutes");
        ActionPicker.ItemsSource = Requests.Actions;
        ActionPicker.SelectedIndex = 0;
        Speak.IsChecked = prefs.Speak;
        ControlSwitch.IsChecked = prefs.ComputerControl;
        ControlSwitch.Checked += ControlChanged;
        ControlSwitch.Unchecked += ControlChanged;
        HandsFreeSwitch.IsChecked = prefs.HandsFreeApps && prefs.ComputerControl;
        HandsFreeSwitch.Checked += HandsFreeChanged;
        HandsFreeSwitch.Unchecked += HandsFreeChanged;
        UpdateVoice();
        AutoStart.IsChecked = Preferences.Startup;
        RefreshAccounts();
        UpdateJobs();
        SelectTab(TabChat);
        voice.PlaybackFailed += message => Dispatcher.BeginInvoke(() => Caption.Text = message);
        Closing += (_, args) => { if (!disposed) { args.Cancel = true; Collapse(); } };
    }

    internal void InitializeDesktop(Bubble owner)
    {
        bubble = owner;
        Keys.Text = (owner.HasPrivateShortcut ? "Ctrl + Shift + Space toggles Dot. " : "Ctrl + Shift + Space is already used by another app. ") +
            (owner.HasShortcut ? "Ctrl + Alt + Space toggles chat. " : "") +
            (owner.HasSkydiveShortcut ? "Ctrl + Alt + V triggers Skydive voice. " : "Ctrl + Alt + V is already used by another app. ") +
            (owner.HasHideShortcut ? "Ctrl + Alt + H hides or restores all Dot windows. " : "Reopen Dot from its shortcut to restore the orb. ") +
            "Drag the dot to move it. Right-click for more options.";
        UpdateCaption();
        timer.Tick += Tick;
        timer.Start();
        RefreshSensing();
    }

    internal void SavePreferences()
    {
        try { prefs.Save(directory); }
        catch (Exception ex)
        {
            PrivatePrompt.Inform(this, $"Could not save local settings and activity.\n{ex.Message}");
        }
    }

    void ChangeTab(object sender, RoutedEventArgs e) => SelectTab((Button)sender);

    void AppearanceChanged(object sender, RoutedEventArgs e)
    {
        prefs.Appearance = sender == ThemeDark ? AppearanceMode.Dark :
            sender == ThemeLight ? AppearanceMode.Light : AppearanceMode.Windows;
        ((App)Application.Current).ChooseAppearance(prefs.Appearance);
        Audit("Appearance changed to " + prefs.Appearance);
        SavePreferences();
    }

    internal static void SetSegment(Button button, bool selected)
    {
        if (selected) button.SetResourceReference(Control.BackgroundProperty, "Selected");
        else button.Background = Brushes.Transparent;
        button.SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "Secondary");
    }

    void SelectTab(Button tab)
    {
        if (picking) return;
        CloseBriefing();
        if (ProviderView.Visibility == Visibility.Visible)
        {
            ProviderView.Leave();
            ProviderView.Visibility = Visibility.Collapsed;
            SetProviderWide(false);
        }
        if (tab != TabSkydive) SkydiveView.StopScreenWatch();
        foreach (var b in new[] {TabChat, TabSkydive, TabJobs, TabSettings})
            SetSegment(b, b == tab);
        AskHost.Visibility = Clear.Visibility = ChatView.Visibility = ShowIf(tab == TabChat);
        HighlightAssistant(AskLocal);
        SkydiveView.Visibility = ShowIf(tab == TabSkydive);
        JobsView.Visibility = ShowIf(tab == TabJobs);
        if (tab == TabSkydive) SkydiveView.RefreshModelStatus();
        SettingsView.Visibility = ShowIf(tab == TabSettings);
        if (tab == TabSettings) SkydiveSettingsView.RefreshGoogleCard();
        if (tab != TabSettings) VoiceTestResult.Text = "";
        if (tab != TabChat) ClearAlternateSpeech();
        if (tab != TabChat) { StopListening(); voice.Stop(); }
        RefreshAccess();
        if (tab == TabJobs) { PreviewTime(tab, null); UpdateJobs(); }
        if (tab == TabSettings && discovery == null && bubble != null && ModelPicker.Items.Count == 0) _ = RefreshModels();
        if (tab == TabChat) FocusInput();
    }

    internal void ShowJobs() => SelectTab(TabJobs);
    internal void OpenSkydive() { bubble?.OpenPanel(); SelectTab(TabSkydive); }
    internal void ToggleSkydiveVoice()
    {
        if (!Online && !ProviderView.IsSending) SkydiveView.ToggleVoiceFromHotkey();
    }
    internal void HideSkydiveHud() => SkydiveView.HideHud();
    internal bool IsListening => ListeningView.Visibility == Visibility.Visible;
    void SetListening(bool active)
    {
        if (active) CloseBriefing();
        ListeningView.Visibility = ShowIf(active);
        MainContent.Visibility = ShowIf(!active);
        bubble?.PositionPanel();
        DoubleAnimation? pulse = null;
        if (active && SystemParameters.ClientAreaAnimation)
        {
            pulse = new DoubleAnimation(.94, 1.1, TimeSpan.FromSeconds(.85))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Timeline.SetDesiredFrameRate(pulse, 20);
        }
        Pulse.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        Pulse.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }
    internal void FocusInput()
    {
        if (ChatView.Visibility == Visibility.Visible) Input.Focus();
    }

    internal void Collapse()
    {
        SkydiveView.StopScreenWatch();
        StopListening();
        VoiceTestResult.Text = "";
        ClearAlternateSpeech();
        voice.Stop();
        if (Online) SelectTab(TabChat);
        DropAttachment();
        Hide();
        EndTrialIfPaused();
    }

    void HidePanel(object sender, RoutedEventArgs e) => Collapse();
    void EnablePrivacy(object sender, RoutedEventArgs e)
    {
        if (PrivateSwitch.IsChecked == true) WindowPrivacy.VerifyAll();
        else PrivateSwitch.IsChecked = true;
    }
    void PrivateChanged(object sender, RoutedEventArgs e)
    {
        prefs.PrivateMode = PrivateSwitch.IsChecked == true;
        if (prefs.PrivateMode) { voice.Stop(); SkydiveView.Orchestrator.SilenceReplies(); bubble?.BeforeCapture(); }
        WindowPrivacy.Set(prefs.PrivateMode);
        SkydiveSettingsView?.RefreshSampleHint();
        UpdateVoice();
        Audit(prefs.PrivateMode ? "Private mode enabled" : "Private mode disabled");
        SavePreferences();
    }
    void DisplayPrivacy()
    {
        bool ok = WindowPrivacy.Available;
        RefreshBriefingAccess();
        if (!WindowPrivacy.Enabled || !ok || WindowState == WindowState.Minimized)
            ProviderView?.StopScreenWatch();
        PrivateState.Text = WindowPrivacy.Enabled && ok ? "Private: ON" : "Private: OFF";
        PrivateState.SetResourceReference(TextBlock.ForegroundProperty, ok && WindowPrivacy.Enabled ? "Accent" : "Warning");
        CaptureWarning.Visibility = ShowIf(!WindowPrivacy.Enabled || !ok);
        CaptureReason.Text = !WindowPrivacy.Enabled ? "Private mode is off. Dot can appear in screenshots and screen shares."
            : "Windows couldn’t verify protection. Hide Dot before sharing.";
        ProtectNow.Content = WindowPrivacy.Enabled ? "Retry" : "Turn on";
        CaptureDescription.Text = !ok ? "Windows could not verify capture protection. Hide Dot or share just one app."
            : WindowPrivacy.Enabled ? "Windows capture exclusion verified. Replies stay silent and reminders stay inside Dot. Check your meeting preview."
            : "Dot may appear in screenshots and recordings. Turn this on before sharing your screen.";
    }
    void HideAll(object sender, RoutedEventArgs e) => bubble?.HideAll();
    void PanelKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (SkydiveView.Orchestrator.ConversationMode && !SkydiveView.IsScreenWatching &&
                SkydiveView.Orchestrator.PendingAction == null &&
                SkydiveView.Orchestrator.State is Skydive.SkydiveState.Thinking or Skydive.SkydiveState.Speaking)
            {
                SkydiveView.Orchestrator.CancelCurrentTurn();
                e.Handled = true;
                return;
            }
            if (SkydiveView.IsScreenWatching || SkydiveView.Orchestrator.IsBusy || SkydiveView.Orchestrator.PendingAction != null ||
                SkydiveView.Orchestrator.PlanStatus.PausedCount > 0)
            {
                SkydiveView.Orchestrator.StopAll();
                e.Handled = true;
                if (SkydiveView.Visibility != Visibility.Visible) Collapse();
                return;
            }
            e.Handled = true;
            if (BriefingHost.IsVisible) ShowJobs();
            else Collapse();
        }
        if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && ChatView.IsVisible)
        {
            e.Handled = true;
            if (!e.IsRepeat) PickScreen(this, e);
        }
        if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control && (ChatView.IsVisible || IsListening))
        {
            e.Handled = true;
            if (!e.IsRepeat) Dictate(this, e);
        }
    }
    void Quit(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
    void HelpClicked(object sender, RoutedEventArgs e) { SelectTab(TabChat); Help(); }

    void StartupChanged(object sender, RoutedEventArgs e)
    {
        try { Preferences.Startup = AutoStart.IsChecked == true; Audit(Preferences.Startup ? "Startup enabled" : "Startup disabled"); }
        catch (Exception ex)
        {
            AutoStart.IsChecked = Preferences.Startup;
            PrivatePrompt.Inform(this, ex.Message);
        }
    }

    void SpeakChanged(object sender, RoutedEventArgs e)
    {
        prefs.Speak = !WindowPrivacy.Enabled && prefs.VoiceEnabled && Speak.IsChecked == true;
        Audit(prefs.Speak ? "Spoken replies enabled" : "Spoken replies disabled");
        if (!prefs.Speak) voice.Stop();
        SavePreferences();
    }

    void RefreshAccounts()
    {
        updating = true;
        Accounts.Children.Clear();
        var accounts = google.Accounts;
        foreach (string email in accounts)
        {
            var row = new DockPanel { Margin = new Thickness(0,0,0,7) };
            var remove = new Button { Content = "Disconnect", Padding = new Thickness(9,5,9,5) };
            remove.Click += (_, _) =>
            {
                if (!PrivatePrompt.Confirm(this, $"Remove {email} from Dot on this PC? Any routine using only this account will need to be paused or replaced.", "Disconnect Google")) return;
                try
                {
                    google.Disconnect(email);
                    Audit("Google account disconnected");
                    RefreshAccounts();
                    SavePreferences();
                    GoogleStatus.Text = "Disconnected locally. You can revoke access in your Google account.";
                }
                catch (Exception error) { GoogleStatus.Text = error.Message; }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = email + "\n" + google.AccessLabel(email), VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0,0,6,0) });
            Accounts.Children.Add(row);
        }
        RefreshGoogleControls();
        GoogleStatus.Text = "";
        var readable = accounts.Where(google.CanRead).ToArray();
        AccountPanel.Visibility = ShowIf(readable.Length > 0);
        AccountPicker.ItemsSource = new[] {AllAccounts}.Concat(readable).ToArray();
        if (!readable.Contains(prefs.Account)) prefs.Account = "*";
        AccountPicker.SelectedItem = prefs.Account == "*" ? AllAccounts : prefs.Account;
        updating = false;
        SkydiveSettingsView?.RefreshGoogleCard();
    }

    void AccountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || AccountPicker.SelectedItem is not string email) return;
        prefs.Account = email == AllAccounts ? "*" : email;
        SavePreferences();
        UpdateCaption();
    }

    void Guide(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "GoogleSetup.html");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            Audit("Opened Google setup guide");
        }
        catch (Exception) { GoogleStatus.Text = "Open GoogleSetup.html in the Dot folder."; }
    }

    void Import(object sender, RoutedEventArgs e)
    {
        if (!GoogleActive || login != null || SkydiveSettingsView.IsGoogleBusy) return;
        var path = PrivatePicker.Choose(this, "Google Desktop OAuth client", [".json"]);
        if (path == null || !GoogleActive || login != null) return;
        try
        {
            LocalAttachment.CheckLocalPath(path);
            google.ImportClient(path);
            Audit("Google OAuth client imported");
            RefreshAccounts();
            GoogleStatus.Text = "Setup complete. Choose a sign-in option.";
            ConnectButton.Focus();
        }
        catch (Exception ex) { Audit("Google client import failed"); GoogleStatus.Text = ex.Message; }
        GoogleStatus.BringIntoView();
    }

    void CancelGoogleLogin(object sender, RoutedEventArgs e) => login?.Cancel();

    async void GoogleEmailKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) await BeginGoogleLogin(useEmail: true);
    }

    async void Connect(object sender, RoutedEventArgs e) =>
        await BeginGoogleLogin(useEmail: sender == EmailButton);

    async Task BeginGoogleLogin(bool useEmail)
    {
        if (login != null || SkydiveSettingsView.IsGoogleBusy || !GoogleActive || disposed) return;
        if (!google.IsConfigured)
        {
            GoogleStatus.Text = "Finish the one-time setup below before signing in.";
            GoogleGuide.Focus();
            GoogleGuide.BringIntoView();
            return;
        }
        // The account chooser must never read or forward the email field.
        string? hint = null;
        if (useEmail)
        {
            try { hint = GoogleDraft.Address(GoogleEmail.Text); }
            catch (InvalidOperationException ex)
            {
                GoogleStatus.Text = ex.Message;
                GoogleEmail.Focus();
                GoogleStatus.BringIntoView();
                return;
            }
        }
        bool services = ReadServices.IsChecked == true;
        bool mail = SendMailGrant.IsChecked == true, calendar = CreateEventGrant.IsChecked == true;
        string account = hint == null ? "Choose an account on accounts.google.com."
            : $"Send {hint} to accounts.google.com in the sign-in URL. It may appear in browser history.";
        if (!PrivatePrompt.Confirm(this, account + "\nStop screen sharing before opening your browser.\n\nRequested access\n• Verified email" +
            (services ? "\n• Read Gmail, Calendar, Drive metadata and Tasks" : "") +
            (mail ? "\n• Send Gmail after review" : "") +
            (calendar ? "\n• View, create, edit and delete events on calendars you own. Dot only creates approved events." : "") +
            "\n\nThis replaces Dot’s saved access for the account you choose.", "Google sign-in"))
        {
            Audit("Google sign-in declined before opening browser");
            return;
        }
        if (!GoogleActive || disposed || login != null) return;
        login = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, googleSession!.Token);
        RefreshAccess();
        GoogleStatus.Text = "Finish signing in at accounts.google.com in your browser.";
        CancelLogin.Focus();
        GoogleStatus.BringIntoView();
        try
        {
            Audit("Google sign-in requested");
            string email = await google.ConnectAsync(services,mail,calendar,login.Token,hint);
            Audit("Google account connected");
            GoogleEmail.Clear();
            RefreshAccounts();
            ReadServices.IsChecked = SendMailGrant.IsChecked = CreateEventGrant.IsChecked = false;
            GoogleStatus.Text = $"Connected {email} · {google.AccessLabel(email)}";
        }
        catch (OperationCanceledException)
        {
            Audit("Google sign-in cancelled");
            if (GoogleActive) GoogleStatus.Text = "Sign-in cancelled. You can close the browser tab.";
        }
        catch (Exception ex) { Audit("Google sign-in failed"); GoogleStatus.Text = ex.Message; }
        finally
        {
            login.Dispose();
            login = null;
            RefreshAccess();
            if (GoogleActive && SettingsView.IsVisible) GoogleStatus.BringIntoView();
        }
    }

    Task? discovery;
    void ReloadModels(object sender, RoutedEventArgs e) => _ = RefreshModels();
    Task RefreshModels() => discovery is { IsCompleted: false } ? discovery : discovery = Discover();

    async Task Discover()
    {
        ModelStatus.Text = "Looking for local Ollama models…";
        ModelPicker.IsEnabled = false;
        try
        {
            var models = await ai.ModelsAsync(lifetime.Token);
            updating = true;
            ModelPicker.ItemsSource = models;
            ModelPicker.SelectedItem = models.Contains(prefs.Model) ? prefs.Model :
                models.FirstOrDefault(name => name == "qwen3.5:0.8b") ?? models.FirstOrDefault();
            prefs.Model = ModelPicker.SelectedItem as string ?? "";
            ModelStatus.Text = models.Count == 0 ? "Install a local chat model in Ollama, then refresh." :
                "Chat runs on this PC. The first reply may take a minute.";
        }
        catch (Exception ex) { ModelStatus.Text = ex.Message; }
        finally
        {
            updating = false;
            ModelPicker.IsEnabled = true;
            UpdateCaption();
        }
    }

    void ModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || ModelPicker.SelectedItem is not string model) return;
        prefs.Model = model;
        Audit("Local model changed");
        SavePreferences();
    }

    void UpdateCaption()
    {
        if (busy != null || listening != null) return;
        Caption.Text = GoogleActive ? "Google online  ·  " + (prefs.Account == "*" ? AllAccounts : prefs.Account)
            : attachment != null ? "On this PC only" : (bubble?.HasPrivateShortcut == true ? "Ctrl + Shift + Space" : "Local only");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CloseBriefing();
        WindowPrivacy.Changed -= DisplayPrivacy;
        timer.Stop();
        trialTimer?.Stop();
        lifetime.Cancel();
        googleSession?.Dispose();
        ProviderView.Dispose();
        SkydiveView.Dispose();
        SkydiveSettingsView.Dispose();
        DropAttachment();
        voice.Dispose();
        ai.Dispose();
        lifetime.Dispose();
    }
}
