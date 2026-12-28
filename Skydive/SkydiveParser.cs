using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

/// <summary>Fast deterministic natural-language parser (Stage 1) that avoids small-LLM extraction drift.</summary>
internal static class SkydiveParser
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Used only after direct commands and dictation have already been parsed.
    internal static bool IsUnclearSpeech(string text)
    {
        var words = Regex.Matches(StripPrefix(text.Trim()), @"[\p{L}\p{M}\p{N}']+", Opt);
        if (words.Count == 0) return true;
        if (words.Count > 3) return false;
        return !Regex.IsMatch(words[0].Value,
            @"^(?:what(?:'s)?|when|where|who(?:'s)?|why|which|how|can|could|does|do|did|is|are|will|explain|define|describe|compare|summarize|translate|calculate|hello|hi|hey|thanks|enna|epdi|eppadi|ethu|edhu|yaar|enga|eppo)$", Opt);
    }

    internal static SkydiveAction? Parse(string rawUtterance, bool inDictationMode, bool hasPendingConfirmation)
    {
        if (string.IsNullOrWhiteSpace(rawUtterance)) return null;
        string raw = Regex.Replace(rawUtterance.Trim(), @"\s+", " ").TrimStart(',', ';', ':', '-').Trim();
        string clean = inDictationMode
            ? StripPrefix(raw)
            : SkydiveTanglish.StripConversationalFillers(SkydivePhonetics.NormalizeTranscript(StripPrefix(raw)))
                .TrimStart(',', ';', ':', '-').Trim();
        string lower = clean.TrimEnd('.', '!', '?').Trim().ToLowerInvariant();

        if (lower is "stop" or "stop speaking" or "stop talking" or "be quiet" or "shut up" or "stop listening")
            return new SkydiveAction(SkydiveIntent.Stop);

        if (SkydiveTanglish.TryParse(clean, inDictationMode, hasPendingConfirmation, out var tanglishAction))
            return tanglishAction;

        if (hasPendingConfirmation)
        {
            if (Regex.IsMatch(lower, @"^(?:(?:yes|yeah|yep|yup|ok|okay)[, ]+)?(?:yes|yeah|yep|yup|sure|ok|okay|send|send it|go ahead|approve|confirm|do it)(?: please)?$", Opt))
                return new SkydiveAction(SkydiveIntent.Confirm);
            if (Regex.IsMatch(lower, @"^(?:(?:no|nope|nah)[, ]+)?(?:no|nope|nah|cancel|don't send|do not send|never mind|abort|stop it)$", Opt))
                return new SkydiveAction(SkydiveIntent.Cancel);
        }

        if (Regex.IsMatch(lower, @"^(?:stop|exit|end|quit|turn off)\s+(?:dictation|voice typing)(?:\s+mode)?$", Opt))
            return new SkydiveAction(SkydiveIntent.StopDictation);

        if (inDictationMode)
        {
            if (lower is "press enter" or "hit enter" or "new line" or "newline")
                return new SkydiveAction(SkydiveIntent.KeyAction, Target: "enter");
            if (lower is "backspace" or "delete last word" or "delete last character")
                return new SkydiveAction(SkydiveIntent.KeyAction, Target: "backspace");
            if (lower is "undo that")
                return new SkydiveAction(SkydiveIntent.KeyAction, Target: "undo");
            return new SkydiveAction(SkydiveIntent.TypeText, Text: raw);
        }

        if (Regex.IsMatch(lower, @"^(?:start|enable|enter|turn on)\s+(?:dictation|voice typing)(?:\s+mode)?$|^dictation mode$", Opt))
            return new SkydiveAction(SkydiveIntent.StartDictation);

        // Google login / setup & Workspace
        if (Regex.IsMatch(lower, @"^(?:connect|login|log in|sign in|setup|set up)(?: to| with)?(?: my)? google(?:\s+(?:id|account))?$|^google (?:login|setup|sign in)$|^sign in to dot$", Opt))
            return new SkydiveAction(SkydiveIntent.GoogleLogin);

        if (Regex.IsMatch(lower, @"^(?:login|log in|sign in)(?:\s+to\s+(?:my\s+)?(?:id|account))?$", Opt))
            return new SkydiveAction(SkydiveIntent.SignInHelper);

        var profileMatch = Regex.Match(clean,
            @"^(?:(?:open|go to|select|pick|choose|use|switch to|login to|log in to|sign in to)\s+)?(?:the\s+|my\s+)?(?<profile>.+?)\s+(?:profile|account|profyle|propile|propine|profying|pro\s+file|pro\s+fine)(?:\s+(?:on|in)\s+chrome)?[.!?]?$", Opt);
        if (profileMatch.Success)
        {
            string profileName = profileMatch.Groups["profile"].Value.Trim();
            if (IsValidProfilePhrase(profileName))
                return new SkydiveAction(SkydiveIntent.SignInHelper, Target: "Chrome", Text: profileName);
        }

        var appLogin = Regex.Match(clean, @"^(?:login|log in|sign in)(?:\s+(?:to|in|into|on))?\s+(?<app>.+?)[.!?]?$", Opt);
        if (appLogin.Success)
        {
            string appTarget = AppCatalog.NormalizeAppAlias(appLogin.Groups["app"].Value);
            if (appTarget.Length > 0)
                return new SkydiveAction(SkydiveIntent.SignInHelper, Target: appTarget);
        }

        if (Regex.IsMatch(lower, @"^(?:read|check|show|get|what(?:'s| is) in)?\s*(?:my )?(?:unread )?(?:emails?|gmail|inbox)$", Opt))
            return new SkydiveAction(SkydiveIntent.EmailRead);

        if (Regex.IsMatch(lower, @"^(?:check|show|read|what(?:'s| is) on)\s*(?:my )?(?:google )?(?:calendar|schedule|meetings|agenda)(?:\s+today)?$", Opt))
            return new SkydiveAction(SkydiveIntent.CalendarRead);

        // Claude / ChatGPT / Antigravity voice bridge
        if (TryParseAiBridge(clean, out var aiAction))
            return aiAction;

        // WhatsApp messaging
        if (TryParseWhatsApp(clean, lower, out var waAction))
            return waAction;

        // Email compose/send
        if (TryParseEmail(clean, out var emailAction))
            return emailAction;

        // Voice typing single utterance
        var typeMatch = Regex.Match(clean, @"^(?:type|dictate|write)\s+(?<text>.+)$", Opt);
        if (typeMatch.Success && !IsEmailOrMessageLead(typeMatch.Groups["text"].Value))
            return new SkydiveAction(SkydiveIntent.TypeText, Text: typeMatch.Groups["text"].Value.Trim());

        // Key / shortcut actions
        if (TryParseKeyAction(lower, out var keyAction))
            return keyAction;

        // Scroll
        if (Regex.IsMatch(lower, @"^scroll\s+down(?:\s+(?:a lot|more|page))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Amount: lower.Contains("lot") || lower.Contains("page") ? -720 : -360);
        if (Regex.IsMatch(lower, @"^scroll\s+up(?:\s+(?:a lot|more|page))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Amount: lower.Contains("lot") || lower.Contains("page") ? 720 : 360);

        // Click UI element
        var clickMatch = Regex.Match(clean, @"^(?<mode>double\s+click|right\s+click|click|tap|press)\s+(?:on\s+)?(?:(?:the|this|that)\s+)?(?<target>.+?)(?:\s+button)?[.!?]?$", Opt);
        if (clickMatch.Success)
        {
            string mode = clickMatch.Groups["mode"].Value.ToLowerInvariant() switch
            {
                var m when m.StartsWith("double", StringComparison.Ordinal) => "double",
                var m when m.StartsWith("right", StringComparison.Ordinal) => "right",
                _ => "left"
            };
            string target = clickMatch.Groups["target"].Value.Trim();
            if (target.Length > 0)
                return new SkydiveAction(SkydiveIntent.ClickTarget, Target: target, Text: mode);
        }

        // Guide mode (BUADive-style non-destructive highlight without clicking)
        if (Regex.IsMatch(lower, @"^where\s+do\s+i\s+click(?:\s+next)?$", Opt))
            return new SkydiveAction(SkydiveIntent.HighlightTarget, Target: "");

        // User-scoped file search/listing (respects OS ACLs & excludes system paths)
        var fileFind = Regex.Match(clean,
            @"^(?:(?:find|search|look for|list|show)\s+(?:files\s+(?:named|matching|called)\s+|(?<q>.+?)\s+)?in\s+(?:my\s+)?(?<folder>downloads|documents|desktop)(?:\s+folder)?|search\s+(?:my\s+)?(?<folder>downloads|documents|desktop)(?:\s+folder)?\s+for\s+(?<q>.+?))[.!?]?$",
            Opt);
        if (fileFind.Success)
        {
            string folder = CultureTitle(fileFind.Groups["folder"].Value.Trim());
            string query = Regex.Replace(fileFind.Groups["q"].Value.Trim(), @"^(?:for|all|the|files?)\s*$", "", Opt).Trim();
            return new SkydiveAction(SkydiveIntent.FindFiles, Target: folder, Text: query);
        }

        var guideMatch = Regex.Match(clean,
            @"^(?:(?:show me where|highlight|point(?:\s+to)?|locate)\s+(?:the\s+)?(?<target>.+?)(?:\s+is(?:\s+written)?)?|where\s+is\s+(?:the\s+)?(?<target>.+?)\s+(?:written|on\s+(?:the\s+|my\s+)?screen|button|icon|tab|menu|link|box|field|option)|find\s+(?<target>.+?)\s+on\s+(?:the\s+|my\s+)?screen)[.!?]?$",
            Opt);
        if (guideMatch.Success)
        {
            string guideTarget = Regex.Replace(guideMatch.Groups["target"].Value.Trim(), @"\s+(?:button|icon|link|tab|menu|option|written)$", "", Opt).Trim();
            if (guideTarget.Length > 0)
                return new SkydiveAction(SkydiveIntent.HighlightTarget, Target: guideTarget);
        }

        // Screen explanation
        if (Regex.IsMatch(lower, @"^(?:what(?:'s| is) on (?:my |the )?screen|read (?:my |the )?screen|explain (?:this|the) (?:error|screen)|what do you see)$", Opt))
            return new SkydiveAction(SkydiveIntent.ExplainScreen, Text: clean.TrimEnd('.', '!', '?'));

        // Media playback & song navigation (checked BEFORE SwitchWindow so "go to next song" doesn't try to open an app)
        var playSpotify = Regex.Match(clean, @"^play\s+(?<song>.+?)\s+(?:on|in)\s+spotify[.!?]?$", Opt);
        if (playSpotify.Success)
            return new SkydiveAction(SkydiveIntent.PlaySpotify, Text: playSpotify.Groups["song"].Value.Trim());

        if (Regex.IsMatch(lower, @"^(?:go to |play |skip to )?(?:(?:the|this)\s+)?next (?:song|track)|^skip (?:(?:this|the)\s+)?(?:song|track)|^change (?:(?:the|this)\s+)?(?:song|track)$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_next");

        if (Regex.IsMatch(lower, @"^(?:go to |play |back to )?(?:(?:the|this)\s+)?(?:previous|prev|last) (?:song|track)$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_prev");

        if (Regex.IsMatch(lower, @"^(?:pause\s+(?:(?:the|this|that|my)\s+)?(?:spotify|music|song|songs|track|audio|video|media|playback)|stop\s+(?:(?:the|this|that|my)\s+)?(?:music|song|songs|track|audio|video|media|playback))$|^pause$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_pause");

        if (Regex.IsMatch(lower, @"^(?:play|resume)\s+(?:(?:the|this|that|my)\s+)?(?:spotify|music|song|songs|track|audio|video|media)$|^(?:play|resume)$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");

        // Any other "play <song/artist>" request -> search and play on Spotify
        var playOther = Regex.Match(clean, @"^play\s+(?:(?:the|this|that|my|a|an)\s+)?(?<song>.+?)(?:\s+(?:on|in)\s+spotify)?[.!?]?$", Opt);
        if (playOther.Success)
        {
            string song = Regex.Replace(playOther.Groups["song"].Value.Trim(), @"\s+songs?$", "", Opt).Trim();
            if (song.Length > 0)
                return new SkydiveAction(SkydiveIntent.PlaySpotify, Text: song);
        }

        // Switch / focus window
        var switchMatch = Regex.Match(clean, @"^(?:switch to|go to|focus|bring up)\s+(?<app>.+?)[.!?]?$", Opt);
        if (switchMatch.Success)
            return new SkydiveAction(SkydiveIntent.SwitchWindow, Target: AppCatalog.NormalizeAppAlias(switchMatch.Groups["app"].Value));

        // Web search
        var searchMatch = Regex.Match(clean, @"^(?:search\s+(?:google\s+)?for|google(?:\s+search)?|look up)\s+(?<q>.+?)[.!?]?$", Opt);
        if (searchMatch.Success)
            return new SkydiveAction(SkydiveIntent.WebSearch, Text: searchMatch.Groups["q"].Value.Trim());

        // Media pause / stop before generic CloseApp
        if (Regex.IsMatch(lower, @"^resume\s+(?:(?:the|this|that|my)\s+)?(?:spotify|music|song|audio|video|media)$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");

        // Close or stop specific app, tab, or window ("close Calculator", "close the Calculator window", "close the news tab")
        var closeMatch = Regex.Match(clean, @"^(?:close|quit|exit|stop|shut)\s+(?<app>.+?)[.!?]?$", Opt);
        if (closeMatch.Success && BuildCloseAction(closeMatch.Groups["app"].Value) is { } closeAction)
            return closeAction;

        // Open app or site
        var openMatch = Regex.Match(clean, @"^(?:open|launch|start)(?:[,\s]+up)?[,\s]+(?<app>.+?)[.!?]?$", Opt);
        if (openMatch.Success)
        {
            string target = AppCatalog.NormalizeAppAlias(openMatch.Groups["app"].Value);
            if (target.Equals("whatsapp", StringComparison.OrdinalIgnoreCase))
                return new SkydiveAction(SkydiveIntent.WhatsAppOpen);
            return new SkydiveAction(SkydiveIntent.OpenApp, Target: target);
        }

        return null;
    }

    internal static IReadOnlyList<SkydiveAction>? TryParseMultiStep(string utterance, bool dictationMode, bool expectingConfirm)
    {
        if (dictationMode || expectingConfirm || string.IsNullOrWhiteSpace(utterance)) return null;
        string normalized = SkydivePhonetics.NormalizeTranscript(utterance);
        string clean = StripPrefix(normalized).Trim();
        if (clean.Length == 0) return null;

        // Preserve single outbound messaging, search, AI, or screen-explanation sentences whole.
        if (TryParseWhatsApp(clean, clean.ToLowerInvariant(), out _) ||
            TryParseEmail(clean, out _) ||
            TryParseAiBridge(clean, out _) ||
            Regex.IsMatch(clean, @"^(?:search\s+(?:google\s+)?for|google(?:\s+search)?|look up|what(?:'s| is) on (?:my |the )?screen|read (?:my |the )?screen|explain)\b", Opt))
            return null;

        if (!clean.Contains(',') && !clean.Contains(';') &&
            !Regex.IsMatch(clean, @"\s+(?:and\s+then|then|and)\s+", Opt))
            return null;

        var rough = Regex.Split(clean, @"\s*(?:;\s*|,\s*(?:and\s+then|then|and)\s+|,\s*|\band\s+then\b|\bthen\b)\s*", Opt)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

        var clauses = new List<string>(rough.Count + 2);
        const string verbLead = @"^(?:open|launch|start|close|quit|exit|switch|go\s+to|focus|click|double\s+click|right\s+click|tap|press|type|write|dictate|scroll|play|pause|resume|next|previous|prev|skip|mute|volume|save|copy|paste|cut|undo|select\s+all|enter|tab|escape|backspace|login|log\s+in|sign\s+in)\b";
        foreach (string part in rough)
        {
            var segments = new List<string> { part };
            int scan = 0;
            while (scan < segments[^1].Length)
            {
                string tail = segments[^1];
                var m = Regex.Match(tail[scan..], @"\s+and\s+(?=" + verbLead[1..] + ")", Opt);
                if (!m.Success) break;
                int splitAt = scan + m.Index;
                string left = tail[..splitAt].Trim();
                string right = tail[(splitAt + m.Length)..].Trim();
                if (left.Length == 0 || right.Length == 0 || Parse(left, false, false) == null)
                {
                    scan = splitAt + m.Length;
                    continue;
                }
                segments[^1] = left;
                segments.Add(right);
                scan = 0;
            }
            clauses.AddRange(segments);
        }

        if (clauses.Count < 2) return null;
        var steps = new List<SkydiveAction>(clauses.Count);
        foreach (string clause in clauses)
        {
            var parsed = Parse(clause, false, false);
            if (parsed == null || parsed.Intent is SkydiveIntent.None or SkydiveIntent.ChatAnswer)
                return null;
            steps.Add(parsed);
        }
        return steps;
    }

    private static string CultureTitle(string raw) => raw.ToLowerInvariant() switch
    {
        "downloads" => "Downloads",
        "documents" => "Documents",
        "desktop" => "Desktop",
        _ => raw
    };

    private static string StripPrefix(string input)
    {
        return Regex.Replace(input,
            @"^(?:(?:hey\s+)?dot[, ]+)?(?:(?:can|could|would|will)\s+you\s+)?(?:please\s+)?",
            "", Opt).Trim();
    }

    private static bool IsEmailOrMessageLead(string tail) =>
        Regex.IsMatch(tail, @"^(?:an?\s+email|a\s+whatsapp|this\s+prompt\s+(?:into|to))\b", Opt);

    private static bool IsValidProfilePhrase(string profile)
    {
        if (string.IsNullOrWhiteSpace(profile) || profile.Length > 60) return false;
        if (profile.IndexOfAny([',', ';', ':', '?', '"']) >= 0) return false;
        string lower = profile.ToLowerInvariant();
        if (lower is "a" or "an" or "the" or "my" or "your" or "our" or "this" or "that" or "new" or "create" or "delete" or
            "remove" or "google" or "gmail" or "email" or "bank" or "banking" or "microsoft" or "whatsapp" or "spotify" or "chrome" or "chatgpt" or "claude")
            return false;
        return !Regex.IsMatch(lower, @"^(?:what|when|where|who|why|how|can|could|does|do|did|is|are|explain|delete|remove|message|email|ask)\b", Opt);
    }

    private static bool TryParseKeyAction(string lower, out SkydiveAction? action)
    {
        string target = lower switch
        {
            "press enter" or "hit enter" or "enter" => "enter",
            "new line" or "newline" => "newline",
            "backspace" or "delete last character" => "backspace",
            "press tab" or "tab" => "tab",
            "press escape" or "escape" => "escape",
            "select all" => "select_all",
            "copy" or "copy that" => "copy",
            "paste" or "paste it" => "paste",
            "cut" => "cut",
            "cut it" => "cut",
            "undo" or "undo that" or "undo it" => "undo",
            "save" or "save file" or "save it" => "save",
            "new tab" or "open new tab" => "new_tab",
            "close tab" or "close this tab" or "close that tab" or "close the tab" or "close active tab" or "close current tab" or "close the active tab" or "close the current tab" or "close this browser tab" or "close the browser tab" => "close_tab",
            "close window" or "close this window" or "close that window" or "close the window" or "close active window" or "close current window" or "close focused window" or "close the active window" or "close the current window" or "close the focused window" => "close_window",
            "switch window" or "alt tab" or "next window" => "alt_tab",
            "volume up" or "louder" or "turn up volume" => "volume_up",
            "volume down" or "quieter" or "turn down volume" => "volume_down",
            "mute" or "mute volume" => "volume_mute",
            "play" => "media_play",
            "pause" => "media_pause",
            "play pause" => "media_play_pause",
            "next song" or "next track" or "skip song" => "media_next",
            "previous song" or "previous track" => "media_prev",
            "stop media" => "media_pause",
            _ => ""
        };
        if (target.Length == 0)
        {
            action = null;
            return false;
        }
        action = new SkydiveAction(SkydiveIntent.KeyAction, Target: target);
        return true;
    }

    private static bool TryParseAiBridge(string clean, out SkydiveAction? action)
    {
        action = null;

        var readMatch = Regex.Match(clean,
            @"^(?:read|get|tell me|speak)\s+(?:what\s+)?(?<prov>claude|chatgpt|chat gpt|antigravity|anti gravity|gemini)(?:'s)?\s*(?:said|reply|response|answer|output)?[.!?]?$|^(?:get|read)\s+(?:the\s+)?(?:response|answer|reply|prompt)\s+from\s+(?<prov>claude|chatgpt|chat gpt|antigravity|anti gravity|gemini)[.!?]?$",
            Opt);
        if (readMatch.Success)
        {
            action = new SkydiveAction(SkydiveIntent.ReadAiApp, Provider: NormalizeProvider(readMatch.Groups["prov"].Value));
            return true;
        }

        var dictateMatch = Regex.Match(clean,
            @"^(?:type|put|enter|send)\s+(?:this\s+)?prompt\s+(?:in|into|to)\s+(?<prov>claude|chatgpt|chat gpt|antigravity|anti gravity|gemini)\s*[:,-]?\s*(?<text>.+)$",
            Opt);
        if (dictateMatch.Success)
        {
            action = new SkydiveAction(
                SkydiveIntent.DictateToAiApp,
                Provider: NormalizeProvider(dictateMatch.Groups["prov"].Value),
                Text: dictateMatch.Groups["text"].Value.Trim());
            return true;
        }

        var askMatch = Regex.Match(clean,
            @"^(?:ask|tell|prompt|get(?:\s+the)?\s+(?:answer|prompt|reply)\s+from)\s+(?<prov>claude|chatgpt|chat gpt|antigravity|anti gravity|gemini)\s*(?:to|about|:|,)?\s+(?<text>.+)$",
            Opt);
        if (askMatch.Success)
        {
            action = new SkydiveAction(
                SkydiveIntent.AskAiProvider,
                Provider: NormalizeProvider(askMatch.Groups["prov"].Value),
                Text: askMatch.Groups["text"].Value.Trim());
            return true;
        }

        return false;
    }

    internal static string NormalizeProvider(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "claude" => "Claude",
            "chatgpt" or "chat gpt" or "openai" => "ChatGPT",
            "antigravity" or "anti gravity" => "Antigravity",
            "gemini" => "Gemini",
            _ => raw.Trim()
        };

    private static bool TryParseWhatsApp(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        if (lower is "open whatsapp" or "launch whatsapp" or "start whatsapp")
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppOpen);
            return true;
        }

        // Pattern A: send [a] whatsapp [message] to <recipient> saying/that/: <body...>
        var p1 = Regex.Match(clean,
            @"^(?:send\s+(?:a\s+)?)?whatsapp(?:\s+message)?\s+(?:to\s+)?(?<to>[^:]+?)\s+(?:saying|that|message|:)\s+(?<body>.+)$",
            Opt);
        if (p1.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                Recipient: p1.Groups["to"].Value.Trim(),
                Body: p1.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Pattern B: text/message <recipient> on whatsapp [saying/that] <body...>
        var p2 = Regex.Match(clean,
            @"^(?:text|message|msg|ping)\s+(?<to>.+?)\s+(?:on|in|via)\s+whatsapp\s*(?:saying|that|:|,)?\s+(?<body>.+)$",
            Opt);
        if (p2.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                Recipient: p2.Groups["to"].Value.Trim(),
                Body: p2.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Pattern C: whatsapp <recipient> saying/: <body...>
        var p3 = Regex.Match(clean,
            @"^whatsapp\s+(?:to\s+)?(?<to>[^:]+?)\s*:\s*(?<body>.+)$",
            Opt);
        if (p3.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                Recipient: p3.Groups["to"].Value.Trim(),
                Body: p3.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Without a clear separator, the rest can be a full name.
        var open = Regex.Match(clean, @"^(?:open\s+)?whatsapp(?:\s+chat)?(?:\s+with|\s+to)?\s+(?<to>.+?)[.!?]?$", Opt);
        if (open.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppOpen, Recipient: open.Groups["to"].Value.Trim());
            return true;
        }

        // Pattern D: message/text <recipient> saying <body...> (defaults to WhatsApp)
        var p4 = Regex.Match(clean,
            @"^(?:text|message|msg|ping)\s+(?:with\s+)?(?<to>.+?)\s+(?:saying|that|message|:)\s+(?<body>.+)$",
            Opt);
        if (p4.Success)
        {
            string to = p4.Groups["to"].Value.Trim();
            if (to.Length > 0 && !IsNonContactNoun(to))
            {
                action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                    Recipient: to,
                    Body: p4.Groups["body"].Value.Trim(),
                    RequiresConfirmation: true);
                return true;
            }
        }

        // Pattern E: "message with Neon", "chat with Vidya", "open chat Rahul" -> open/select WhatsApp chat
        var p5 = Regex.Match(clean,
            @"^(?:(?:text|message|msg|chat|talk|open\s+chat|switch\s+to\s+chat)(?:\s+with)?)\s+(?<to>.+?)[.!?]?$",
            Opt);
        if (p5.Success)
        {
            string to = p5.Groups["to"].Value.Trim();
            if (to.Length > 0 && !IsNonContactNoun(to))
            {
                action = new SkydiveAction(SkydiveIntent.WhatsAppOpen, Recipient: to);
                return true;
            }
        }

        return false;
    }

    private static bool IsNonContactNoun(string to) =>
        Regex.IsMatch(to.Trim(), @"^(?:box|body|field|gpt|bot|history|window|tab|bar|screen|app)$", Opt);

    private static bool TryParseEmail(string clean, out SkydiveAction? action)
    {
        action = null;

        // Pattern 1: send/write/draft [an] email to <to> subject/about <subject> saying/body <body...>
        var full = Regex.Match(clean,
            @"^(?:(?:send|write|compose|draft)\s+(?:an?\s+)?e?mail\s+to|e?mail)\s+(?<to>\S+@\S+|\S+)\s+(?:subject|about)\s+(?<subj>.+?)\s+(?:saying|body|message|with body|that)\s+(?<body>.+)$",
            Opt);
        if (full.Success)
        {
            action = new SkydiveAction(
                SkydiveIntent.EmailSend,
                Recipient: full.Groups["to"].Value.Trim().TrimEnd(',', '.'),
                Subject: full.Groups["subj"].Value.Trim(),
                Body: full.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Pattern 2: send/draft [an] email to <to> saying <body...>
        var direct = Regex.Match(clean,
            @"^(?:(?:send|write|compose|draft)\s+(?:an?\s+)?e?mail\s+to|e?mail)\s+(?<to>\S+@\S+|\S+)\s+(?:saying|that|:)\s+(?<body>.+)$",
            Opt);
        if (direct.Success)
        {
            action = new SkydiveAction(
                SkydiveIntent.EmailSend,
                Recipient: direct.Groups["to"].Value.Trim().TrimEnd(',', '.'),
                Subject: "Quick note",
                Body: direct.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Pattern 3: draft/send [an] email to <to> about <subject> (local AI will compose body)
        var aboutOnly = Regex.Match(clean,
            @"^(?:(?:send|write|compose|draft)\s+(?:an?\s+)?e?mail\s+to|e?mail)\s+(?<to>\S+@\S+|\S+)\s+(?:about|subject|regarding)\s+(?<subj>.+?)[.!?]?$",
            Opt);
        if (aboutOnly.Success)
        {
            action = new SkydiveAction(
                SkydiveIntent.EmailSend,
                Recipient: aboutOnly.Groups["to"].Value.Trim().TrimEnd(',', '.'),
                Subject: aboutOnly.Groups["subj"].Value.Trim(),
                Body: "",
                RequiresConfirmation: true);
            return true;
        }

        return false;
    }

    internal static SkydiveAction? BuildCloseAction(string rawTarget)
    {
        string target = (rawTarget ?? "").Trim().TrimEnd('.', '!', '?', ',', ';', ':').Trim();
        if (target.Length == 0) return null;
        if (TryExtractTabClose(target, out string tabQuery, out string appFilter))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_tab", Text: tabQuery, Provider: appFilter);

        string lower = target.ToLowerInvariant();
        if (lower is "dictation" or "speaking" or "talking" or "listening" or "it" or "voice typing")
            return null;
        if (Regex.IsMatch(lower, @"^(?:(?:the|this|that|my|your|current|active|focused)\s+)*window$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "close_window");

        string rawApp = AppCatalog.NormalizeAppAlias(target);
        string appLower = rawApp.ToLowerInvariant();
        if (appLower.Length == 0 || appLower is "window" or "this window" or "that window" or "tab" or "dictation" or "speaking" or "talking" or "listening" or "it")
            return null;
        return new SkydiveAction(SkydiveIntent.CloseApp, Target: rawApp);
    }

    internal static bool TryExtractTabClose(string rawTarget, out string tabQuery, out string appFilter)
    {
        tabQuery = "";
        appFilter = "";
        string clean = (rawTarget ?? "").Trim().TrimEnd('.', '!', '?', ',', ';', ':').Trim();
        var m = Regex.Match(clean, @"^(?:(?<tab>.+?)\s+)?tab(?:\s+(?:in|on)\s+(?<app>.+))?$", Opt);
        if (!m.Success) return false;

        string rawTab = m.Groups["tab"].Value.Trim();
        rawTab = Regex.Replace(rawTab, @"^(?:(?:the|this|that|my|your|our|a|an|indha|andha)\s+)+", "", Opt).Trim();
        rawTab = Regex.Replace(rawTab, @"\s+browser$", "", Opt).Trim();
        if (rawTab.Length > 0 && rawTab.ToLowerInvariant() is not ("the" or "this" or "that" or "my" or "your" or "current" or "active" or "focused" or "open" or "browser" or "current browser" or "active browser"))
            tabQuery = rawTab;

        string rawApp = m.Groups["app"].Value.Trim();
        if (rawApp.Length > 0)
            appFilter = AppCatalog.NormalizeAppAlias(rawApp);
        return true;
    }
}
