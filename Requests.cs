using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dot.Core;

namespace Dot;

internal record Plan(string Action, string Text = "", string Account = "", DateTime? Next = null, string Repeat = "once")
{
    public bool IsGoogle => Action is "briefing" or "gmail" or "calendar" or "drive" or "tasks";
    public string Label => Requests.Actions.GetValueOrDefault(Action, Action);
    public string Title => Text.Length == 0 ? Label : $"{Label} · {Text}";
    public string Details => string.Join("\n", new[] {
        Next?.ToString("ddd, d MMM yyyy  ·  h:mm:ss tt") + (Next == null ? "" : $"  ·  {Repeat}"),
        IsGoogle ? (Account == "*" ? "All connected Google accounts" : Account) : ""
    }.Where(x => !string.IsNullOrWhiteSpace(x)));
    public static Plan From(Job j) => new(j.Action, j.Text, j.Account, j.Next, j.Repeat);
}

internal static class Requests
{
    public static readonly Dictionary<string, string> Actions = new()
    {
        ["reminder"] = "Reminder", ["workflow"] = "Local workflow", ["ai"] = "Ask local AI", ["open"] = "Open",
        ["briefing"] = "Google briefing", ["gmail"] = "Gmail", ["calendar"] = "Today’s calendar",
        ["drive"] = "Google Drive", ["tasks"] = "Google Tasks"
    };

