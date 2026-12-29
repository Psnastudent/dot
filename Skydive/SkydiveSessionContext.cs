using System;
using System.Collections.Generic;
using System.Linq;

namespace Dot.Skydive;

internal sealed record SessionSnapshot(
    string ActiveApplication,
    string ActiveBrowser,
    ChromeProfileInfo? SelectedChromeProfile,
    nint SelectedChromeWindow,
    string PreviousCommand,
    string CurrentTask,
    IReadOnlyList<string> PreviousChoices,
    string PendingClarificationSummary,
    string LastSearchQuery,
    string LastSearchEngine,
    string LastSearchProvider,
    string LastOpenedUrl,
    IReadOnlyList<ScreenTarget> LastScreenTargets);

/// <summary>
/// Thread-safe lightweight session memory for Skydive multi-turn desktop and browser workflows.
/// Stores active app/browser, verified Chrome profile binding, last search, clarified choices,
/// and current numbered screen targets in memory only (never persisted or sent off-device).
/// </summary>
internal sealed class SkydiveSessionContext
{
    private readonly object gate = new();

    private string activeApplication = "";
    private string activeBrowser = "";
    private ChromeProfileInfo? selectedChromeProfile;
    private nint selectedChromeWindow;
    private string previousCommand = "";
    private string currentTask = "";
    private IReadOnlyList<string> previousChoices = [];
    private string pendingClarificationSummary = "";
    private string lastSearchQuery = "";
    private string lastSearchEngine = "";
    private string lastSearchProvider = "";
    private string lastOpenedUrl = "";
    private IReadOnlyList<ScreenTarget> lastScreenTargets = [];

    internal SessionSnapshot Snapshot()
    {
        lock (gate)
        {
            return new SessionSnapshot(
                activeApplication,
                activeBrowser,
                selectedChromeProfile,
                selectedChromeWindow,
                previousCommand,
                currentTask,
                previousChoices,
                pendingClarificationSummary,
                lastSearchQuery,
                lastSearchEngine,
                lastSearchProvider,
                lastOpenedUrl,
                lastScreenTargets);
        }
    }

    internal ChromeProfileInfo? SelectedChromeProfile
    {
        get { lock (gate) return selectedChromeProfile; }
    }

    internal nint SelectedChromeWindow
    {
        get { lock (gate) return selectedChromeWindow; }
    }

    internal string ActiveBrowser
    {
        get { lock (gate) return activeBrowser; }
    }

    internal string ActiveApplication
    {
        get { lock (gate) return activeApplication; }
    }

    internal IReadOnlyList<ScreenTarget> LastScreenTargets
    {
        get { lock (gate) return lastScreenTargets; }
    }

    internal void RecordCommandStart(string utterance, string taskLabel)
    {
        lock (gate)
        {
            previousCommand = (utterance ?? "").Trim();
            currentTask = taskLabel;
        }
    }

    internal void UpdateTaskOutcome(string taskLabel)
    {
        lock (gate) currentTask = taskLabel;
    }

    internal void SetActiveApplication(string appName, string? browserName = null)
    {
        lock (gate)
        {
            if (!string.IsNullOrWhiteSpace(appName))
                activeApplication = appName.Trim();

            string browser = (browserName ?? "").Trim();
            if (browser.Length == 0 && IsKnownBrowser(appName))
                browser = NormalizeBrowserName(appName);

            if (browser.Length > 0)
            {
                // Clearing stale Chrome profile binding if user explicitly switched to Edge/another browser.
                if (!browser.Equals("Chrome", StringComparison.OrdinalIgnoreCase))
                {
                    selectedChromeProfile = null;
                    selectedChromeWindow = 0;
                }
                activeBrowser = browser;
            }
        }
    }

    internal void SetSelectedChromeProfile(ChromeProfileInfo? profile, nint hwnd = 0)
    {
        lock (gate)
        {
            selectedChromeProfile = profile;
            selectedChromeWindow = hwnd;
            if (profile != null)
            {
                activeApplication = "Chrome";
                activeBrowser = "Chrome";
            }
        }
    }

    internal void SetSearchState(string query, string engine, string provider, string url)
    {
        lock (gate)
        {
            lastSearchQuery = query;
            lastSearchEngine = engine;
            lastSearchProvider = provider;
            lastOpenedUrl = url;
            if (IsKnownBrowser(provider))
            {
                activeBrowser = NormalizeBrowserName(provider);
                activeApplication = activeBrowser;
            }
        }
    }

    internal void SetOpenedUrl(string url, string provider)
    {
        lock (gate)
        {
            lastOpenedUrl = url;
            if (IsKnownBrowser(provider))
            {
                activeBrowser = NormalizeBrowserName(provider);
                activeApplication = activeBrowser;
            }
        }
    }

    internal void SetClarificationState(IReadOnlyList<string> choices, string summary)
    {
        lock (gate)
        {
            previousChoices = choices.ToArray();
            pendingClarificationSummary = summary;
        }
    }

    internal void ClearClarificationState()
    {
        lock (gate)
        {
            previousChoices = [];
            pendingClarificationSummary = "";
        }
    }

    internal void SetScreenTargets(IReadOnlyList<ScreenTarget> targets)
    {
        lock (gate)
        {
            lastScreenTargets = targets.ToArray();
        }
    }

    internal string ResolveImpliedBrowser(string? explicitProvider)
    {
        string explicitClean = (explicitProvider ?? "").Trim();
        if (explicitClean.Length > 0) return explicitClean;

        lock (gate)
        {
            if (selectedChromeProfile != null) return "Chrome";
            if (!string.IsNullOrWhiteSpace(activeBrowser)) return activeBrowser;
        }
        return "";
    }

    internal void Clear()
    {
        lock (gate)
        {
            activeApplication = "";
            activeBrowser = "";
            selectedChromeProfile = null;
            selectedChromeWindow = 0;
            previousCommand = "";
            currentTask = "";
            previousChoices = [];
            pendingClarificationSummary = "";
            lastSearchQuery = "";
            lastSearchEngine = "";
            lastSearchProvider = "";
            lastOpenedUrl = "";
            lastScreenTargets = [];
        }
    }

    internal static bool IsKnownBrowser(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.Trim().ToLowerInvariant() is "chrome" or "google chrome" or "microsoft edge" or "edge" or "firefox" or "brave";

    internal static string NormalizeBrowserName(string name) => name.Trim().ToLowerInvariant() switch
    {
        "chrome" or "google chrome" => "Chrome",
        "edge" or "microsoft edge" or "ms edge" => "Microsoft Edge",
        "firefox" => "Firefox",
        "brave" => "Brave",
        _ => name.Trim()
    };
}
