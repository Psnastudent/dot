using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Dot.Online;

namespace Dot.Skydive;

/// <summary>Bridges voice prompts and replies with Claude, ChatGPT, Antigravity, and Gemini.</summary>
internal static class AiAppBridge
{
    private static readonly HashSet<string> ChromeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Copy", "Copy code", "Regenerate", "Retry", "Edit", "Share", "Good response", "Bad response",
        "Thumbs up", "Thumbs down", "Stop", "Stop generating", "Send", "Attach"
    };

    internal static string MapApiProvider(string provider) =>
        provider.Trim().ToLowerInvariant() switch
        {
            "chatgpt" or "openai" => "OpenAI",
            "claude" => "Claude",
            "gemini" => "Gemini",
            _ => ""
        };

    internal static bool HasApiKey(string provider, Preferences prefs)
    {
        string api = MapApiProvider(provider);
        return api.Length > 0 && !string.IsNullOrWhiteSpace(prefs.ReadProviderKey(api));
    }

    internal static async Task<string> AskViaApiAsync(
        string provider,
        string prompt,
        Preferences prefs,
        TextProvider apiClient,
        CancellationToken ct)
    {
        string apiProvider = MapApiProvider(provider);
        if (apiProvider.Length == 0)
            throw new InvalidOperationException($"{provider} does not use a direct API key here.");

        string? key = prefs.ReadProviderKey(apiProvider);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"No saved {apiProvider} API key found in Online settings.");

        string model = prefs.ProviderModels.TryGetValue(apiProvider, out var saved) && !string.IsNullOrWhiteSpace(saved)
            ? saved
            : OutboundText.Models[apiProvider];

        var packet = new OutboundText(apiProvider, model, prompt);
        return await apiClient.SendConfirmedAsync(packet, key, ct).ConfigureAwait(false);
    }

    internal static async Task<string> AskDesktopAppAsync(
        string provider,
        string prompt,
        OverlayWindow? overlay,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        nint hwnd = await FocusOrLaunchAiAppAsync(provider, ct).ConfigureAwait(false);
        var before = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (before.IsSensitive)
            throw new InvalidOperationException("Screen privacy check blocked access to this window.");

        await TypeAndSubmitPromptAsync(hwnd, before, provider, prompt, overlay, ct).ConfigureAwait(false);

        string lastText = before.OcrText;
        int stableCount = 0;
        bool sawChange = false;
        long deadline = Environment.TickCount64 + 35_000;

        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(1100, ct).ConfigureAwait(false);
            var current = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
            if (current.IsSensitive) break;

            string nowText = current.OcrText;
            if (!string.Equals(nowText, before.OcrText, StringComparison.Ordinal))
                sawChange = true;

            if (sawChange && string.Equals(nowText, lastText, StringComparison.Ordinal))
            {
                stableCount++;
                if (stableCount >= 2)
                {
                    string reply = ExtractNewReply(before.OcrText, nowText, prompt);
                    return string.IsNullOrWhiteSpace(reply)
                        ? $"{provider} updated on screen."
                        : reply;
                }
            }
            else
            {
                stableCount = 0;
                lastText = nowText;
            }
        }

        string partial = ExtractNewReply(before.OcrText, lastText, prompt);
        return string.IsNullOrWhiteSpace(partial)
            ? $"Sent your prompt to {provider}. Check the window for its answer."
            : partial;
    }

    internal static async Task<string> DictateToAppAsync(
        string provider,
        string prompt,
        OverlayWindow? overlay,
        CancellationToken ct)
    {
        nint hwnd = await FocusOrLaunchAiAppAsync(provider, ct).ConfigureAwait(false);
        var snap = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (snap.IsSensitive)
            throw new InvalidOperationException("Screen privacy check blocked access to this window.");

        await TypeAndSubmitPromptAsync(hwnd, snap, provider, prompt, overlay, ct).ConfigureAwait(false);
        return $"Sent prompt to {provider}.";
    }

    internal static async Task<string> ReadVisibleReplyAsync(string provider, CancellationToken ct)
    {
        nint hwnd = await FocusOrLaunchAiAppAsync(provider, ct).ConfigureAwait(false);
        var snap = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
        if (snap.IsSensitive)
            throw new InvalidOperationException("Screen privacy check blocked reading this window.");
        if (string.IsNullOrWhiteSpace(snap.OcrText))
            return $"I could not read text from {provider}'s window.";

        var lines = snap.OcrText.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !ChromeLabels.Contains(l))
            .TakeLast(12);
        return string.Join(" ", lines);
    }

    internal static string ExtractNewReply(string beforeText, string afterText, string prompt)
    {
        var oldLines = new HashSet<string>(
            beforeText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()),
            StringComparer.Ordinal);
        string cleanPrompt = prompt.Trim();

        var fresh = new List<string>();
        foreach (string rawLine in afterText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || oldLines.Contains(line) || ChromeLabels.Contains(line)) continue;
            if (line.Equals(cleanPrompt, StringComparison.OrdinalIgnoreCase)) continue;
            fresh.Add(line);
        }
        return string.Join(" ", fresh).Trim();
    }

    private static async Task<nint> FocusOrLaunchAiAppAsync(string provider, CancellationToken ct)
    {
        string target = SkydiveParser.NormalizeProvider(provider);
        bool TryFocusTarget() => AppCatalog.FocusAppWindow(target);

        if (!TryFocusTarget())
        {
            try
            {
                AppCatalog.Launch(target);
            }
            catch (AppNotFoundException)
            {
                string web = target switch
                {
                    "Claude" => "https://claude.ai",
                    "ChatGPT" => "https://chatgpt.com",
                    "Gemini" => "https://gemini.google.com",
                    _ => throw new InvalidOperationException($"Could not find or launch {target}.")
                };
                Process.Start(new ProcessStartInfo(web) { UseShellExecute = true })?.Dispose();
            }

            for (int i = 0; i < 10 && !TryFocusTarget(); i++)
                await Task.Delay(500, ct).ConfigureAwait(false);
        }

        if (!TryFocusTarget())
            throw new InvalidOperationException($"Could not open or focus {target}. Open {target} first and try again.");

        await Task.Delay(250, ct).ConfigureAwait(false);
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0)
            throw new InvalidOperationException($"Could not focus the {target} window.");
        InputDriver.EnsureSafeTarget(hwnd);
        return hwnd;
    }

    internal static bool MatchesDestination(string provider, string process, string? url)
    {
        if (provider is not ("Claude" or "ChatGPT" or "Gemini" or "Antigravity")) return false;
        if (process.Equals(provider, StringComparison.OrdinalIgnoreCase)) return true;
        if (process.ToLowerInvariant() is not ("chrome" or "msedge" or "firefox" or "brave") ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length > 0) return false;
        return (provider, uri.IdnHost) is ("Claude", "claude.ai") or ("ChatGPT", "chatgpt.com") or ("Gemini", "gemini.google.com");
    }

    private static async Task TypeAndSubmitPromptAsync(
        nint hwnd,
        ScreenSnapshot snap,
        string provider,
        string prompt,
        OverlayWindow? overlay,
        CancellationToken ct)
    {
        const string review = "I couldn't verify the AI chat and prompt box. Check the draft in the app or use a saved API key.";
        AutomationElement FindEditor()
        {
            ct.ThrowIfCancellationRequested();
            if (hwnd == 0 || GetForegroundWindow() != hwnd) throw new InvalidOperationException(review);
            InputDriver.EnsureSafeTarget(hwnd);
            var root = AutomationElement.FromHandle(hwnd);
            if (!MatchesDestination(provider, snap.ProcessName, null))
            {
                root = root.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                if (root == null || !root.TryGetCurrentPattern(ValuePattern.Pattern, out var address) ||
                    !MatchesDestination(provider, snap.ProcessName, ((ValuePattern)address).Current.Value))
                    throw new InvalidOperationException(review);
            }
            var fields = root.FindAll(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.IsPasswordProperty, false)));
            var editors = fields.Cast<AutomationElement>().Where(e => e.Current.IsEnabled &&
                System.Text.RegularExpressions.Regex.IsMatch(e.Current.Name, @"^(?:ask|prompt|message|type|chat|reply)(?:\b|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Take(2).ToArray();
            if (editors.Length != 1 || GetForegroundWindow() != hwnd) throw new InvalidOperationException(review);
            return editors[0];
        }

        var editor = FindEditor();
        if (!editor.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
            pattern is not ValuePattern value || value.Current.IsReadOnly || value.Current.Value.Length != 0)
            throw new InvalidOperationException(review);
        ct.ThrowIfCancellationRequested();
        editor.SetFocus();
        value.SetValue(prompt);
        await Task.Delay(200, ct).ConfigureAwait(false);
        if (!Automation.Compare(editor, FindEditor()) || value.Current.Value != prompt ||
            !editor.Current.HasKeyboardFocus || GetForegroundWindow() != hwnd) throw new InvalidOperationException(review);
        ct.ThrowIfCancellationRequested();
        InputDriver.PressKeyInWindow(hwnd, InputDriver.VkReturn);
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