    // Local executables only. No addresses, file paths or arguments from model output.
    static readonly Dictionary<string, string> Targets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Notepad"] = Path.Combine(Environment.SystemDirectory, "notepad.exe"),
        ["Calculator"] = Path.Combine(Environment.SystemDirectory, "calc.exe"),
        ["File Explorer"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        ["Chrome"] = DesktopApps.ChromePath,
        ["Settings"] = "ms-settings:",
        ["Paint"] = Path.Combine(Environment.SystemDirectory, "mspaint.exe"),
        ["Task Manager"] = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"),
        ["Word"] = DesktopApps.Office("WINWORD"),
        ["Excel"] = DesktopApps.Office("EXCEL"),
        ["PowerPoint"] = DesktopApps.Office("POWERPNT"),
        ["VS Code"] = DesktopApps.CodePath,
        ["VLC"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VideoLAN", "VLC", "vlc.exe"),
        ["Character Map"] = Path.Combine(Environment.SystemDirectory, "charmap.exe"),
        ["Magnifier"] = Path.Combine(Environment.SystemDirectory, "Magnify.exe")
    };
    public static string AppList => string.Join(", ", Targets.Keys);
    public static IEnumerable<string> AppNames => Targets.Keys;
    internal static string AppPath(string name) => Targets[name];

    internal static string? KnownTarget(string name)
    {
        name = name.Trim().ToLowerInvariant() switch
        {
            "explorer" or "files" => "File Explorer", "calc" => "Calculator",
            "google chrome" or "chrome browser" or "google chrome browser" => "Chrome",
            "windows settings" => "Settings", "ms paint" => "Paint",
            "visual studio code" or "vscode" => "VS Code", "microsoft word" => "Word",
            "microsoft excel" => "Excel", "microsoft powerpoint" or "power point" => "PowerPoint",
            "vlc media player" => "VLC", _ => name.Trim()
        };
        return Targets.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeTargets(string text)
    {
        var names = Regex.Split(text, @"\s*(?:,|&|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(KnownTarget).Distinct().ToArray();
        if (names.Contains(null) || names.Length is 0 or > 6)
            throw new ArgumentException("Choose up to six of these, separated by commas. " + AppList);
        return string.Join(", ", names);
    }

    public static string Launch(string text)
    {
        var targets = NormalizeTargets(text);
        foreach (var name in targets.Split(", "))
            if (name != "Settings" && !File.Exists(Targets[name]))
                throw new InvalidOperationException($"{name} isn’t installed in its standard location.");
        foreach (var name in targets.Split(", "))
            Process.Start(new ProcessStartInfo(Targets[name]) { UseShellExecute = true })?.Dispose();
        return $"Opened {targets}.";
    }

    static bool Match(string s, string regex) => Regex.IsMatch(s, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static string Strip(string s, string regex) => Regex.Replace(s, regex, "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim();

    // Try a time at either end, longest first, keeping numbers inside the task intact.
    static (string Task, DateTime? Next, string Repeat) SplitTime(string input, DateTime now)
    {
        var parts = input.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int n = Math.Min(9, parts.Length - 1); n > 0; n--)
        {
            foreach (bool start in new[] {false, true})
            {
                var when = string.Join(" ", start ? parts[..n] : parts[^n..]).Trim(',', '.', ' ');
                if (!Match(when, @"^(?:in|at|every|today|tomorrow|next|on|daily|hourly|weekly|weekdays|mon\w*|tue\w*|wed\w*|thu\w*|fri\w*|sat\w*|sun\w*)\b|^\d{4}-\d\d-\d\d|^\d{1,2}(:\d{2}|\s*[ap]m)")) continue;
                if (When.TryParse(when, now, out var next, out var repeat))
                    return (string.Join(" ", start ? parts[n..] : parts[..^n]).Trim(' ', ','), next, repeat);
            }
        }
        return (input, null, "once");
    }

    public static Plan? Parse(string input, DateTime now, string account)
    {
        if (input.Length > 900 || input.Contains('\n')) return null;
        string s = Regex.Replace(input, @"\s+", " ").Trim().TrimEnd('?', '!', '.');
        s = Strip(s, @"^(?:hey dot[ ,]+|dot[ ,]+)?(?:(?:can|could|would) you )?(?:please )?(?:schedule (?:a |an )?)?");
        bool reminder = Match(s, @"^(?:remind me|(?:set (?:a )?)?reminder)\b");
        if (reminder) s = Strip(s, @"^(?:remind me|(?:set (?:a )?)?reminder)\b[: ]*");
        var (task, next, repeat) = SplitTime(s, now);
        if (reminder || Match(task, @"^remind me\b"))
        {
            string msg = Strip(task, @"^(?:remind me )?(?:(?:to|about) )?");
            if (next == null || msg.Length == 0 || Match(msg, @"^(?:at|tomorrow|today|in|every)\b"))
                return new("clarify", "What should I remind you about, and when? Try “Remind me to stretch in 20 minutes” or “Remind me every weekday at 9 am to check orders”.");
            return new("reminder", msg, "", next, repeat);
        }
        task = Strip(task, @"^(?:please |to )");
        if (Match(task, @"^(?:open|launch|start) "))
        {
            try { return new("open", NormalizeTargets(Strip(task, @"^\w+ ")), "", next, repeat); }
            catch (ArgumentException) { return null; }
        }
        if (Match(task, @"^(?:ask dot|ask ai|prompt) "))
            return new("ai", Strip(task, @"^(?:ask dot|ask ai|prompt) "), "", next, repeat);

        string q = Strip(task, @"^(?:(?:show|give|read|list|check|tell|send) (?:me )?|what['’]?s (?:on |in )?|what is (?:on |in )?|get |run |pull up )?(?:(?:my|a|the|an) )?");
        Plan Google(string action, string text = "") => new(action, text, account, next, repeat);
        if (Match(q, @"^(?:(?:morning|google|daily|today['’]s) )?(?:briefing|brief|overview|day ahead|daily summary|google summary)$")) return Google("briefing");
        if (Match(q, @"^(?:google )?(?:tasks?|to-do list|todo list|open tasks|pending tasks)$")) return Google("tasks");
        if (Match(q, @"^(?:(?:today['’]s|google|upcoming) )?(?:calendar|agenda|events|meetings|appointments)(?: (?:for )?today)?$")) return Google("calendar");
        if (Match(q, @"^(?:unread |new |latest )?(?:gmail|inbox|e?mails?|messages)(?: (?:in|on) gmail)?$")) return Google("gmail");
        if (Match(q, @"^(?:recent )?(?:google )?drive(?: files)?$|^recent files$")) return Google("drive");
        var search = Regex.Match(q, @"^(?:(?:search|find|look up) (?:my )?(?<service>gmail|(?:google )?drive|emails?) (?:for |about )?|(?<service>gmail|(?:google )?drive|emails?) (?:for |about |(?=from )))(?<query>.+)$", RegexOptions.IgnoreCase);
        if (search.Success)
        {
            var filter = Regex.Replace(search.Groups["query"].Value, @"^from ", "from:", RegexOptions.IgnoreCase);
            return Google(search.Groups["service"].Value.Contains("drive", StringComparison.OrdinalIgnoreCase) ? "drive" : "gmail", filter);
        }
        if (next != null && Match(task, @"^(?:write|suggest|generate|give me|teach me|tell me|draft|share|create a list|explain) "))
            return new("ai", task, "", next, repeat);
        return null;
    }

    // Keep lightweight models focused. General conversation has no path to an action card.
    public static string? Intent(string input)
    {
        if (input.Length > 600 || input.Contains('\n') || Match(input, @"^(?:draft|write|explain|describe|how (?:can|do|to)|translate|compose)\b")) return null;
        if (Match(input, @"\b(remind|reminder|nudge|alert me|ping me|wake me|notify me|alarm|timer|don['’]t let me forget)\b")) return "reminder";
        if (Match(input, @"\b(open|launch|bring up|start)\b") && Targets.Keys.Any(k => input.Contains(k, StringComparison.OrdinalIgnoreCase))) return "open";
        if (Match(input, @"\b(inbox|gmail|unread emails?)\b")) return "gmail";
        if (Match(input, @"\b(calendar|my meetings|my agenda)\b")) return "calendar";
        if (Match(input, @"\b(google drive|my drive)\b")) return "drive";
        if (Match(input, @"\b(google tasks|my tasks|my to-do list)\b")) return "tasks";
        if (Match(input, @"\b(briefing|daily digest|morning digest)\b")) return "briefing";
        if (Match(input, @"\b(every (day|week|weekday)|daily at|weekly at)\b")) return "ai";
        return null;
    }

    public static string SystemPrompt(DateTime now, string? intent)
    {
        var about = $"You are Dot, a local Windows assistant. Today is {now:dddd, yyyy-MM-dd HH:mm}. ";
        if (intent == null)
            return about + "Reply in plain text in the user's language. Be concise unless asked for detail. " +
                "You can help draft, explain and plan. You cannot directly access accounts or execute commands. Never claim you performed an action.";
        string rule = intent switch
        {
            "reminder" => "Extract the exact reminder message and the time. Keep relative dates like tomorrow. A time is required.",
            "open" => "Extract app names separated by commas. Only these are available. " + AppList,
            "ai" => "Extract the writing prompt and the recurring schedule. A time is required.",
            "gmail" or "drive" => "Extract only the search terms, or empty text for recent results.",
            _ => "Leave text empty. Only today's calendar, open tasks and current briefings are available."
        };
        return about + rule + " If information is missing, ask for it. Otherwise output only JSON using this schema " +
            $"{{\"action\":\"{intent}\",\"text\":\"...\",\"when\":\"...\"}}. " +
            "Use a time like tomorrow at 9 am, in 15 minutes or every weekday at 8 am, or an empty string for immediate actions.";
    }

    // This is only a proposal. A human reviews it before any model-requested work runs.
    public static Plan? Proposal(string output, DateTime now, string account)
    {
        var raw = output.Trim();
        if (raw.StartsWith("\u0060\u0060\u0060")) raw = Regex.Replace(raw, @"^\x60{3}(?:json)?\s*|\s*\x60{3}$", "").Trim();
        if (!raw.StartsWith('{') || raw.Length > 2500) return null;
        try
        {
            using var json = JsonDocument.Parse(raw);
            var root = json.RootElement;
            string Get(string key) => root.TryGetProperty(key, out var val) ? val.GetString()?.Trim() ?? "" : "";
            string action = Get("action"), text = Get("text"), when = Get("when");
            if (!Actions.ContainsKey(action) || text.Length > 1000 || text.Any(char.IsControl)) return null;
            if (action == "reminder") text = Strip(text, @"^reminder\s*:\s*");
            if (action == "open") text = NormalizeTargets(text);
            if (action is "briefing" or "calendar" or "tasks") text = "";
            if (action is "reminder" or "ai" && (when == "" || text == "")) return null;
            var p = new Plan(action, text);
            if (p.IsGoogle) p = p with { Account = account };
            if (when == "") return p;
            return When.TryParse(when, now, out var next, out var repeat) ? p with { Next = next, Repeat = repeat } : null;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException) { return null; }
    }
}
