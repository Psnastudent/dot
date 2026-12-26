using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Dot.Google;

namespace Dot.Skydive;

public partial class ProviderAsk
{
    void AccountClick(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || operation != null || review != null) return;
        StopScreenWatch();
        bool access = sender == GoogleTab;
        if (!Sheet.IsVisible)
        {
            ClearBrowser.IsEnabled = Provider.Length > 0;
            Sheet.Visibility = Visibility.Visible;
        }
        BrowserPage.Visibility = Show(!access);
        GooglePage.Visibility = Show(access);
        BrowserTab.Background = access ? Brushes.Transparent : Brushes.White;
        GoogleTab.Background = access ? Brushes.White : Brushes.Transparent;
        var dim = new SolidColorBrush(Color.FromRgb(202, 198, 222));
        var dark = new SolidColorBrush(Color.FromRgb(31, 29, 42));
        BrowserTab.Foreground = access ? dim : dark;
        GoogleTab.Foreground = access ? dark : dim;
        ShowIdentity();
        SheetScroll.ScrollToTop();
        Status.Text = !access ? "Virtual browser logins are saved inside Dot on D:."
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
            $"Open {address} in the system browser? It can appear in screen shares. Sign-in there stays separate from Dot’s virtual browser.", "Open browser")
            || !Active || !Sheet.IsVisible) return;
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
            audit(sender == Guide ? "Opened Google setup guide" : "Opened " + Provider + " in system browser");
        }
        catch (Exception) { Status.Text = "Couldn’t open your browser."; }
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
        DiscardReview();
        StopScreenWatch();
        if (verified.Length != 0) audit("Google Watch session ended");
        verified = "";
        Identity.Text = "";
        Email.Clear();
        ShowIdentity();
        UpdateWatch();
    }

    void SignOutClick(object sender, RoutedEventArgs e)
    {
        SignOut();
        Status.Text = "Signed out of Watch on this device.";
    }

    async void ClearBrowserClick(object sender, RoutedEventArgs e)
    {
        if (!Active || !BrowserPage.IsVisible || operation != null) return;
        if (!PrivatePrompt.Confirm(Window.GetWindow(this),
            "Clear cookies, website data and browsing history for ChatGPT, Gemini and Claude in Dot’s virtual browser? This signs you out of all three sites.", "Clear logins")
            || !Active || !BrowserPage.IsVisible) return;
        await RunAsync("Clear browser logins", async ct =>
        {
            ct.ThrowIfCancellationRequested();
            await browser.ClearLoginsAsync();
            Status.Text = "Virtual browser logins cleared.";
        });
    }
}
