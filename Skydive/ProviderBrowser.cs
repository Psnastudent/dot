using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    string desiredUrl = "";
    bool disposed;

    internal bool EmbeddedBrowserEnabled { get; set; } = true;
    internal string UserDataFolder { get; set; } = "";
    internal string CurrentProvider { get; private set; } = "";
    internal string CurrentUrl { get; private set; } = "";
    internal bool CanGoBack => control?.CoreWebView2?.CanGoBack == true;
    internal bool IsReady => control?.CoreWebView2 != null;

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
        CurrentProvider = provider;
        string target = !goHome && lastUrls.TryGetValue(provider, out string? saved) && ProviderBrowserPolicy.IsAllowedNavigation(saved)
            ? saved
            : ProviderBrowserPolicy.HomeUrl(provider);
        desiredUrl = target;
        CurrentUrl = target;
        onUrlChanged(target);
        if (!EmbeddedBrowserEnabled || string.IsNullOrWhiteSpace(UserDataFolder)) return;

        if (!await EnsureReadyAsync() || disposed || desiredUrl != target) return;
        try
        {
            string? current = control?.CoreWebView2?.Source;
            if (goHome || !string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
                control!.CoreWebView2!.Navigate(target);
        }
        catch (Exception)
        {
            onStatus("Could not open " + provider + " in the virtual browser. Try Reload or API mode.");
        }
    }

    internal void GoBack()
    {
        if (CanGoBack) control!.CoreWebView2!.GoBack();
    }

    internal void Reload()
    {
        if (control?.CoreWebView2 != null) control.CoreWebView2.Reload();
        else if (CurrentProvider.Length > 0) _ = ShowProviderAsync(CurrentProvider, goHome: true);
    }

    internal Task GoHomeAsync() => CurrentProvider.Length > 0 ? ShowProviderAsync(CurrentProvider, goHome: true) : Task.CompletedTask;

    internal async Task<bool> SendToPageAsync(string base64Png, string? questionText)
    {
        if (disposed || !EmbeddedBrowserEnabled || control?.CoreWebView2 == null) return false;
        string script = ProviderBrowserPolicy.BuildComposerAttachScript(base64Png, questionText);
        string raw = await control.ExecuteScriptAsync(script);
        return raw.Contains("attached", StringComparison.Ordinal) || raw.Contains("filled", StringComparison.Ordinal);
    }

    internal async Task ClearLoginsAsync()
    {
        ClosePopups();
        lastUrls.Clear();
        if (control?.CoreWebView2?.Profile != null)
        {
            await control.CoreWebView2.Profile.ClearBrowsingDataAsync();
            audit("Virtual browser sessions cleared");
            if (CurrentProvider.Length > 0) await ShowProviderAsync(CurrentProvider, goHome: true);
        }
    }

    internal void ClosePopups()
    {
        var popup = authPopup;
        authPopup = null;
        if (popup != null && popup.IsLoaded) popup.Close();
    }

    async Task<bool> EnsureReadyAsync()
    {
        if (disposed) return false;
        if (control?.CoreWebView2 != null) return true;
        await initGate.WaitAsync();
        try
        {
            if (disposed) return false;
            if (control?.CoreWebView2 != null) return true;
            Directory.CreateDirectory(UserDataFolder);
            env ??= await CoreWebView2Environment.CreateAsync(null, UserDataFolder);
            if (disposed) return false;
            if (control == null)
            {
                control = new WebView2CompositionControl();
                host.Children.Clear();
                host.Children.Add(control);
            }
            await control.EnsureCoreWebView2Async(env);
            if (disposed) return false;
            ConfigureCore(control.CoreWebView2, isPopup: false);
            return true;
        }
        catch (Exception)
        {
            onStatus("Virtual browser runtime unavailable. Switch to API mode under Account.");
            return false;
        }
        finally { initGate.Release(); }
    }

    void ConfigureCore(CoreWebView2 core, bool isPopup)
    {
        var s = core.Settings;
        s.IsScriptEnabled = true;
        s.AreDefaultScriptDialogsEnabled = true;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = true;
        s.AreDefaultContextMenusEnabled = true;

        core.NavigationStarting += (_, e) =>
        {
            if (ProviderBrowserPolicy.IsAllowedInitialOrBlank(e.Uri)) return;
            e.Cancel = true;
            onStatus("Blocked external site — virtual browser stays on ChatGPT, Gemini, and Claude.");
            audit("Blocked virtual browser navigation");
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            onStatus("Downloads are disabled in Dot’s virtual browser.");
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => onStatus("Virtual browser restarted cleanly. Click Home if needed.");

        if (isPopup) return;

        core.SourceChanged += (_, _) =>
        {
            string url = core.Source ?? "";
            CurrentUrl = url;
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
                ProviderBrowserPolicy.ProviderForHost(uri.IdnHost) == CurrentProvider &&
                ProviderBrowserPolicy.IsAllowedNavigation(url))
                lastUrls[CurrentProvider] = url;
            onUrlChanged(url);
        };
        core.NavigationCompleted += (_, e) =>
        {
            onUrlChanged(core.Source ?? "");
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                onStatus("Could not reach provider (" + e.WebErrorStatus + "). Check connection or switch to API mode.");
        };
        core.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            e.Handled = true;
            try
            {
                if (!ProviderBrowserPolicy.IsAllowedInitialOrBlank(e.Uri))
                {
                    onStatus("Blocked external popup — only ChatGPT, Gemini, Claude, and SSO sign-in are allowed.");
                    audit("Blocked external popup window");
                    return;
                }
                if (env == null) return;
                ClosePopups();
                var popupHost = new WebView2CompositionControl();
                var owner = Window.GetWindow(host);
                var win = new Window
                {
                    Width = 480,
                    Height = 640,
                    Owner = owner,
                    WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                    Title = "Sign in · Dot Virtual Browser",
                    ShowInTaskbar = false,
                    Topmost = true,
                    Background = Brushes.White,
                    Content = popupHost
                };
                win.SourceInitialized += (_, _) => WindowPrivacy.Protect(win);
                win.Closed += (_, _) =>
                {
                    if (authPopup == win) authPopup = null;
                    popupHost.Dispose();
                };
                authPopup = win;
                win.Show();
                await popupHost.EnsureCoreWebView2Async(env);
                ConfigureCore(popupHost.CoreWebView2, isPopup: true);
                popupHost.CoreWebView2.WindowCloseRequested += (_, _) => win.Close();
                e.NewWindow = popupHost.CoreWebView2;
            }
            catch (Exception)
            {
                ClosePopups();
                onStatus("Could not open sign-in popup.");
            }
            finally { deferral.Complete(); }
        };
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        ClosePopups();
        control?.Dispose();
        control = null;
        initGate.Dispose();
    }
}
