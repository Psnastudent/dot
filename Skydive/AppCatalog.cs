using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Dot.Skydive;

internal sealed record AppEntry(string Name, string LaunchTarget, bool IsAppsFolder);
internal sealed record AppWindow(
    nint Handle,
    string ProcessName,
    string Title,
    uint ProcessId = 0,
    string TabId = "",
    string HostedProcessName = "",
    string TabTitle = "");
internal sealed record WindowTabInfo(string Name, string RuntimeId, bool IsSelected, bool IsOffscreen);
internal sealed class AppNotFoundException(string name)
    : InvalidOperationException($"Could not find an installed app named {name}.") { }
internal sealed class WindowNotFoundException(string target)
    : InvalidOperationException($"No open {target} window was found.") { }
internal sealed class TabNotFoundException(string target)
    : InvalidOperationException($"No open tab matching “{target}” was found.") { }

/// <summary>Discovers installed Windows apps, Start shortcuts, and validates safe web URLs.</summary>
internal static class AppCatalog
{
    private static IReadOnlyList<AppEntry>? cached;
    private static readonly object CacheGate = new();

    internal static IReadOnlyList<AppEntry> DiscoverApps()
    {
        lock (CacheGate)
        {
            if (cached != null) return cached;
            var entries = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string name, string target, bool appsFolder = false)
            {
                string clean = name.Trim();
                if (clean.Length == 0 || string.IsNullOrWhiteSpace(target) || !seen.Add(clean)) return;
                entries.Add(new AppEntry(clean, target, appsFolder));
            }

            foreach (var known in Requests.AppNames)
            {
                string targetPath = Requests.AppPath(known);
                if (targetPath.StartsWith("ms-", StringComparison.OrdinalIgnoreCase) || File.Exists(targetPath))
                    Add(known, targetPath);
            }

            // Add installed user-local tools that Dot's allowlist didn't include.
            string localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            string antigravity = Path.Combine(localPrograms, "antigravity", "Antigravity.exe");
            if (File.Exists(antigravity)) Add("Antigravity", antigravity);
            string antigravityIde = Path.Combine(localPrograms, "Antigravity IDE", "Antigravity IDE.exe");
            if (File.Exists(antigravityIde)) Add("Antigravity IDE", antigravityIde);

            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType != null)
                {
                    object? shell = Activator.CreateInstance(shellType);
                    object? folder = shellType.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell, ["shell:AppsFolder"]);
                    if (folder != null)
                    {
                        object? items = folder.GetType().InvokeMember("Items", BindingFlags.InvokeMethod, null, folder, null);
                        if (items is System.Collections.IEnumerable enumerable)
                        {
                            foreach (var item in enumerable)
                            {
                                string? name = item.GetType().InvokeMember("Name", BindingFlags.GetProperty, null, item, null) as string;
                                string? path = item.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, item, null) as string;
                                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path) && !IsDocumentationShortcut(name, path))
                                    Add(name, @"shell:AppsFolder\" + path, true);
                            }
                        }
                    }
                }
            }
            catch { /* AppsFolder COM enumeration is optional */ }

            foreach (var folder in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                         Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
                     })
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (!name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) &&
                            !IsDocumentationShortcut(name, file))
                            Add(name, file);
                    }
                }
                catch { /* skip inaccessible folders */ }
            }

            cached = entries;
            return cached;
        }
    }

    internal static string NormalizeAppAlias(string name)
    {
        string clean = (name ?? "").Trim().TrimEnd('.', '!', '?', ',', ';', ':').Trim();
        clean = System.Text.RegularExpressions.Regex.Replace(clean,
            @"^(?:(?:up|the|my|your|our|a|an|some|oru|indha|andha)\s+|(?:this|that)\s+(?!pc\b))+", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        clean = System.Text.RegularExpressions.Regex.Replace(clean,
            @"\s+(?:app|application|program|software|window|ah|la|ku)$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();
        return clean.ToLowerInvariant() switch
        {
            "google chrome" or "chrome browser" or "browser" or "chrome" => "Chrome",
            "edge" or "ms edge" or "microsoft edge" => "Microsoft Edge",
            "vscode" or "vs code" or "visual studio code" => "VS Code",
            "anti gravity" or "antigravity" or "anti-gravity" => "Antigravity",
            "chat gpt" or "chatgpt" or "chat-gpt" or "chat g p t" or "openai" => "ChatGPT",
            "claude" or "claud" => "Claude",
            "whats app" or "whatsapp" or "what's app" or "whatsap" => "WhatsApp",
            "spotify" or "sportify" or "spot ify" or "spotifi" => "Spotify",
            "calc" or "calculator" => "Calculator",
            "paint" or "ms paint" or "microsoft paint" or "mspaint" => "Paint",
            "notepad" => "Notepad",
            "explorer" or "files" or "file explorer" or "this pc" => "File Explorer",
            _ => clean
        };
    }

    internal static AppEntry? MatchEntry(string query, IReadOnlyList<AppEntry> entries)
    {
        string aliased = NormalizeAppAlias(query);
        if (aliased.Length == 0) return null;

        AppEntry? Unique(Func<AppEntry, bool> matches)
        {
            var found = entries.Where(matches).Take(4).ToArray();
            return found.Length switch
            {
                0 => null,
                1 => found[0],
                _ => throw new InvalidOperationException($"Several apps match “{aliased}” ({string.Join(", ", found.Take(3).Select(x => x.Name))}). Say the full app name.")
            };
        }

        string folded = UiInspector.CollapseDoubles(aliased.ToLowerInvariant());
        return Unique(e => e.Name.Equals(aliased, StringComparison.OrdinalIgnoreCase))
            ?? Unique(e => e.Name.Contains(aliased, StringComparison.OrdinalIgnoreCase))
            ?? Unique(e => e.Name.Length >= 4 && aliased.StartsWith(e.Name + " ", StringComparison.OrdinalIgnoreCase)
                && !HasCompoundTrailingClause(aliased[e.Name.Length..]))
            ?? Unique(e => UiInspector.CollapseDoubles(e.Name.ToLowerInvariant()) == folded)
            ?? Unique(e => aliased.Length >= 4 && SkydivePhonetics.ScoreNameMatch(e.Name, aliased) >= 85);
    }

    internal static bool IsDocumentationShortcut(string name, string path)
    {
        if (name.Contains("Release Notes", StringComparison.OrdinalIgnoreCase)) return true;
        string lowerPath = path.ToLowerInvariant();
        return lowerPath.EndsWith(".html", StringComparison.Ordinal) ||
               lowerPath.EndsWith(".htm", StringComparison.Ordinal) ||
               lowerPath.EndsWith(".txt", StringComparison.Ordinal);
    }

    private static bool HasCompoundTrailingClause(string tail)
    {
        string trimmed = tail.TrimStart();
        return trimmed.StartsWith("and ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("then ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(",", StringComparison.Ordinal);
    }

    internal static string? ResolveWebUrl(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string text = input.Trim();
        if (text.Contains(' ') || text.Any(char.IsControl)) return null;

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (text.Contains(':') || !text.Contains('.')) return null;
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return uri.AbsoluteUri;
    }

    internal static string Launch(string query)
    {
        string q = NormalizeAppAlias(query);
        if (string.IsNullOrEmpty(q)) throw new InvalidOperationException("Say which app or website to open.");

        if (Requests.KnownTarget(q) is string known)
        {
            string reqPath = Requests.AppPath(known);
            if (known.Equals("Settings", StringComparison.OrdinalIgnoreCase) || File.Exists(reqPath))
                return Requests.Launch(known);
        }

        var match = MatchEntry(q, DiscoverApps());
        if (match != null)
        {
            if (match.IsAppsFolder)
                Process.Start(new ProcessStartInfo("explorer.exe", match.LaunchTarget) { UseShellExecute = true })?.Dispose();
            else
                Process.Start(new ProcessStartInfo(match.LaunchTarget) { UseShellExecute = true })?.Dispose();
            return $"Opened {match.Name}.";
        }

        if (q.Equals("whatsapp", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo("https://web.whatsapp.com") { UseShellExecute = true })?.Dispose();
            return "Opened WhatsApp Web.";
        }

        if (q.Equals("spotify", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true })?.Dispose();
            return "Opened Spotify.";
        }

        if (ResolveWebUrl(q) is string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return $"Opened {url}.";
        }

        throw new AppNotFoundException(q);
    }

    private static int ScoreWindow(AppWindow window, string target, string? processAlias, bool closing)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (window.ProcessName.Equals(target, comparison) ||
            (!string.IsNullOrEmpty(window.HostedProcessName) && window.HostedProcessName.Equals(target, comparison)))
            return 5;
        if (!string.IsNullOrEmpty(processAlias) &&
            (window.ProcessName.Equals(processAlias, comparison) ||
             (!string.IsNullOrEmpty(window.HostedProcessName) && window.HostedProcessName.Equals(processAlias, comparison))))
            return 4;
        // A web page title or partial process match must never authorize closing an app.
        if (closing) return 0;
        if (window.ProcessName.Contains(target, comparison) ||
            (!string.IsNullOrEmpty(window.HostedProcessName) && window.HostedProcessName.Contains(target, comparison)))
            return 3;
        if (window.Title.Equals(target, comparison)) return 2;
        return window.Title.Contains(target, comparison) ? 1 : 0;
    }

    private static string? ProcessAliasFor(string target) => target.ToLowerInvariant() switch
    {
        "microsoft edge" or "edge" => "msedge",
        "vs code" or "vscode" => "Code",
        "file explorer" => "explorer",
        "calculator" => "CalculatorApp",
        "settings" or "windows settings" => "SystemSettings",
        "task manager" => "Taskmgr",
        "word" or "microsoft word" => "WINWORD",
        "excel" or "microsoft excel" => "EXCEL",
        "powerpoint" or "microsoft powerpoint" => "POWERPNT",
        "paint" or "ms paint" => "mspaint",
        "character map" => "charmap",
        "magnifier" => "Magnify",
        "spotify" => "Spotify",
        "whatsapp" => "WhatsApp",
        _ => null
    };

    internal static IReadOnlyList<AppWindow> FindMatchingWindows(string query)
    {
        string target = NormalizeAppAlias(query);
        if (target.Length == 0) return [];
        string? processAlias = ProcessAliasFor(target);
        nint foreground = GetForegroundWindow();
        return VisibleWindows(foreground)
            .Select(w => (Window: w, Score: ScoreWindow(w, target, processAlias, closing: false)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Window.Handle == foreground)
            .Select(x => x.Window)
            .ToArray();
    }

    internal static nint MatchWindow(string query, IReadOnlyList<AppWindow> windows, nint foreground, bool closing = false)
    {
        string target = NormalizeAppAlias(query);
        if (target.Length == 0) return 0;
        string? processAlias = ProcessAliasFor(target);

        var best = windows.GroupBy(w => ScoreWindow(w, target, processAlias, closing)).OrderByDescending(group => group.Key).FirstOrDefault();
        if (best == null || best.Key == 0) return 0;
        if (best.Count() == 1) return best.First().Handle;
        if (!closing && best.Key >= 4 && best.Any(window => window.Handle == foreground)) return foreground;
        if (closing) throw new InvalidOperationException($"Several windows match “{target}”. Close the intended window manually.");
        throw new InvalidOperationException($"Several windows match “{target}”. Use the full window title or select one manually.");
    }

    // MainWindowHandle can omit the active profile picker when Chrome owns several windows.
    private static IReadOnlyList<AppWindow> VisibleWindows(nint foreground = 0)
    {
        var raw = new List<(nint Handle, uint Pid, string ProcName, string ClassName, string Title, bool Iconic)>();
        var cloakedCore = new List<(string Title, string ProcName)>();
        var className = new System.Text.StringBuilder(128);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || (hwnd != foreground && GetWindow(hwnd, 4 /* GW_OWNER */) != 0)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;
            if (GetClassNameW(hwnd, className, className.Capacity) == 0) return true;
            string cls = className.ToString();
            if (InputDriver.IsShellDesktopClass(cls)) return true;
            string title = UiInspector.ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;
            bool cloaked = DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloakedState, 4) == 0 && cloakedState != 0;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                if (cloaked)
                {
                    if (cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
                        cloakedCore.Add((title, proc.ProcessName));
                    return true;
                }
                raw.Add((hwnd, pid, proc.ProcessName, cls, title, IsIconic(hwnd)));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* The window closed or its process is inaccessible. */ }
            return true;
        }, 0);

        var windows = new List<AppWindow>(raw.Count);
        foreach (var item in raw)
        {
            string hosted = "";
            if (item.ProcName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
                item.ClassName.Equals("ApplicationFrameWindow", StringComparison.Ordinal))
            {
                hosted = ReadHostedCoreProcess(item.Handle, item.Pid);
                if (hosted.Length == 0 && item.Iconic)
                {
                    var candidates = cloakedCore
                        .Where(c => c.Title.Equals(item.Title, StringComparison.OrdinalIgnoreCase))
                        .Select(c => c.ProcName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    if (candidates.Length == 1) hosted = candidates[0];
                }
            }
            windows.Add(new AppWindow(item.Handle, item.ProcName, item.Title, item.Pid, HostedProcessName: hosted));
        }
        return windows;
    }

    private static string ReadHostedCoreProcess(nint frameHwnd, uint framePid)
    {
        string firstOther = "";
        string coreProc = "";
        var cls = new System.Text.StringBuilder(128);
        EnumChildWindows(frameHwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint cpid);
            if (cpid == 0 || cpid == framePid) return true;
            try
            {
                using var proc = Process.GetProcessById((int)cpid);
                if (proc.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return true;
                if (firstOther.Length == 0) firstOther = proc.ProcessName;
                if (GetClassNameW(child, cls, cls.Capacity) > 0 &&
                    cls.ToString().Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
                {
                    coreProc = proc.ProcessName;
                    return false;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* Child exited mid-enumeration. */ }
            return true;
        }, 0);
        return coreProc.Length > 0 ? coreProc : firstOther;
    }

    internal static bool IsForegroundApp(nint hwnd, string query)
    {
        if (hwnd == 0 || GetForegroundWindow() != hwnd) return false;
        var current = VisibleWindows(hwnd).Where(w => w.Handle == hwnd).ToArray();
        return MatchWindow(query, current, 0, closing: true) == hwnd && GetForegroundWindow() == hwnd;
    }

    internal static bool FocusWindowHandle(nint hwnd)
    {
        if (hwnd == 0) return false;
        InputDriver.EnsureSafeTarget(hwnd);
        if (!InputDriver.FocusWindow(hwnd) || GetForegroundWindow() != hwnd) return false;
        InputDriver.SetLastExternal(hwnd);
        return true;
    }

    internal static bool FocusAppWindow(string query)
    {
        nint foreground = GetForegroundWindow();
        nint hwnd = MatchWindow(query, VisibleWindows(foreground), foreground);
        return FocusWindowHandle(hwnd);
    }

    internal static AppWindow ResolveClose(SkydiveAction action)
    {
        nint foreground = InputDriver.ResolveTargetWindow();
        var windows = VisibleWindows(foreground);
        return ResolveCloseFromWindows(
            action,
            windows,
            InputDriver.ResolveExternalTargetOrThrow,
            () => foreground,
            InputDriver.EnsureSafeTarget,
            ReadWindowTabs);
    }

    internal static AppWindow ResolveCloseFromWindows(
        SkydiveAction action,
        IReadOnlyList<AppWindow> windows,
        Func<nint> getActiveExternal,
        Func<nint> tryGetActiveExternal,
        Action<nint> ensureSafe,
        Func<nint, IReadOnlyList<WindowTabInfo>> readTabs)
    {
        if (action.Intent == SkydiveIntent.CloseApp &&
            SkydiveParser.TryExtractTabClose(action.Target, out string redirectedTab, out string redirectedApp))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_tab",
                Text: redirectedTab, Provider: redirectedApp);
        }

        if (action.Intent == SkydiveIntent.CloseApp)
        {
            string target = NormalizeAppAlias(action.Target);
            if (string.IsNullOrWhiteSpace(target))
                throw new InvalidOperationException("Say which app or window to close.");
            nint hwnd = MatchWindow(target, windows, 0, closing: true);
            if (hwnd == 0)
                throw new WindowNotFoundException(target);
            var found = FindSingleByHandle(windows, hwnd, $"No open {target} window was found.");
            ensureSafe(found.Handle);
            return found;
        }

        if (action.Intent == SkydiveIntent.KeyAction && action.Target == "close_tab")
            return ResolveCloseTab(action, windows, getActiveExternal, tryGetActiveExternal, ensureSafe, readTabs);

        nint activeHwnd = getActiveExternal();
        var active = FindSingleByHandle(windows, activeHwnd, "No open active window was found to close.");
        ensureSafe(active.Handle);
        return active;
    }

    private static AppWindow FindSingleByHandle(IReadOnlyList<AppWindow> windows, nint hwnd, string missingMessage)
    {
        var matches = windows.Where(w => w.Handle == hwnd).ToArray();
        return matches.Length switch
        {
            0 => throw new InvalidOperationException(missingMessage),
            1 => matches[0],
            _ => throw new InvalidOperationException("I couldn't identify a single window to close.")
        };
    }

    private static AppWindow ResolveCloseTab(
        SkydiveAction action,
        IReadOnlyList<AppWindow> windows,
        Func<nint> getActiveExternal,
        Func<nint> tryGetActiveExternal,
        Action<nint> ensureSafe,
        Func<nint, IReadOnlyList<WindowTabInfo>> readTabs)
    {
        string tabQuery = (action.Text ?? "").Trim();
        string appFilter = (action.Provider ?? "").Trim();

        // Generic "close tab" / "close this tab": strictly requires the focused/last external window and its active tab.
        if (tabQuery.Length == 0 && appFilter.Length == 0)
        {
            nint hwnd = getActiveExternal();
            var found = FindSingleByHandle(windows, hwnd, "No open window was found for the active tab.");
            ensureSafe(found.Handle);
            var tabs = readTabs(found.Handle);
            var selected = tabs.Where(t => t.IsSelected && !t.IsOffscreen).ToArray();
            if (selected.Length != 1 || string.IsNullOrWhiteSpace(selected[0].RuntimeId) ||
                string.IsNullOrWhiteSpace(selected[0].Name) ||
                !found.Title.Contains(selected[0].Name, StringComparison.Ordinal))
                throw new InvalidOperationException("I can't verify which tab is selected. Close it directly.");
            return found with { TabId = selected[0].RuntimeId, TabTitle = selected[0].Name };
        }

        // Named or app-scoped tab: inspect safe tabbed windows (active external window first), never close background tabs or guess.
        nint activeHwnd = tryGetActiveExternal();
        var candidates = windows
            .Where(w => appFilter.Length > 0
                ? WindowMatchesAppFilter(w, appFilter)
                : (w.Handle == activeHwnd || IsLikelyTabbedWindow(w)))
            .OrderByDescending(w => w.Handle == activeHwnd)
            .ToArray();

        if (appFilter.Length > 0 && candidates.Length == 0)
            throw new WindowNotFoundException(appFilter);

        var activeMatches = new List<(AppWindow Window, WindowTabInfo Tab)>();
        var allMatches = new List<(AppWindow Window, WindowTabInfo Tab)>();
        var inactiveMatches = new List<(AppWindow Window, WindowTabInfo Tab)>();
        Exception? safetyBlock = null;

        foreach (var w in candidates)
        {
            try
            {
                ensureSafe(w.Handle);
            }
            catch (InvalidOperationException ex)
            {
                if (w.Handle == activeHwnd || appFilter.Length > 0 ||
                    (tabQuery.Length > 0 && MatchesTabQuery(w.Title, tabQuery)))
                    safetyBlock ??= ex;
                continue;
            }

            var tabs = readTabs(w.Handle);
            var selected = tabs.Where(t => t.IsSelected && !t.IsOffscreen).ToArray();
            WindowTabInfo? verifiedSelected = selected.Length == 1 &&
                !string.IsNullOrWhiteSpace(selected[0].RuntimeId) &&
                !string.IsNullOrWhiteSpace(selected[0].Name) &&
                w.Title.Contains(selected[0].Name, StringComparison.Ordinal)
                ? selected[0]
                : null;

            if (tabQuery.Length == 0)
            {
                if (verifiedSelected != null)
                {
                    activeMatches.Add((w, verifiedSelected));
                    allMatches.Add((w, verifiedSelected));
                }
                continue;
            }

            foreach (var tab in tabs)
            {
                if (!MatchesTabQuery(tab.Name, tabQuery)) continue;
                allMatches.Add((w, tab));
                if (verifiedSelected != null &&
                    tab.RuntimeId == verifiedSelected.RuntimeId &&
                    string.Equals(tab.Name, verifiedSelected.Name, StringComparison.Ordinal))
                {
                    activeMatches.Add((w, tab));
                }
                else
                {
                    inactiveMatches.Add((w, tab));
                }
            }
        }

        if (tabQuery.Length == 0)
        {
            if (activeMatches.Count > 1)
                throw new InvalidOperationException($"Several windows match “{appFilter}”. Focus the tab you want and say “close this tab”.");
            if (activeMatches.Count == 1)
                return activeMatches[0].Window with { TabId = activeMatches[0].Tab.RuntimeId, TabTitle = activeMatches[0].Tab.Name };
            if (safetyBlock != null) throw safetyBlock;
            throw new InvalidOperationException("I can't verify which tab is selected. Close it directly.");
        }

        if (allMatches.Count > 1 || activeMatches.Count > 1)
            throw new InvalidOperationException($"Several tabs match “{tabQuery}”. Focus the exact tab you want to close and say “close this tab”.");

        if (activeMatches.Count == 1 && allMatches.Count == 1)
            return activeMatches[0].Window with { TabId = activeMatches[0].Tab.RuntimeId, TabTitle = activeMatches[0].Tab.Name };

        if (inactiveMatches.Count == 1)
            throw new InvalidOperationException($"The “{inactiveMatches[0].Tab.Name}” tab is open in the background, not active. Switch to that tab first, then say “close this tab”.");

        if (safetyBlock != null) throw safetyBlock;
        throw new TabNotFoundException(tabQuery);
    }

    private static bool WindowMatchesAppFilter(AppWindow w, string appFilter)
    {
        string target = NormalizeAppAlias(appFilter);
        string? alias = ProcessAliasFor(target);
        return ScoreWindow(w, target, alias, closing: true) > 0;
    }

    private static bool IsLikelyTabbedWindow(AppWindow w)
    {
        string proc = !string.IsNullOrWhiteSpace(w.HostedProcessName) ? w.HostedProcessName : w.ProcessName;
        return proc.ToLowerInvariant() is
            "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or "arc" or
            "notepad" or "windowsterminal" or "explorer" or "code";
    }

    internal static bool MatchesTabQuery(string? tabName, string query)
    {
        if (string.IsNullOrWhiteSpace(tabName) || string.IsNullOrWhiteSpace(query)) return false;
        string cleanQuery = query.Trim();
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(
                tabName,
                $@"(?<!\p{{L}}){System.Text.RegularExpressions.Regex.Escape(cleanQuery)}(?!\p{{L}})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            return tabName.Contains(cleanQuery, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static string FormatCloseLabel(AppWindow window, string displayDescription = "")
    {
        string app = !string.IsNullOrWhiteSpace(window.HostedProcessName)
            ? window.HostedProcessName
            : window.ProcessName;
        string baseLabel = string.IsNullOrWhiteSpace(window.TabTitle)
            ? $"{app} · {window.Title}"
            : $"{app} · {window.Title} · Tab: {window.TabTitle}";
        return string.IsNullOrWhiteSpace(displayDescription)
            ? baseLabel
            : $"{baseLabel} · {displayDescription}";
    }

    private static IReadOnlyList<WindowTabInfo> ReadWindowTabs(nint hwnd)
    {
        try
        {
            var found = AutomationElement.FromHandle(hwnd).FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            var list = new List<WindowTabInfo>(found.Count);
            foreach (AutomationElement el in found)
            {
                try
                {
                    var id = el.GetRuntimeId();
                    string rid = id is { Length: > 0 } ? string.Join(".", id) : "";
                    string name = el.Current.Name ?? "";
                    bool offscreen = el.Current.IsOffscreen;
                    bool selected = Equals(el.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty), true);
                    list.Add(new WindowTabInfo(name, rid, selected, offscreen));
                }
                catch (ElementNotAvailableException) { }
            }
            return list;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static string CloseAppWindow(AppWindow approved, Action recheck)
    {
        var hwnd = approved.Handle;
        recheck();
        if (!PostMessageW(hwnd, 0x0010 /* WM_CLOSE */, 0, 0))
            throw new InvalidOperationException("Windows could not request closing that window.");
        InputDriver.ClearLastExternalIf(hwnd);
        string app = !string.IsNullOrWhiteSpace(approved.HostedProcessName) ? approved.HostedProcessName : approved.ProcessName;
        return $"Asked {app} to close.";
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int capacity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
