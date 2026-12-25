using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Dot.Google;
using Dot.Online;

namespace Dot.Skydive;

public partial class ProviderAsk
{
    void AccountClick(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || operation != null || pending != null) return;
        StopScreenWatch();
        bool access = sender == GoogleTab;
        if (!Sheet.IsVisible)
        {
            Model.Text = model;
            Remember.IsChecked = prefs.ProviderKeyIds.ContainsKey(Provider);
            ApiLabel.Text = Provider + " API key" + (key.Length > 0 ? " · leave blank to keep it" : "");
            ClearBrowser.IsEnabled = !browserMode || Provider.Length > 0;
            Compose.Visibility = Visibility.Collapsed;
            Sheet.Visibility = Visibility.Visible;
        }
        KeyPage.Visibility = Show(!access);
        GooglePage.Visibility = Show(access);
        KeyTab.Background = access ? Brushes.Transparent : Brushes.White;
        GoogleTab.Background = access ? Brushes.White : Brushes.Transparent;
        var dim = new SolidColorBrush(Color.FromRgb(202,198,222));
        var dark = new SolidColorBrush(Color.FromRgb(31,29,42));
        KeyTab.Foreground = access ? dim : dark;
        GoogleTab.Foreground = access ? dark : dim;
        ShowIdentity();
        SheetScroll.ScrollToTop();
        Status.Text = !access ? "Use an API key here. Never enter your password."
            : verified.Length == 0 ? "Sign in on Google’s page. The browser can appear in meetings."
            : "Verified until you sign out, lock Windows or quit Dot.";
    }

    void ShowIdentity()
    {
        SignedOut.Visibility = Show(verified.Length == 0);
        SignedIn.Visibility = Show(verified.Length > 0);
        Identity.Text = verified;
        Setup.Visibility = Show(!google.IsConfigured);
        GoogleLogin.IsEnabled = google.IsConfigured;
    }

    void CloseAccount(object sender, RoutedEventArgs e) => ShowComposer();

    void ApplyKey(object sender, RoutedEventArgs e)
    {
        if (!KeyPage.IsVisible || operation != null || !Active) return;
        try
        {
            string candidate = ApiKey.Password.Length == 0 ? key : ApiKey.Password.Trim();
            TextProvider.CheckKey(candidate);
            string selected = Model.Text.Trim();
            _ = new OutboundText(Provider, selected, "validate");
            bool remember = Remember.IsChecked == true;
            if (remember && !StoreKey(candidate, selected)) return;
            key = candidate;
            model = selected;
            browserMode = false;
            ShowComposer();
            Status.Text = remember ? "Key saved in Windows Credential Manager."
                : "Temporary key. Saved credentials are unchanged.";
            audit(Provider + (remember ? " key saved" : " temporary key selected"));
        }
        catch (ArgumentException error) { Status.Text = error.Message; }
        catch (Exception) { Status.Text = "Couldn’t save credentials. Check Windows Credential Manager."; }
    }

    bool StoreKey(string value, string selected)
    {
        var priorKeys = prefs.ProviderKeyIds;
        var priorModels = prefs.ProviderModels;
        string provider = Provider;
        if (priorKeys.TryGetValue(provider, out var id) && prefs.ReadProviderKey(provider) != value &&
            (!PrivatePrompt.Confirm(Window.GetWindow(this), $"Replace the saved {provider} API key in Windows Credential Manager on this PC?", "Replace key")
            || !Active || provider != Provider || !KeyPage.IsVisible)) return false;
        using var change = new SecretChanges(prefs.Secrets);
        try
        {
            prefs.ProviderKeyIds = new(priorKeys) { [provider] = change.Put(id, value) };
            prefs.ProviderModels = new(priorModels) { [provider] = selected };
            save();
            change.Commit();
            return true;
        }
        catch
        {
            prefs.ProviderKeyIds = priorKeys;
            prefs.ProviderModels = priorModels;
            throw;
        }
    }

    void BrowserClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !Sheet.IsVisible || operation != null) return;
        string address = sender == Guide ? Path.Combine(AppContext.BaseDirectory, "GoogleSetup.html") :
            Provider switch
            {
                "OpenAI" => "https://chatgpt.com/auth/login",
                "Gemini" => "https://gemini.google.com/",
                "Claude" => "https://claude.ai/login",
                _ => throw new InvalidOperationException()
            };
        if (!PrivatePrompt.Confirm(Window.GetWindow(this),
            $"Open {address} in your default browser?\n\nThe browser may appear in screen shares. Dot won’t read your password or browser session.", "Open browser")
            || !Active || !Sheet.IsVisible) return;
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
            audit(sender == Guide ? "Opened Google setup guide" : "Opened " + Provider + " website");
        }
        catch (Exception) { Status.Text = "Couldn’t open the default browser."; }
    }

    void Import(object sender, RoutedEventArgs e)
    {
        if (!Active || !Setup.IsVisible || google.IsConfigured || operation != null) return;
        var path = PrivatePicker.Choose(Window.GetWindow(this), "Google Desktop OAuth client", [".json"]);
        if (path == null || !Active || !Setup.IsVisible || google.IsConfigured) return;
        try
        {
            LocalAttachment.CheckLocalPath(path);
            google.ImportClient(path);
            refreshAccounts();
            ShowIdentity();
            Status.Text = "Setup complete. Continue with Google.";
            audit("Google Desktop client imported");
        }
        catch (Exception) { Status.Text = "Choose a local Desktop OAuth client JSON from Google."; }
    }

    async void SignIn(object sender, RoutedEventArgs e)
    {
        if (!GoogleLogin.IsVisible || !Active || operation != null || !google.IsConfigured) return;
        string? hint;
        try { hint = GoogleSignIn.EmailHint(Email.Text); }
        catch (Exception) { Status.Text = "Enter your Gmail address or leave it blank."; return; }
        string choice = hint == null ? "Choose an account" : $"Use {hint}";
        if (!PrivatePrompt.Confirm(Window.GetWindow(this),
            $"{choice} on accounts.google.com? Dot requests your verified email for Watch this session. No Gmail or Calendar access.\n\nThe browser can appear in a screen share.", "Open Google")
            || !Active || !GoogleLogin.IsVisible) return;
        Status.Text = "Waiting for Google in your browser…";
        await RunAsync("Google Watch verification", async ct =>
        {
            var address = await google.VerifyDeviceAsync(hint, ct);
            ct.ThrowIfCancellationRequested();
            if (!Active || !GooglePage.IsVisible) return;
            verified = address;
            Email.Clear();
            ShowIdentity();
            UpdateWatch();
            Status.Text = "Verified. Choose Done to start Watch.";
        });
    }

    internal void SignOut()
    {
        operation?.Cancel();
        StopScreenWatch();
        if (verified.Length != 0) audit("Google Watch session ended");
        verified = "";
        Identity.Text = "";
        Email.Clear();
        ClearReview();
        RemoveManual();
        Answer.Clear();
        Question.Clear();
        ShowIdentity();
    }

    void SignOutClick(object sender, RoutedEventArgs e)
    {
        SignOut();
        Status.Text = "Signed out of Watch on this device.";
    }

    async void ClearBrowserClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !KeyPage.IsVisible || operation != null) return;
        if (!PrivatePrompt.Confirm(Window.GetWindow(this),
            "Clear signed-in ChatGPT, Gemini, and Claude cookies stored inside Dot’s virtual browser?", "Clear logins")
            || !Active || !KeyPage.IsVisible) return;
        await RunAsync("Clear browser logins", async ct =>
        {
            ct.ThrowIfCancellationRequested();
            await browser.ClearLoginsAsync();
            Status.Text = "Virtual browser logins cleared.";
        });
    }
}
