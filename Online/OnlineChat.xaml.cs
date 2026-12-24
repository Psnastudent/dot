using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Dot.Online;

public partial class OnlineChat : UserControl, IDisposable
{
    internal TextProvider Service { get; set; } = new();
    internal OutboundText? Pending { get; private set; }
    Preferences prefs = null!;
    Action save = null!;
    string provider = "OpenAI", activeKey = "", activeModel = "";
    CancellationTokenSource? sending;
    int inFlight;
    internal bool IsSending => inFlight > 0;
    internal event Action? TransferChanged;
    public OnlineChat() => InitializeComponent();

    internal void Initialize(Preferences settings, Action saveSettings)
    {
        prefs = settings;
        save = saveSettings;
        Reset("OpenAI", readKey: IsVisible);
    }

    void DraftChanged(object sender, TextChangedEventArgs e)
    {
        if (Placeholder != null) Placeholder.Visibility = Draft.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Choose(object sender, RoutedEventArgs e)
    {
        string next = ((Button)sender).Name;
        if (provider != next && sending == null) Reset(next);
    }

    void Reset(string next, bool readKey = true)
    {
        Back(this, new RoutedEventArgs());
        provider = next;
        foreach (var b in new[] { OpenAI, Gemini, Claude })
        {
            b.Background = (Brush)FindResource(b.Name == provider ? "Wash" : "Line");
            b.Foreground = (Brush)FindResource(b.Name == provider ? "Violet" : "Secondary");
        }
        Draft.Clear();
        Transcript.Children.Clear();
        KeyTitle.Text = provider + " API key";
        Secret.Clear();
        activeKey = "";
        bool stored = prefs.ProviderKeyIds.ContainsKey(provider);
        if (readKey && stored)
        {
            try { activeKey = prefs.ReadProviderKey(provider) ?? ""; }
            catch (InvalidOperationException) { /* Show the recovery prompt below. */ }
        }
        activeModel = Model.Text = prefs.ProviderModels.TryGetValue(provider, out var selected) ? selected : OutboundText.Models[provider];
        Remember.IsChecked = stored;
        Setup.Visibility = activeKey.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = activeKey.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = activeKey.Length > 0 ? activeModel : stored && readKey
            ? "Windows Credential Manager couldn’t load the saved key. Enter it again or forget it."
            : "Add a provider key to get started.";
        OnlineScroll.ScrollToTop();
    }

    internal void Leave()
    {
        sending?.Cancel();
        sending = null;
        SetBusy(false);
        Reset(provider, readKey: false);
    }
    internal void Enter(string? requested = null) =>
        Reset(requested != null && OutboundText.Models.ContainsKey(requested) ? requested : provider);

    void OpenSetup(object sender, RoutedEventArgs e)
    {
        Setup.Visibility = Visibility.Visible;
        Empty.Visibility = Visibility.Collapsed;
        OnlineScroll.ScrollToTop();
        Status.Text = activeKey == "" ? "Provide an API key." : "Leave the key blank to keep your current key.";
        Secret.Focus();
    }

    void Apply(object sender, RoutedEventArgs e)
    {
        try
        {
            string key = Secret.Password.Length == 0 ? activeKey : Secret.Password.Trim();
            TextProvider.CheckKey(key);
            var model = Model.Text.Trim();
            _ = new OutboundText(provider, model, "check");
            if (!SaveKey(Remember.IsChecked == true ? key : null, model)) return;
            activeModel = model;
            activeKey = key;
            Secret.Clear();
            Setup.Visibility = Visibility.Collapsed;
            Empty.Visibility = Transcript.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = Remember.IsChecked == true ? "Saved in Windows Credential Manager · " + model : "Key clears when you leave this tab.";
            Draft.Focus();
        }
        catch (ArgumentException error) { Status.Text = error.Message; }
    }

    void Forget(object sender, RoutedEventArgs e)
    {
        if (!SaveKey(null, null)) return;
        Reset(provider);
        Status.Text = "Key removed from Dot.";
    }

    bool SaveKey(string? key, string? model)
    {
        var priorKeys = prefs.ProviderKeyIds;
        var priorModels = prefs.ProviderModels;
        if (priorKeys.TryGetValue(provider, out var id) && key != activeKey)
        {
            var action = key == null ? "Remove" : "Replace";
            if (Window.GetWindow(this) is not Window owner || !IsVisible ||
                !PrivatePrompt.Confirm(owner, $"{action} the saved {provider} API key in Windows Credential Manager on this PC?",
                    $"{action} API key") || !IsVisible) return false;
        }
        try
        {
            using var changes = new SecretChanges(prefs.Secrets);
            prefs.ProviderKeyIds = new(priorKeys);
            prefs.ProviderModels = new(priorModels);
            if (key == null)
            {
                changes.Remove(id);
                prefs.ProviderKeyIds.Remove(provider);
            }
            else prefs.ProviderKeyIds[provider] = changes.Put(id, key);
            if (model == null) prefs.ProviderModels.Remove(provider);
            else prefs.ProviderModels[provider] = model;
            save();
            changes.Commit();
            return true;
        }
        catch (Exception)
        {
            prefs.ProviderKeyIds = priorKeys;
            prefs.ProviderModels = priorModels;
            Status.Text = "Couldn’t update Windows Credential Manager. Previous settings were kept.";
            return false;
        }
    }

    void Review(object sender, RoutedEventArgs e)
    {
        if (sending != null) { sending.Cancel(); return; }
        if (activeKey == "" || Setup.Visibility == Visibility.Visible)
        { OpenSetup(this,e); Status.Text = "Choose Use key first."; return; }
        try
        {
            Pending = new OutboundText(provider, activeModel, Draft.Text);
            ExactText.Text = Pending.Text;
            Destination.Text = $"{Pending}\n{Pending.Destination.Host}";
            ConfirmButton.Content = "Send to " + provider;
            Compose.Visibility = Visibility.Collapsed;
            ReviewPage.Visibility = Visibility.Visible;
        }
        catch (ArgumentException error) { Status.Text = error.Message; }
    }

    void Back(object sender, RoutedEventArgs e)
    {
        Pending = null;
        ExactText.Clear();
        ReviewPage.Visibility = Visibility.Collapsed;
        Compose.Visibility = Visibility.Visible;
    }

    void SetBusy(bool value)
    {
        OpenAI.IsEnabled = Gemini.IsEnabled = Claude.IsEnabled = Configure.IsEnabled = Draft.IsEnabled = !value;
        ReviewButton.Content = value ? "Stop" : "Review";
    }

    async void Confirm(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || !ReviewPage.IsVisible || sending != null || Pending is not OutboundText packet ||
            packet.Provider != provider || packet.Model != activeModel || packet.Text != Draft.Text || packet.Text != ExactText.Text) return;
        Back(sender,e);
        using var session = new CancellationTokenSource();
        sending = session;
        inFlight++;
        TransferChanged?.Invoke();
        SetBusy(true);
        Status.Text = "Waiting for " + provider + "…";
        try
        {
            string reply = await Service.SendConfirmedAsync(packet,activeKey,session.Token);
            if (sending != session) return;
            Draft.Clear();
            Empty.Visibility = Visibility.Collapsed;
            Transcript.Children.Add(new TextBlock { Text = "You", Foreground = (Brush)FindResource("Secondary"), FontSize = 12 });
            Transcript.Children.Add(new TextBlock { Text = packet.Text, Margin = new Thickness(0,3,0,12) });
            Transcript.Children.Add(new TextBlock { Text = provider, Foreground = (Brush)FindResource("Violet"), FontWeight = FontWeights.SemiBold });
            Transcript.Children.Add(new TextBox { Text = reply, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,14) });
            if (Transcript.Children.Count > 48) Transcript.Children.RemoveRange(0,4);
            OnlineScroll.ScrollToEnd();
            Status.Text = "Next send includes only your new message.";
        }
        catch (OperationCanceledException) { if (sending == session) Status.Text = "Stopped. The provider may have received your text."; }
        catch (Exception ex) { if (sending == session) Status.Text = ex is InvalidOperationException ? ex.Message : "Online request failed."; }
        finally
        {
            inFlight--;
            TransferChanged?.Invoke();
            if (sending == session) { sending = null; SetBusy(false); }
        }
    }

    public void Dispose()
    {
        sending?.Cancel();
        activeKey = "";
        Secret.Clear();
        Service.Dispose();
    }
}
