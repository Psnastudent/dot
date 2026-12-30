using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Dot.Google;

namespace Dot.Skydive;

/// <summary>Skydive settings category hosted in Settings for Google/Gmail setup and voice automation options.</summary>
public partial class SkydiveSettingsView : UserControl, IDisposable
{
    private Preferences prefs = null!;
    private GoogleService google = null!;
    private Action savePrefs = null!;
    private Action refreshGoogleGlobal = null!;
    private Action<string> audit = null!;
    private Func<bool> isClassicGoogleBusy = () => false;
    private Action stopScreenWatch = () => { };
    private CancellationTokenSource? googleSignInCts;
    private CancellationTokenSource? preview;
    internal Func<bool, CancellationToken, Task<string>>? PlaySample;
    private bool initializing;
    private bool disposed;

    public SkydiveSettingsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) preview?.Cancel(); else RefreshSampleHint(); };
    }

    internal bool IsGoogleBusy => googleSignInCts != null;
    internal event Action? SilenceRequested;

    internal void Initialize(
        Preferences preferences,
        GoogleService googleService,
        Action savePreferences,
        Action onGoogleChanged,
        Action<string> auditAction,
        Func<bool> classicGoogleLoginActive,
        Action? onPauseScreenWatch = null)
    {
        prefs = preferences;
        google = googleService;
        savePrefs = savePreferences;
        refreshGoogleGlobal = onGoogleChanged;
        audit = auditAction;
        isClassicGoogleBusy = classicGoogleLoginActive;
        stopScreenWatch = onPauseScreenWatch ?? (() => { });

        initializing = true;
        ContinuousCheck.IsChecked = prefs.Skydive.ContinuousMode;
        PreviewSpeechCheck.IsChecked = prefs.Skydive.LivePreview;
        InterruptCheck.IsChecked = prefs.Skydive.HeadsetInterruption;
        AudioInput.IsVisibleChanged += (_, _) => { if (AudioInput.IsVisible) LoadInputs(); };
        SpeakRepliesCheck.IsChecked = prefs.Skydive.SpeakReplies;
        DesktopControlCheck.IsChecked = prefs.Skydive.AllowDesktopControl;
        AutoOnlineApiCheck.IsChecked = prefs.Skydive.AutoQueryOnlineProviders;
        WakeSkydiveCheck.IsChecked = prefs.Skydive.WakeToSkydive;
        VoiceFocusPicker.SelectedIndex = Math.Clamp(prefs.Skydive.VoiceFocus, 0, 2);
        RateSlider.Value = prefs.Skydive.SpeechRate;

        var voices = SkydiveSpeaker.InstalledVoices();
        VoicePicker.ItemsSource = voices;
        if (!string.IsNullOrWhiteSpace(prefs.Skydive.VoiceName) && voices.Contains(prefs.Skydive.VoiceName))
            VoicePicker.SelectedItem = prefs.Skydive.VoiceName;
        else if (voices.Count > 0)
            VoicePicker.SelectedIndex = 0;

        initializing = false;
        RefreshSampleHint();
        RefreshGoogleCard();
    }

    internal void RevealGoogleSection() => SkydiveGoogleSection.BringIntoView();

    internal void RefreshGoogleCard()
    {
        if (google == null || disposed) return;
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

    private void GoogleGuideClicked(object sender, RoutedEventArgs e)
    {
        stopScreenWatch();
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
        stopScreenWatch();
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
        stopScreenWatch();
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
        prefs.Skydive.LivePreview = PreviewSpeechCheck.IsChecked == true;
        prefs.Skydive.HeadsetInterruption = InterruptCheck.IsChecked == true;
        prefs.Skydive.SpeakReplies = SpeakRepliesCheck.IsChecked == true;
        if (!prefs.Skydive.SpeakReplies) SilenceRequested?.Invoke();
        RefreshSampleHint();
        prefs.Skydive.AllowDesktopControl = DesktopControlCheck.IsChecked == true;
        prefs.Skydive.AutoQueryOnlineProviders = AutoOnlineApiCheck.IsChecked == true;
        prefs.Skydive.WakeToSkydive = WakeSkydiveCheck.IsChecked == true;
        savePrefs();
    }

    private void RefreshInputsClicked(object sender, RoutedEventArgs e) => LoadInputs();

    private void LoadInputs()
    {
        if (initializing || disposed) return;
        initializing = true;
        try
        {
            AudioInput.ItemsSource = WhisperSpeechEngine.Microphones();
            AudioInput.SelectedValue = prefs.Skydive.MicrophoneId;
            AudioInputHint.Text = AudioInput.SelectedIndex < 0
                ? "Selected microphone unavailable. வேறு மைக்கைத் தேர்வு செய்யுங்கள்."
                : "Changes apply on the next recording.";
        }
        catch (Exception) { AudioInputHint.Text = "Check Windows microphone settings, then refresh inputs."; }
        finally { initializing = false; }
    }

    private void InputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || disposed || AudioInput.SelectedValue is not string id) return;
        prefs.Skydive.MicrophoneId = id;
        AudioInputHint.Text = "Selected for the next recording.";
        savePrefs();
        audit("Skydive microphone selection changed");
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
        preview?.Cancel();
        prefs.Skydive.VoiceName = v;
        RefreshSampleHint();
        savePrefs();
    }

    internal void RefreshSampleHint()
    {
        if (prefs == null || disposed || VoiceStatus == null) return;
        if (prefs.PrivateMode || !prefs.VoiceEnabled || !prefs.Skydive.SpeakReplies) preview?.Cancel();
        VoiceStatus.Text = prefs.PrivateMode ? "Private mode is on. Spoken replies and samples are silent."
            : !prefs.VoiceEnabled || !prefs.Skydive.SpeakReplies ? "Enable voice and spoken replies to preview."
            : KittenVoice.Selected(prefs.Skydive.VoiceName) && KittenVoice.IsInstalled
            ? "KittenTTS for English. Tamil uses its own local voice." : "Windows voice for English. Tamil uses its own local voice.";
    }

    private async void SampleClicked(object sender, RoutedEventArgs e)
    {
        if (preview != null) { preview.Cancel(); return; }
        if (PlaySample == null || disposed) return;
        using var source = preview = new CancellationTokenSource();
        bool tamil = sender == PreviewTamil;
        var button = tamil ? PreviewTamil : PreviewEnglish;
        var other = tamil ? PreviewEnglish : PreviewTamil;
        var label = button.Content;
        button.Content = "Stop";
        other.IsEnabled = false;
        VoiceStatus.Text = "Preparing the local sample…";
        try
        {
            var result = await PlaySample(tamil, source.Token);
            if (!disposed && !source.IsCancellationRequested) VoiceStatus.Text = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!disposed) VoiceStatus.Text = "Check the selected voice and audio device."; }
        finally
        {
            preview = null;
            button.Content = label;
            other.IsEnabled = true;
            if (source.IsCancellationRequested) RefreshSampleHint();
        }
    }

    private void RateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (initializing || prefs == null) return;
        prefs.Skydive.SpeechRate = (int)RateSlider.Value;
        savePrefs();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        preview?.Cancel();
        try { googleSignInCts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
