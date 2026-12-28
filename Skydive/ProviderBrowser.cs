using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Dot.Skydive;

internal sealed class ProviderBrowser : IDisposable
{
    readonly Grid host;
    readonly Action<string> onUrlChanged;
    readonly Action<string> onStatus;
    readonly Action<string> audit;
    readonly SemaphoreSlim initGate = new(1, 1);
    readonly Dictionary<string, string> lastUrls = new(StringComparer.Ordinal);
    CoreWebView2Environment? env;
    WebView2CompositionControl? control;
    Window? authPopup;
    int generation;
    bool disposed, ready;

    internal bool EmbeddedBrowserEnabled { get; set; } = true;
    internal string UserDataFolder { get; set; } = "";
    internal string CurrentProvider { get; private set; } = "";
    internal string CurrentUrl { get; private set; } = "";
    internal bool CanGoBack => ready && control?.CoreWebView2?.CanGoBack == true;
    internal bool IsReady => ready;

    internal ProviderBrowser(Grid surfaceHost, Action<string> urlChanged, Action<string> statusChanged, Action<string> auditLog)
    {
        host = surfaceHost;
        onUrlChanged = urlChanged;
        onStatus = statusChanged;
        audit = auditLog;
    }

    internal async Task ShowProviderAsync(string provider, bool goHome = false)
    {
        if (disposed || string.IsNullOrEmpty(provider)) return;
        if (CurrentProvider != provider) Leave();
        CurrentProvider = provider;
        int session = generation;
        string target = !goHome && lastUrls.TryGetValue(provider, out string? saved) && ProviderBrowserPolicy.CanAttach(provider, saved)
            ? saved
            : ProviderBrowserPolicy.HomeUrl(provider);
        if (!EmbeddedBrowserEnabled || string.IsNullOrWhiteSpace(UserDataFolder))
        {
            CurrentUrl = target;
            onUrlChanged(target);
            return;
        }
        onUrlChanged(target);

        if (!await EnsureReadyAsync(session) || disposed || session != generation) return;
        try
        {
            string? current = control?.CoreWebView2?.Source;
            if (goHome || !string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
            {
                CurrentUrl = "";
                control!.CoreWebView2!.Navigate(target);
            }
        }
        catch (Exception)
        {
            onStatus("Could not open " + provider + " in Dot. Try Reload or Account → System browser.");
        }
    }

    internal void GoBack()
    {
        if (CanGoBack) control!.CoreWebView2!.GoBack();
    }

    internal void Reload()
    {
        if (ready && control?.CoreWebView2 != null) control.CoreWebView2.Reload();
        else if (CurrentProvider.Length > 0) _ = ShowProviderAsync(CurrentProvider, goHome: true);
    }

    internal Task GoHomeAsync() => CurrentProvider.Length > 0 ? ShowProviderAsync(CurrentProvider, goHome: true) : Task.CompletedTask;

    internal async Task<bool> SendToPageAsync(string base64Png, string? questionText)
    {
        var view = control;
        string url = CurrentUrl;
        if (disposed || !ready || !EmbeddedBrowserEnabled || authPopup != null || !host.IsVisible || view == null ||
            string.IsNullOrEmpty(base64Png) || !ProviderBrowserPolicy.CanAttach(CurrentProvider, url) ||
            view.CoreWebView2?.Source != url) return false;
        view.Focus();
        await Task.Yield();
        if (disposed || view != control || view.CoreWebView2?.Source != url) return false;
        string script = ProviderBrowserPolicy.BuildComposerAttachScript(CurrentProvider, url, base64Png, questionText);
        string raw = await view.ExecuteScriptAsync(script);
        return view == control && raw is "\"attached-paste\"" or "\"attached-drop\"" or
            "\"attached-paste-and-filled\"" or "\"attached-drop-and-filled\"";
    }

    internal async Task ClearLoginsAsync()
    {
        ClosePopups();
        if (!ready || control?.CoreWebView2?.Profile == null)
            throw new InvalidOperationException("Wait for the browser to load and try again.");
        int session = generation;
        await control.CoreWebView2.Profile.ClearBrowsingDataAsync();
        lastUrls.Clear();
        audit("Virtual browser sessions cleared");
        if (session == generation && CurrentProvider.Length > 0) await ShowProviderAsync(CurrentProvider, goHome: true);
    }

    internal void ClosePopups()
    {
        var popup = authPopup;
        authPopup = null;
        popup?.Close();
    }

    internal void Leave()
    {
        generation++;
        CurrentProvider = CurrentUrl = "";
        ClosePopups();
        ReleaseView();
    }

    void ReleaseView()
    {
        ready = false;
        var view = control;
        control = null;
        if (view == null) return;
        host.Children.Remove(view);
        view.Dispose();
    }

    async Task<bool> EnsureReadyAsync(int session)
    {
        if (disposed || session != generation) return false;
        if (ready) return true;
        await initGate.WaitAsync();
        try
        {
            if (disposed || session != generation) return false;
            if (ready) return true;
            Directory.CreateDirectory(UserDataFolder);
            env ??= await CoreWebView2Environment.CreateAsync(null, UserDataFolder);
            if (disposed || session != generation) return false;
            var view = control = new WebView2CompositionControl();
            host.Children.Add(view);
            await view.EnsureCoreWebView2Async(env);
            if (disposed || session != generation) return false;
            await ConfigureCoreAsync(view.CoreWebView2, session, isPopup: false);
            if (disposed || session != generation) return false;
            ready = true;
            return ready;
        }
        catch (Exception)
        {
            if (!disposed && session == generation)
            {
                ReleaseView();
                onStatus("Virtual browser unavailable. Check WebView2 or use Account → System browser.");
            }
            return false;
        }
        finally { initGate.Release(); }
    }

    async Task ConfigureCoreAsync(CoreWebView2 core, int session, bool isPopup)
    {
        bool Active() => !disposed && session == generation;
        var s = core.Settings;
        s.IsScriptEnabled = true;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        core.IsMuted = WindowPrivacy.Enabled;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.ScreenCaptureStarting += (_, e) => e.Cancel = true;
        core.NotificationReceived += (_, e) => e.Handled = true;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => e.Cancel = true;
        core.SaveAsUIShowing += (_, e) => e.Cancel = true;

        core.NavigationStarting += (_, e) =>
        {
            if (Active() && ProviderBrowserPolicy.CanNavigate(CurrentProvider, e.Uri))
            {
                if (!isPopup) CurrentUrl = "";
                return;
            }
            e.Cancel = true;
            if (!Active()) return;
            onStatus("Blocked a site outside the selected provider and its sign-in pages.");
            audit("Blocked virtual browser navigation");
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            if (Active()) onStatus("Downloads are disabled in Dot’s virtual browser.");
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => { if (Active()) onStatus("Browser interrupted. Click Home to try again."); };

        // Keep file selection in Dot's protected picker. The site's own picker
        // would open a native Windows dialog outside our capture protection.
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            window.addEventListener('click', e => {
              if (e.target instanceof HTMLInputElement && e.target.type === 'file') e.preventDefault();
            }, true);
            """);
        if (!Active()) return;
        if (isPopup)
        {
            core.NewWindowRequested += (_, e) => e.Handled = true;
            return;
        }

        core.SourceChanged += (_, _) =>
        {
            if (!Active()) return;
            string url = core.Source ?? "";
            CurrentUrl = url;
            if (ProviderBrowserPolicy.CanAttach(CurrentProvider, url))
                lastUrls[CurrentProvider] = new Uri(url).GetLeftPart(UriPartial.Path);
            onUrlChanged(url);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (!Active()) return;
            CurrentUrl = e.IsSuccess ? core.Source ?? "" : "";
            onUrlChanged(core.Source ?? "");
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                onStatus("Could not reach provider (" + e.WebErrorStatus + "). Check your connection or try Account → System browser.");
        };
        core.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (!Active() || !host.IsVisible) return;
            var deferral = e.GetDeferral();
            Window? win = null;
            try
            {
                if (!ProviderBrowserPolicy.CanNavigate(CurrentProvider, e.Uri))
                {
                    onStatus("Blocked an external popup.");
                    audit("Blocked external popup window");
                    return;
                }
                if (env == null) return;
                ClosePopups();
                var popupHost = new WebView2CompositionControl();
                var owner = Window.GetWindow(host);
                win = new Window
                {
                    Width = 480,
                    Height = 640,
                    Owner = owner,
                    WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                    Title = "Sign in · Dot Virtual Browser",
                    ShowInTaskbar = false,
                    Topmost = true,
                    Content = popupHost
                };
                win.SetResourceReference(Window.BackgroundProperty, "WindowFill");
                WindowPrivacy.Protect(win);
                win.Closed += (_, _) =>
                {
                    if (authPopup == win) authPopup = null;
                    popupHost.Dispose();
                };
                authPopup = win;
                win.Show();
                if (WindowPrivacy.Enabled && !WindowPrivacy.Available)
                {
                    ClosePopups();
                    onStatus("Sign-in paused. Windows couldn’t verify capture protection.");
                    return;
                }
                await popupHost.EnsureCoreWebView2Async(env);
                if (!Active() || authPopup != win) return;
                await ConfigureCoreAsync(popupHost.CoreWebView2, session, isPopup: true);
                if (!Active() || authPopup != win) return;
                popupHost.CoreWebView2.WindowCloseRequested += (_, _) => win.Close();
                e.NewWindow = popupHost.CoreWebView2;
            }
            catch (Exception)
            {
                if (!Active() || authPopup != win) return;
                ClosePopups();
                onStatus("Could not open sign-in popup.");
            }
            finally
            {
                try { deferral.Complete(); }
                catch (Exception) when (!Active()) { /* Opening view already closed. */ }
            }
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Leave();
        // An asynchronous initialization may still be releasing initGate.
        // No WaitHandle was requested, so leave it to the GC.
    }
}
