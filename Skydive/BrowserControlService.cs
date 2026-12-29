using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Dot.Capture;

namespace Dot.Skydive;

/// <summary>
/// Intelligent browser navigation, encoded search URL builder, profile-bound launching,
/// tab/history control, find-on-page, and search-result target discovery.
/// </summary>
internal static class BrowserControlService
{
    private static readonly Regex UrlLikeHostRegex = new(
        @"^(?:https?://)?(?:www\.)?[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z]{2,})+(?:[/:?#][^\s]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool LooksLikeUrl(string? candidate)
    {
        string clean = (candidate ?? "").Trim();
        return clean.Length > 0 && !clean.Contains(' ') && UrlLikeHostRegex.IsMatch(clean);
    }

    internal static string BuildSearchUrl(string query, string engineOrSite)
    {
        string cleanQuery = (query ?? "").Trim();
        string encoded = Uri.EscapeDataString(cleanQuery);
        string site = (engineOrSite ?? "").Trim().ToLowerInvariant();

        return site switch
        {
            "" or "google" or "web" or "internet" => $"https://www.google.com/search?q={encoded}",
            "bing" => $"https://www.bing.com/search?q={encoded}",
            "duckduckgo" or "ddg" => $"https://duckduckgo.com/?q={encoded}",
            "youtube" => $"https://www.youtube.com/results?search_query={encoded}",
            "github" => $"https://github.com/search?q={encoded}",
            "wikipedia" or "wiki" => $"https://en.wikipedia.org/w/index.php?search={encoded}",
            "amazon" => $"https://www.amazon.in/s?k={encoded}",
            "reddit" => $"https://www.reddit.com/search/?q={encoded}",
            "stackoverflow" or "stack overflow" => $"https://stackoverflow.com/search?q={encoded}",
            "bookmyshow" => $"https://www.google.com/search?q={Uri.EscapeDataString("site:bookmyshow.com " + cleanQuery)}",
            "flipkart" => $"https://www.flipkart.com/search?q={encoded}",
            _ when site.Contains('.') => $"https://www.google.com/search?q={Uri.EscapeDataString($"site:{site} {cleanQuery}")}",
            _ => $"https://www.google.com/search?q={Uri.EscapeDataString($"{engineOrSite} {cleanQuery}".Trim())}"
        };
    }

    internal static string? ResolveKnownWebsiteUrl(string? nameOrUrl)
    {
        string clean = (nameOrUrl ?? "").Trim();
        if (clean.Length == 0) return null;
        if (AppCatalog.ResolveWebUrl(clean) is { } direct) return direct;

        return clean.ToLowerInvariant() switch
        {
            "google" => "https://www.google.com/",
            "youtube" => "https://www.youtube.com/",
            "github" => "https://github.com/",
            "gmail" => "https://mail.google.com/",
            "google calendar" or "calendar" => "https://calendar.google.com/",
            "google drive" or "drive" => "https://drive.google.com/",
            "chatgpt" => "https://chatgpt.com/",
            "claude" => "https://claude.ai/",
            "gemini" => "https://gemini.google.com/",
            "bookmyshow" or "bookmy show" => "https://in.bookmyshow.com/",
            "wikipedia" => "https://www.wikipedia.org/",
            "amazon" => "https://www.amazon.in/",
            "flipkart" => "https://www.flipkart.com/",
            "whatsapp" or "whatsapp web" => "https://web.whatsapp.com/",
            _ => null
        };
    }

    internal static string OpenUrl(
        string url,
        string provider,
        SkydiveSessionContext session,
        Action? onLaunchedChromeWindowCheck = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new InvalidOperationException("Blocked unsafe URL scheme.");

        string effectiveProvider = session.ResolveImpliedBrowser(provider);
        var selectedProfile = session.SelectedChromeProfile;
        bool useChrome = effectiveProvider.Equals("Chrome", StringComparison.OrdinalIgnoreCase) ||
            (string.IsNullOrWhiteSpace(effectiveProvider) && selectedProfile != null);

        if (useChrome && !string.IsNullOrWhiteSpace(DesktopApps.ChromePath) && File.Exists(DesktopApps.ChromePath))
        {
            var psi = new ProcessStartInfo(DesktopApps.ChromePath) { UseShellExecute = false };
            if (selectedProfile != null)
                psi.ArgumentList.Add("--profile-directory=" + selectedProfile.DirectoryName);
            psi.ArgumentList.Add(uri.AbsoluteUri);
            Process.Start(psi)?.Dispose();
            session.SetOpenedUrl(uri.AbsoluteUri, "Chrome");
            onLaunchedChromeWindowCheck?.Invoke();
            return selectedProfile != null
                ? $"Opened in Chrome ({selectedProfile.DisplayName})."
                : "Opened in Chrome.";
        }

        if (effectiveProvider.Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase))
        {
            string edge = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft", "Edge", "Application", "msedge.exe");
            if (File.Exists(edge))
            {
                var psi = new ProcessStartInfo(edge) { UseShellExecute = false };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                Process.Start(psi)?.Dispose();
                session.SetOpenedUrl(uri.AbsoluteUri, "Microsoft Edge");
                return "Opened in Microsoft Edge.";
            }
        }

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        session.SetOpenedUrl(uri.AbsoluteUri, effectiveProvider);
        return string.IsNullOrWhiteSpace(effectiveProvider) ? $"Opened {uri.Host}." : $"Opened in {effectiveProvider}.";
    }

