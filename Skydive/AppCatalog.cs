using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Dot.Skydive;

internal sealed record AppEntry(string Name, string LaunchTarget, bool IsAppsFolder);
internal sealed record AppWindow(nint Handle, string ProcessName, string Title);
internal sealed class AppNotFoundException(string name)
    : InvalidOperationException($"Could not find an installed app named {name}.") { }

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
                Add(known, Requests.AppPath(known));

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
                                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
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
                        if (!name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase))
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
            "explorer" or "files" or "file explorer" or "this pc" => "File Explorer",
            _ => clean
        };
    }

    internal static AppEntry? MatchEntry(string query, IReadOnlyList<AppEntry> entries)
    {
        string aliased = NormalizeAppAlias(query);
        if (aliased.Length == 0) return null;

        AppEntry? Unique(Func<AppEntry, bool> matches) => entries.Where(matches).Take(2).ToArray() switch
        {
            [] => null,
            [var single] => single,
            _ => throw new InvalidOperationException($"Several apps match “{aliased}”. Say the full app name.")
        };

        string folded = UiInspector.CollapseDoubles(aliased.ToLowerInvariant());
        return Unique(e => e.Name.Equals(aliased, StringComparison.OrdinalIgnoreCase))
            ?? Unique(e => e.Name.Contains(aliased, StringComparison.OrdinalIgnoreCase))
            ?? Unique(e => e.Name.Length >= 4 && aliased.StartsWith(e.Name + " ", StringComparison.OrdinalIgnoreCase))
            ?? Unique(e => UiInspector.CollapseDoubles(e.Name.ToLowerInvariant()) == folded)
            ?? Unique(e => aliased.Length >= 4 && SkydivePhonetics.ScoreNameMatch(e.Name, aliased) >= 85);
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
            return Requests.Launch(known);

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

    internal static nint MatchWindow(string query, IReadOnlyList<AppWindow> windows, nint foreground, bool closing = false)
    {
        string target = NormalizeAppAlias(query);
        if (target.Length == 0) return 0;
        string? processAlias = target.ToLowerInvariant() switch
        {
            "microsoft edge" => "msedge",
            "vs code" => "Code",
            "file explorer" => "explorer",
            "calculator" => "CalculatorApp",
            "task manager" => "Taskmgr",
            "word" => "WINWORD",
            "powerpoint" => "POWERPNT",
            "paint" => "mspaint",
            _ => null
        };

        int Score(AppWindow window)
        {
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (window.ProcessName.Equals(target, comparison)) return 5;
            if (window.ProcessName.Equals(processAlias, comparison)) return 4;
            // A web page title or partial process match must never authorize closing an app.
            if (closing) return 0;
            if (window.ProcessName.Contains(target, comparison)) return 3;
            if (window.Title.Equals(target, comparison)) return 2;
            return window.Title.Contains(target, comparison) ? 1 : 0;
        }

        var best = windows.GroupBy(Score).OrderByDescending(group => group.Key).FirstOrDefault();
        if (best == null || best.Key == 0) return 0;
        if (best.Count() == 1) return best.First().Handle;
        if (!closing && best.Key >= 4 && best.Any(window => window.Handle == foreground)) return foreground;
        if (closing) throw new InvalidOperationException($"Several windows match “{target}”. Close the intended window manually.");
        throw new InvalidOperationException($"Several windows match “{target}”. Use the full window title or select one manually.");
    }

    // MainWindowHandle can omit the active profile picker when Chrome owns several windows.
    private static IReadOnlyList<AppWindow> VisibleWindows(nint foreground = 0)
    {
        var windows = new List<AppWindow>();
        var className = new System.Text.StringBuilder(128);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || (hwnd != foreground && GetWindow(hwnd, 4 /* GW_OWNER */) != 0)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (GetClassNameW(hwnd, className, className.Capacity) == 0 || InputDriver.IsShellDesktopClass(className.ToString())) return true;
            string title = UiInspector.ReadWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                windows.Add(new AppWindow(hwnd, proc.ProcessName, title));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* The window closed or its process is inaccessible. */ }
            return true;
        }, 0);
        return windows;
    }

    internal static bool FocusAppWindow(string query)
    {
        nint foreground = GetForegroundWindow();
        nint hwnd = MatchWindow(query, VisibleWindows(foreground), foreground);
        if (hwnd == 0) return false;
        InputDriver.EnsureSafeTarget(hwnd);
        if (!InputDriver.FocusWindow(hwnd) || GetForegroundWindow() != hwnd) return false;
        InputDriver.SetLastExternal(hwnd);
        return true;
    }

    internal static string CloseAppWindow(string query)
    {
        string target = NormalizeAppAlias(query);
        if (target.Length == 0) throw new InvalidOperationException("Say which app to close.");
        nint hwnd = MatchWindow(target, VisibleWindows(), 0, closing: true);
        if (hwnd == 0) throw new InvalidOperationException($"No matching {target} window is open.");
        if (!PostMessageW(hwnd, 0x0010 /* WM_CLOSE */, 0, 0))
            throw new InvalidOperationException($"Windows could not request closing {target}.");
        InputDriver.ClearLastExternalIf(hwnd);
        return $"Asked {target} to close.";
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int capacity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
}