    internal static nint ResolveActiveBrowserWindow(SkydiveSessionContext session)
    {
        nint fg = InputDriver.ResolveTargetWindow();
        if (fg != 0 && IsBrowserWindow(fg)) return fg;

        var snap = session.Snapshot();
        if (snap.SelectedChromeWindow != 0 && AppCatalog.FindMatchingWindows("Chrome").Any(w => w.Handle == snap.SelectedChromeWindow))
            return snap.SelectedChromeWindow;

        string preferred = !string.IsNullOrWhiteSpace(snap.ActiveBrowser) ? snap.ActiveBrowser : "Chrome";
        var wins = AppCatalog.FindMatchingWindows(preferred);
        if (wins.Count == 1) return wins[0].Handle;
        if (wins.Count > 1 && snap.SelectedChromeProfile is { } prof)
        {
            var matched = wins.Where(w => w.Title.Contains(prof.DisplayName, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matched.Length == 1) return matched[0].Handle;
        }
        return wins.Count > 0 ? wins[0].Handle : fg;
    }

    internal static bool IsBrowserWindow(nint hwnd)
    {
        var proc = AppCatalog.FindMatchingWindows("Chrome")
            .Concat(AppCatalog.FindMatchingWindows("Microsoft Edge"))
            .Concat(AppCatalog.FindMatchingWindows("Firefox"))
            .Concat(AppCatalog.FindMatchingWindows("Brave"));
        return proc.Any(w => w.Handle == hwnd);
    }

    internal static async Task<IReadOnlyList<ScreenTarget>> DiscoverPageResultsAsync(nint hwnd, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        InputDriver.EnsureSafeTarget(hwnd);
        var bounds = UiInspector.ReadWindowBounds(hwnd);

        var targets = await Task.Run(() => CrawlBrowserLinks(hwnd, bounds), ct).WaitAsync(TimeSpan.FromMilliseconds(1600), ct).ConfigureAwait(false);
        if (targets.Count == 0 && WakeBrowserWebViewOnce(hwnd))
        {
            await Task.Delay(120, ct).ConfigureAwait(false);
            targets = await Task.Run(() => CrawlBrowserLinks(hwnd, bounds), ct).WaitAsync(TimeSpan.FromMilliseconds(1600), ct).ConfigureAwait(false);
        }
        return targets;
    }

    private static IReadOnlyList<ScreenTarget> CrawlBrowserLinks(nint hwnd, Rectangle windowBounds)
    {
        var results = new List<ScreenTarget>(16);
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return results;

            // Only query hyperlinks inside an already-verified safe, non-private browser window.
            int toolbarCutoffY = windowBounds.Width > 0 ? windowBounds.Y + 110 : 0;
            var linkCond = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

            var found = root.FindAll(TreeScope.Descendants, linkCond);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var displays = new Dictionary<nint, TargetDisplay>();

            foreach (AutomationElement el in found)
            {
                try
                {
                    var info = el.Current;
                    if (info.IsOffscreen || !info.IsEnabled || info.IsPassword) continue;
                    string label = (info.Name ?? "").Trim();
                    if (label.Length is < 6 or > 160) continue;
                    if (ActionPolicy.IsDangerousControlLabel(label) || IsChromeFrameControl(label)) continue;

                    var rect = info.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 40 || rect.Height < 10) continue;
                    if (toolbarCutoffY > 0 && rect.Y < toolbarCutoffY) continue;

                    var r = new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                    string rid = string.Join(".", el.GetRuntimeId());
                    if (string.IsNullOrWhiteSpace(rid) || !seen.Add(label)) continue;

                    results.Add(new ScreenTarget(label, "Hyperlink", r, "UIA", rid)
                    {
                        Display = UiInspector.DisplayFor(r, displays)
                    });
                    if (results.Count >= 12) break;
                }
                catch { /* transient web DOM update */ }
            }
        }
        catch { /* inaccessible UIA subtree */ }
        return results;
    }

    private static bool WakeBrowserWebViewOnce(nint rootHwnd)
    {
        bool woke = false;
        const uint wmGetObject = 0x003D;
        const uint smtoAbortIfHung = 0x0002;
        const nint objIdClient = -4;
        SendMessageTimeoutW(rootHwnd, wmGetObject, 0, objIdClient, smtoAbortIfHung, 40, out _);
        EnumChildWindows(rootHwnd, (child, _) =>
        {
            var sb = new StringBuilder(128);
            if (GetClassNameW(child, sb, sb.Capacity) > 0 &&
                sb.ToString().Contains("RenderWidgetHost", StringComparison.OrdinalIgnoreCase))
            {
                SendMessageTimeoutW(child, wmGetObject, 0, objIdClient, smtoAbortIfHung, 45, out _);
                woke = true;
            }
            return true;
        }, 0);
        return woke;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    internal static bool TryExtractHref(nint hwnd, ScreenTarget target, out string url)
    {
        url = "";
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var center = new Point(target.Bounds.X + target.Bounds.Width / 2, target.Bounds.Y + target.Bounds.Height / 2);
            var el = AutomationElement.FromPoint(new System.Windows.Point(center.X, center.Y));
            for (int depth = 0; el != null && depth < 4; depth++)
            {
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
                {
                    string val = (vp.Current.Value ?? "").Trim();
                    if (Uri.TryCreate(val, UriKind.Absolute, out var u) &&
                        (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
                    {
                        url = u.AbsoluteUri;
                        return true;
                    }
                }
                el = TreeWalker.ControlViewWalker.GetParent(el);
            }
        }
        catch { }
        return false;
    }

    internal static string? TrySwitchNamedTab(nint hwnd, string tabQuery)
    {
        if (string.IsNullOrWhiteSpace(tabQuery)) return null;
        InputDriver.EnsureSafeTarget(hwnd);
        var root = AutomationElement.FromHandle(hwnd);
        if (root == null) return null;

        var tabs = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
        AutomationElement? matched = null;
        string matchedName = "";
        int matchCount = 0;

        foreach (AutomationElement tab in tabs)
        {
            try
            {
                string name = (tab.Current.Name ?? "").Trim();
                if (name.Length == 0 || tab.Current.IsOffscreen) continue;
                if (name.Equals(tabQuery, StringComparison.OrdinalIgnoreCase))
                {
                    matched = tab;
                    matchedName = name;
                    matchCount = 1;
                    break;
                }
                if (AppCatalog.MatchesTabQuery(name, tabQuery) ||
                    name.Contains(tabQuery, StringComparison.OrdinalIgnoreCase))
                {
                    matched = tab;
                    matchedName = name;
                    matchCount++;
                }
            }
            catch { }
        }

        if (matchCount == 0 || matched == null) return null;
        if (matchCount > 1)
            throw new InvalidOperationException($"Multiple tabs match “{tabQuery}”. Say a clearer tab name.");

        InputDriver.EnsureSafeTarget(hwnd);
        if (matched.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) && sp is SelectionItemPattern select)
        {
            select.Select();
            return $"Switched to tab “{matchedName}”.";
        }
        if (matched.TryGetCurrentPattern(InvokePattern.Pattern, out var ip) && ip is InvokePattern invoke)
        {
            invoke.Invoke();
            return $"Switched to tab “{matchedName}”.";
        }
        return null;
    }

    private static bool IsChromeFrameControl(string label) =>
        label.Equals("Skip to main content", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Accessibility help", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Accessibility feedback", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Google", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Sign in", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Search", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Clear", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("Filters", StringComparison.OrdinalIgnoreCase) ||
        label.Equals("New Tab", StringComparison.OrdinalIgnoreCase);
}
