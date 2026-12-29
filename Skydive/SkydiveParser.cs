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
        string rawTrimmed = rawUtterance.Trim();
        string raw = Regex.Replace(rawTrimmed, @"\s+", " ").TrimStart(',', ';', ':', '-').Trim();
        string rawPrefixStripped = StripPrefix(rawTrimmed).TrimStart(',', ';', ':', '-').Trim();
        string clean = inDictationMode
            ? StripPrefix(raw)
            : SkydiveTanglish.StripConversationalFillers(SkydivePhonetics.NormalizeTranscriptPreservingPayload(StripPrefix(raw)))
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
        else if (!inDictationMode &&
                 Regex.IsMatch(lower, @"^(?:cancel(?:\s+(?:it|that|this|the\s+(?:action|request|command|task)))?|never\s*mind|abort|don't\s+do\s+it|do\s+not\s+do\s+it|forget\s+it|stop\s+it)(?:\s+please)?$", Opt))
        {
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
            return new SkydiveAction(SkydiveIntent.TypeText, Text: rawPrefixStripped.Length > 0 ? rawPrefixStripped : rawTrimmed);
        }

        // AI compose-and-type ("type answer for human values", "write a leave letter", "write an essay about AI")
        if (TryParseComposeAndType(rawPrefixStripped, out var composeAction))
            return composeAction;

        // Preserve literal text verbatim (case, punctuation, emojis, URLs, internal whitespace) for typing commands.
        var rawTypeDirect = Regex.Match(rawPrefixStripped, @"^(?:(?:type|dictate|write)(?:\s+pannu)?|ezhuthu)\s+(?<text>.+)$", Opt);
        if (rawTypeDirect.Success && !IsEmailOrMessageLead(rawTypeDirect.Groups["text"].Value))
            return new SkydiveAction(SkydiveIntent.TypeText, Text: rawTypeDirect.Groups["text"].Value);

        if (Regex.IsMatch(lower, @"^(?:start|enable|enter|turn on)\s+(?:dictation|voice typing)(?:\s+mode)?$|^dictation mode$", Opt))
            return new SkydiveAction(SkydiveIntent.StartDictation);

        // Google login / setup & Workspace
        if (Regex.IsMatch(lower, @"^(?:connect|login|log in|sign in|setup|set up)(?: to| with)?(?: my)? google(?:\s+(?:id|account))?$|^google (?:login|setup|sign in)$|^sign in to dot$", Opt))
            return new SkydiveAction(SkydiveIntent.GoogleLogin);

        if (Regex.IsMatch(lower, @"^(?:login|log in|sign in)(?:\s+to\s+(?:my\s+)?(?:id|account))?$", Opt))
            return new SkydiveAction(SkydiveIntent.SignInHelper);

        if (Regex.IsMatch(lower, @"^(?:(?:open|go to|select|pick|choose|use|switch to|enter)\s+)?(?:the\s+)?guest\s+mode(?:\s+(?:on|in)\s+chrome)?[.!?]?$", Opt))
            return new SkydiveAction(SkydiveIntent.SignInHelper, Target: "Chrome", Text: "Guest mode");

        var profileMatch = Regex.Match(clean,
            @"^(?:(?:open|go to|select|pick|choose|use|switch to|login to|log in to|sign in to)\s+)?(?:the\s+|my\s+)?(?<profile>.+?)(?:\s+(?:chrome|google\s+chrome|browser))?\s+(?:profile|account|profyle|propile|propine|profying|pro\s+file|pro\s+fine)(?:\s+(?:on|in)\s+chrome)?[.!?]?$", Opt);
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

        // Voice typing single utterance (fallback if preceded by filler removed in clean)
        var typeMatch = Regex.Match(clean, @"^(?:type|dictate|write)\s+(?<text>.+)$", Opt);
        if (typeMatch.Success && !IsEmailOrMessageLead(typeMatch.Groups["text"].Value))
            return new SkydiveAction(SkydiveIntent.TypeText, Text: typeMatch.Groups["text"].Value);

        // Browser navigation, tabs, find-in-page, and search result opening
        if (TryParseBrowserControl(clean, lower, out var browserAction))
            return browserAction;

        // Window controls (minimize, maximize, restore, snap)
        if (TryParseWindowControl(clean, lower, out var winAction))
            return winAction;

        // Visual screen numbering, overlays (arrows/circles/boxes), and UIA text read
        if (TryParseScreenAnnotate(clean, lower, out var overlayAction))
            return overlayAction;

        // Paint / external canvas drawing ("draw a house", "draw a star in paint")
        if (TryParsePaintDraw(clean, lower, out var drawAction))
            return drawAction;

        // Key / shortcut actions
        if (TryParseKeyAction(lower, out var keyAction))
            return keyAction;

        // Scroll (vertical & horizontal)
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?scroll\s+down(?:\s+(?:a lot|more|page))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Amount: lower.Contains("lot") || lower.Contains("page") ? -720 : -360);
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?scroll\s+up(?:\s+(?:a lot|more|page))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Amount: lower.Contains("lot") || lower.Contains("page") ? 720 : 360);
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?scroll\s+left(?:\s+(?:a lot|more))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Target: "left", Amount: lower.Contains("lot") ? -720 : -360);
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?scroll\s+right(?:\s+(?:a lot|more))?$", Opt))
            return new SkydiveAction(SkydiveIntent.Scroll, Target: "right", Amount: lower.Contains("lot") ? 720 : 360);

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
            @"^(?:(?:find|search|look for|list|show)\s+(?:files?\s+(?:named|matching|called|for)\s+|(?<q>.+?)\s+)?in\s+(?:my\s+)?(?<folder>downloads|documents|desktop|pictures|videos)(?:\s+folder)?|search\s+(?:my\s+)?(?<folder>downloads|documents|desktop|pictures|videos)(?:\s+folder)?\s+for\s+(?<q>.+?)|(?:find|search|look for|list|show)\s+(?:my\s+)?(?:(?<ftype>files?|pdfs?|documents?|folders?)\s+(?:named|matching|called|for)\s+(?<q>.+?)|(?:(?<q>.+?)\s+)?(?<ftype>files?|pdfs?|documents?|folders?))(?:\s+(?:on|in)\s+(?:my\s+|this\s+)?pc)?|(?:find|search|look for)\s+(?:my\s+)?(?<q>.+?)\s+(?:on|in)\s+(?:my\s+|this\s+)?pc)[.!?]?$",
            Opt);
        if (fileFind.Success)
        {
            string rawFolder = fileFind.Groups["folder"].Value.Trim();
            string folder = rawFolder.Length > 0 ? CultureTitle(rawFolder) : "All";
            string query = Regex.Replace(fileFind.Groups["q"].Value.Trim(), @"^(?:for|all|the|named|called|matching|files?)\s+", "", Opt);
            query = Regex.Replace(query, @"^(?:for|all|the|files?)$", "", Opt).Trim();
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
        if (Regex.IsMatch(lower, @"^(?:find out )?(?:what(?:'s| is) on (?:my |the )?screen|read (?:my |the )?screen|explain (?:this|the) (?:error|screen)|what do you see)$", Opt))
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

        // Web / browser / YouTube / Google search & generic "find <query>"
        if (TryParseWebSearch(clean, out var webSearchAction))
            return webSearchAction;

        // Media pause / stop before generic CloseApp
        if (Regex.IsMatch(lower, @"^resume\s+(?:(?:the|this|that|my)\s+)?(?:spotify|music|song|audio|video|media)$", Opt))
            return new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");

        // Close or stop specific app, tab, or window ("close Calculator", "close the Calculator window", "close the news tab")
        var closeMatch = Regex.Match(clean, @"^(?:close|quit|exit|stop|shut)\s+(?<app>.+?)[.!?]?$", Opt);
        if (closeMatch.Success && BuildCloseAction(closeMatch.Groups["app"].Value) is { } closeAction)
            return closeAction;

        // Folders & documents (user-scoped safe folders and files)
        if (TryParseFileAction(clean, lower, out var fileOpenAction))
            return fileOpenAction;

        // Direct URL / website navigation ("open github.com", "visit wikipedia.org", "open youtube website")
        if (TryParseOpenUrl(clean, out var urlAction))
            return urlAction;

        // Open app or site
        var openMatch = Regex.Match(clean, @"^(?:open|launch|start)(?:[,\s]+up)?[,\s]+(?<app>.+?)[.!?]?$", Opt);
        if (openMatch.Success)
        {
            string rawApp = openMatch.Groups["app"].Value.Trim();
            if (BrowserControlService.LooksLikeUrl(rawApp) && BrowserControlService.ResolveKnownWebsiteUrl(rawApp) is { } url)
                return new SkydiveAction(SkydiveIntent.OpenUrl, Target: url);
            string target = AppCatalog.NormalizeAppAlias(rawApp);
            if (target.Equals("whatsapp", StringComparison.OrdinalIgnoreCase))
                return new SkydiveAction(SkydiveIntent.WhatsAppOpen);
            return new SkydiveAction(SkydiveIntent.OpenApp, Target: target);
        }

        // Instant local math, time & date answers without waking Ollama
        if (TryParseQuickLocalAnswer(clean, lower, out var quickAnswer))
            return quickAnswer;

        return null;
    }

    internal static IReadOnlyList<SkydiveAction>? TryParseMultiStep(string utterance, bool dictationMode, bool expectingConfirm)
    {
        if (dictationMode || expectingConfirm || string.IsNullOrWhiteSpace(utterance)) return null;
        string rawTrimmed = utterance.Trim();
        string strippedRaw = StripPrefix(rawTrimmed).TrimStart(',', ';', ':', '-').Trim();

        // Keep literal text untouched if command ends with an explicit typing directive ("Notepad la type pannu ...")
        var tanglishAppType = Regex.Match(strippedRaw,
            @"^(?<app>.+?)\s+la\s+(?:type\s+pannu|ezhuthu)\s+(?<text>.+)$", Opt);
        if (tanglishAppType.Success)
        {
            string app = AppCatalog.NormalizeAppAlias(tanglishAppType.Groups["app"].Value);
            string literal = tanglishAppType.Groups["text"].Value;
            if (app.Length > 0 && literal.Length > 0)
                return [new SkydiveAction(SkydiveIntent.SwitchWindow, Target: app), new SkydiveAction(SkydiveIntent.TypeText, Text: literal)];
        }
        var tanglishAppTypeEnd = Regex.Match(strippedRaw,
            @"^(?<app>.+?)\s+la\s+(?<text>.+?)\s+(?:type\s+pannu|ezhuthu)[.!?]?$", Opt);
        if (tanglishAppTypeEnd.Success)
        {
            string app = AppCatalog.NormalizeAppAlias(tanglishAppTypeEnd.Groups["app"].Value);
            string literal = tanglishAppTypeEnd.Groups["text"].Value;
            if (app.Length > 0 && literal.Length > 0)
                return [new SkydiveAction(SkydiveIntent.SwitchWindow, Target: app), new SkydiveAction(SkydiveIntent.TypeText, Text: literal)];
        }

        // Preserve single outbound typing, messaging, search, AI, or screen-explanation sentences whole.
        if (Regex.IsMatch(strippedRaw, @"^(?:(?:type|dictate|write)(?:\s+pannu)?|ezhuthu)\s+", Opt))
            return null;

        string normalized = SkydivePhonetics.NormalizeTranscriptPreservingPayload(utterance);
        string clean = StripPrefix(normalized).Trim();
        if (clean.Length == 0) return null;

        if (TryParseWhatsApp(clean, clean.ToLowerInvariant(), out _) ||
            TryParseEmail(clean, out _) ||
            TryParseAiBridge(clean, out _) ||
            TryParseWebSearch(clean, out _) ||
            Regex.IsMatch(clean, @"^(?:what(?:'s| is) on (?:my |the )?screen|read (?:my |the )?screen|explain)\b", Opt))
            return null;

        if (!clean.Contains(',') && !clean.Contains(';') &&
            !Regex.IsMatch(clean, @"\s+(?:and\s+then|then|and)\s+", Opt))
            return null;

        var rough = Regex.Split(clean, @"\s*(?:;\s*|,\s*(?:and\s+then|then|and)\s+|,\s*|\band\s+then\b|\bthen\b)\s*", Opt)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

        var clauses = new List<string>(rough.Count + 2);
        const string verbLead = @"^(?:open|launch|start|close|quit|exit|switch|go\s+to|focus|click|double\s+click|right\s+click|tap|press|type|write|dictate|draw|sketch|paint|scroll|play|pause|resume|next|previous|prev|skip|mute|volume|save|copy|paste|cut|undo|select\s+all|enter|tab|escape|backspace|login|log\s+in|sign\s+in|search|google|find|visit|minimize|maximize|refresh|reload|back|forward)\b";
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
        bool openedPaint = false;
        foreach (string clause in clauses)
        {
            var parsed = Parse(clause, false, false);
            if ((parsed == null || parsed.Intent is SkydiveIntent.None or SkydiveIntent.ChatAnswer) && openedPaint &&
                TryParsePaintDraw(clause, clause.ToLowerInvariant(), out var paintStep, allowCustomSubject: true))
            {
                parsed = paintStep;
            }
            if (parsed == null || parsed.Intent is SkydiveIntent.None or SkydiveIntent.ChatAnswer)
                return null;
            if (parsed is { Intent: SkydiveIntent.OpenApp or SkydiveIntent.SwitchWindow, Target: var app } &&
                app.Equals("Paint", StringComparison.OrdinalIgnoreCase))
                openedPaint = true;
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

        // Pattern C2: "send <message> message to <recipient>" / "send message to <recipient> saying <body>"
        var sendMsgTo = Regex.Match(clean,
            @"^send\s+(?:(?:a|the)\s+)?(?:message|msg)\s+to\s+(?<to>.+?)\s+(?:saying|that|:)\s+(?<body>.+)$|^send\s+(?<body>.+?)\s+(?:message|msg)\s+to\s+(?<to>.+?)[.!?]?$",
            Opt);
        if (sendMsgTo.Success)
        {
            string to = sendMsgTo.Groups["to"].Value.Trim();
            string body = sendMsgTo.Groups["body"].Value.Trim();
            if (to.Length > 0 && body.Length > 0 && !IsNonContactNoun(to))
            {
                action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                    Recipient: to,
                    Body: body,
                    RequiresConfirmation: true);
                return true;
            }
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
        rawTab = Regex.Replace(rawTab, @"^(?:(?:the|this|that|my|your|our|a|an|intha|indha|andha)\s+)+", "", Opt).Trim();
        rawTab = Regex.Replace(rawTab, @"\s+browser$", "", Opt).Trim();
        if (rawTab.Length > 0 && rawTab.ToLowerInvariant() is not ("the" or "this" or "that" or "my" or "your" or "intha" or "indha" or "andha" or "current" or "active" or "focused" or "open" or "browser" or "current browser" or "active browser"))
            tabQuery = rawTab;

        string rawApp = m.Groups["app"].Value.Trim();
        if (rawApp.Length > 0)
            appFilter = AppCatalog.NormalizeAppAlias(rawApp);
        return true;
    }

    internal static bool TryParseWebSearch(string clean, out SkydiveAction? action)
    {
        action = null;
        string body = clean.Trim().TrimEnd('.', '!', '?').Trim();
        if (body.Length == 0) return false;

        string target = "";
        string provider = "";
        string query = "";

        // Generalized prefix handling for search, google, bing, youtube, github, wikipedia, look up, find
        var prefix = Regex.Match(body,
            @"^(?:(?:search|look)(?:\s+(?:the\s+)?(?:web|internet))?(?:\s+(?:on|in|inside|via|using)\s+(?<engPrefix>google|chrome|google\s+chrome|edge|microsoft\s+edge|browser|the\s+browser|youtube|github|wikipedia|amazon|flipkart|bing|duckduckgo|web|internet|[a-z0-9-]+\.[a-z]{2,}))?(?:\s+(?:for|about))?|google(?:\s+search)?(?:\s+(?:for|about))?|bing(?:\s+search)?(?:\s+(?:for|about))?|duckduckgo(?:\s+search)?(?:\s+(?:for|about))?|youtube\s+search(?:\s+(?:for|about))?|github\s+search(?:\s+(?:for|about))?|wikipedia\s+search(?:\s+(?:for|about))?|look\s+up|find(?:\s+out)?(?:\s+(?:about|for))?)\s+(?<rest>.+)$",
            Opt);
        if (!prefix.Success) return false;

        string engPrefix = prefix.Groups["engPrefix"].Value.Trim();
        ApplySearchEngineQualifier(engPrefix, ref target, ref provider);

        query = prefix.Groups["rest"].Value.Trim();

        // Support "search google for <q>", "search youtube for <q>", "search github for <q>", "search <site> for <q>", "google for <q>"
        if (engPrefix.Length == 0)
        {
            var namedFor = Regex.Match(query,
                @"^(?<prep>on|in|inside)\s+(?<e>google|youtube|github|wikipedia|bing|duckduckgo|amazon|flipkart|chrome|google\s+chrome|edge|microsoft\s+edge|browser|the\s+browser|[a-z0-9-]+\.[a-z]{2,})\s+(?:(?:for|about)\s+)?(?<q>.+)$|^(?<e>google|youtube|github|wikipedia|bing|duckduckgo|amazon|flipkart|chrome|google\s+chrome|edge|microsoft\s+edge|[a-z0-9-]+\.[a-z]{2,})\s+(?:for|about)\s+(?<q>.+)$",
                Opt);
            if (namedFor.Success)
            {
                string e = namedFor.Groups["e"].Value.Trim();
                ApplySearchEngineQualifier(e, ref target, ref provider);
                query = namedFor.Groups["q"].Value.Trim();
            }
        }

        // Trailing qualifier: "... in chrome", "... on youtube", "... inside github", "... on flipkart.com", "... online"
        var tail = Regex.Match(query,
            @"^(?<q>.+?)\s+(?:(?:on|in|inside|using|with|via)\s+(?:(?:the|my)\s+)?(?<e>chrome|google\s+chrome|edge|microsoft\s+edge|browser|google|youtube|github|wikipedia|amazon|flipkart|bing|duckduckgo|web|internet|[a-z0-9-]+\.[a-z]{2,})|online)$",
            Opt);
        if (tail.Success)
        {
            ApplySearchEngineQualifier(tail.Groups["e"].Value.Trim(), ref target, ref provider);
            query = tail.Groups["q"].Value.Trim();
        }

        // Generalized filler stripping ("find a website about satellite technology" -> "satellite technology")
        query = Regex.Replace(query,
            @"^(?:(?:for|about)\s+|(?:(?:a|an|the|some)\s+)?(?:web\s*sites?|web\s*pages?|sites?|pages?|articles?|info(?:rmation)?|videos?)\s+(?:about|on|for)\s+)",
            "", Opt).Trim();
        query = Regex.Replace(query, @"^(?:for|about)\s+", "", Opt).Trim();

        if (query.Length == 0 || query.ToLowerInvariant() is "chrome" or "google" or "youtube" or "github" or "browser" or "online")
            return false;

        action = new SkydiveAction(SkydiveIntent.WebSearch, Target: target, Text: query, Provider: provider);
        return true;
    }

    private static void ApplySearchEngineQualifier(string rawEngine, ref string target, ref string provider)
    {
        if (string.IsNullOrWhiteSpace(rawEngine)) return;
        string e = rawEngine.Trim().ToLowerInvariant();
        if (e is "chrome" or "google chrome") provider = "Chrome";
        else if (e is "edge" or "microsoft edge") provider = "Microsoft Edge";
        else if (e is "youtube") target = "YouTube";
        else if (e is "github") target = "GitHub";
        else if (e is "wikipedia") target = "Wikipedia";
        else if (e is "bing") target = "Bing";
        else if (e is "duckduckgo") target = "DuckDuckGo";
        else if (e is "amazon") target = "Amazon";
        else if (e is "flipkart") target = "Flipkart";
        else if (e.Contains('.')) target = e;
    }

    private static bool TryParseBrowserControl(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        if (Regex.IsMatch(lower, @"^(?:go\s+back|back|browser\s+back|previous\s+page)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "back");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:go\s+forward|forward|browser\s+forward|next\s+page)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "forward");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:refresh|reload)(?:\s+(?:the\s+|this\s+)?(?:page|tab|browser))?$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "refresh");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:next\s+tab|switch\s+(?:to\s+)?next\s+tab)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "next_tab");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:previous\s+tab|prev\s+tab|switch\s+(?:to\s+)?previous\s+tab)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "prev_tab");
            return true;
        }
        var switchTab = Regex.Match(clean, @"^(?:switch\s+to|go\s+to|open|show|select)\s+(?:the\s+)?(?<tab>.+?)\s+tab[.!?]?$", Opt);
        if (switchTab.Success)
        {
            string tabName = switchTab.Groups["tab"].Value.Trim();
            if (tabName.Length > 0 && tabName.ToLowerInvariant() is not ("new" or "next" or "previous" or "prev"))
            {
                action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "switch_tab", Text: tabName);
                return true;
            }
        }
        var findPage = Regex.Match(clean, @"^(?:find|search)\s+(?:(?:on|in)\s+(?:the\s+|this\s+)?page\s+(?:for\s+)?|text\s+(?:on\s+page\s+)?)(?<q>.+?)[.!?]?$|^(?:find|search)\s+(?<q>.+?)\s+(?:on|in)\s+(?:the\s+|this\s+)?page[.!?]?$", Opt);
        if (findPage.Success)
        {
            string q = findPage.Groups["q"].Value.Trim();
            if (q.Length > 0)
            {
                action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "find_in_page", Text: q);
                return true;
            }
        }
        if (Regex.IsMatch(lower, @"^(?:list|show|read)\s+(?:the\s+)?(?:search\s+)?results$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "list_results");
            return true;
        }
        var openRes = Regex.Match(lower,
            @"^(?:open|click|select|choose|pick)\s+(?:the\s+)?(?<ord>first|1st|second|2nd|third|3rd|fourth|4th|fifth|5th|sixth|6th|seventh|7th|eighth|8th|ninth|9th|tenth|10th|\d{1,2})\s+(?:search\s+)?(?:result|link)|^(?:open|click)\s+(?:search\s+)?(?:result|link)\s+(?<ord>\d{1,2}|first|second|third|fourth|fifth)$",
            Opt);
        if (openRes.Success)
        {
            int idx = SkydiveOrchestrator.ChoiceIndex(openRes.Groups["ord"].Value);
            if (idx >= 0)
            {
                action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "open_result", Amount: idx + 1);
                return true;
            }
        }
        return false;
    }

    private static bool TryParseWindowControl(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        if (Regex.IsMatch(lower, @"^restore(?:\s+(?:the\s+|this\s+)?window)?$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.WindowControl, Target: "restore");
            return true;
        }
        if (Regex.IsMatch(lower, @"^snap\s+(?:window\s+)?left$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.WindowControl, Target: "snap_left");
            return true;
        }
        if (Regex.IsMatch(lower, @"^snap\s+(?:window\s+)?right$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.WindowControl, Target: "snap_right");
            return true;
        }
        var minMatch = Regex.Match(clean, @"^minimi[sz]e(?:\s+(?:(?:the|this|active|current)\s+)?(?<app>.*?)(?:\s+window)?)?$", Opt);
        if (minMatch.Success)
        {
            string app = minMatch.Groups["app"].Value.Trim();
            if (app.Equals("window", StringComparison.OrdinalIgnoreCase)) app = "";
            action = new SkydiveAction(SkydiveIntent.WindowControl, Target: "minimize", Text: app.Length > 0 ? AppCatalog.NormalizeAppAlias(app) : "");
            return true;
        }
        var maxMatch = Regex.Match(clean, @"^maximi[sz]e(?:\s+(?:(?:the|this|active|current)\s+)?(?<app>.*?)(?:\s+window)?)?$", Opt);
        if (maxMatch.Success)
        {
            string app = maxMatch.Groups["app"].Value.Trim();
            if (app.Equals("window", StringComparison.OrdinalIgnoreCase)) app = "";
            action = new SkydiveAction(SkydiveIntent.WindowControl, Target: "maximize", Text: app.Length > 0 ? AppCatalog.NormalizeAppAlias(app) : "");
            return true;
        }
        return false;
    }

    private static bool TryParseScreenAnnotate(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        if (Regex.IsMatch(lower, @"^(?:show|display)\s+(?:screen\s+)?numbers$|^number\s+(?:the\s+)?(?:elements|buttons|controls|screen)$|^label\s+elements$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "numbers");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:clear|hide)\s+(?:the\s+)?(?:highlights?|overlay|annotations?|numbers|circles?|arrows?|boxes?)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "clear");
            return true;
        }
        if (Regex.IsMatch(lower, @"^read\s+(?:accessible|visible)\s+(?:screen\s+)?(?:text|content)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "read_screen");
            return true;
        }
        var arrowMatch = Regex.Match(clean, @"^(?:draw\s+(?:an?\s+)?arrow\s+to|point\s+(?:an?\s+)?arrow\s+(?:at|to))\s+(?:the\s+)?(?<t>.+?)[.!?]?$", Opt);
        if (arrowMatch.Success)
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "arrow", Text: arrowMatch.Groups["t"].Value.Trim());
            return true;
        }
        var circleMatch = Regex.Match(clean, @"^(?:draw\s+(?:a\s+)?circle\s+around|circle)\s+(?:the\s+)?(?<t>.+?)[.!?]?$", Opt);
        if (circleMatch.Success)
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "circle", Text: circleMatch.Groups["t"].Value.Trim());
            return true;
        }
        var boxMatch = Regex.Match(clean, @"^(?:draw\s+(?:a\s+)?(?:highlight\s+)?box\s+around|box\s+around)\s+(?:the\s+)?(?<t>.+?)[.!?]?$", Opt);
        if (boxMatch.Success)
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "box", Text: boxMatch.Groups["t"].Value.Trim());
            return true;
        }
        return false;
    }

    private static bool TryParsePaintDraw(string clean, string lower, out SkydiveAction? action, bool allowCustomSubject = false)
    {
        action = null;
        var m = Regex.Match(clean,
            @"^(?:draw|sketch|paint)\s+(?:(?:me|us)\s+)?(?:(?:a|an|the)\s+)?(?<item>.+?)(?<inpaint>\s+(?:in|on)\s+(?:ms\s+|microsoft\s+)?paint(?:\s+canvas)?)?[.!?]?$",
            Opt);
        if (!m.Success) return false;
        string item = Regex.Replace(m.Groups["item"].Value.Trim(), @"\s+(?:on\s+(?:the\s+)?canvas)$", "", Opt).Trim();
        if (allowCustomSubject && Regex.IsMatch(item, @"\b(?:around|diagram|flowchart|flow\s+chart|mind\s*map)\b", Opt))
            return false;
        var (subject, color) = PaintDrawer.ParseSubjectAndColor(item);
        if (subject.Length == 0 || (!PaintDrawer.IsKnownShape(subject) && !m.Groups["inpaint"].Success && !allowCustomSubject))
            return false;
        string explicitApp = m.Groups["inpaint"].Success || allowCustomSubject ? "Paint" : "";
        action = new SkydiveAction(SkydiveIntent.PaintDraw, Target: subject, Text: color, Provider: explicitApp);
        return true;
    }

    private static bool TryParseFileAction(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        var folderOpen = Regex.Match(lower,
            @"^(?:open|show|go to)\s+(?:my\s+)?(?<f>downloads|documents|desktop|pictures|videos)(?:\s+folder)?$", Opt);
        if (folderOpen.Success)
        {
            action = new SkydiveAction(SkydiveIntent.FileAction, Target: "open_folder", Text: CultureTitle(folderOpen.Groups["f"].Value));
            return true;
        }
        var docOpen = Regex.Match(clean,
            @"^open\s+(?:(?:the|my)\s+)?(?:(?:document|file|pdf)\s+(?<doc>.+?)|(?<doc>[^\s]+?\.(?:pdf|txt|md|csv|json|log)))(?:\s+file)?[.!?]?$",
            Opt);
        if (docOpen.Success)
        {
            string doc = docOpen.Groups["doc"].Value.Trim();
            if (doc.Length > 0 && !doc.Contains("://", StringComparison.Ordinal))
            {
                action = new SkydiveAction(SkydiveIntent.FileAction, Target: "open_document", Text: doc);
                return true;
            }
        }
        return false;
    }

    private static bool TryParseOpenUrl(string clean, out SkydiveAction? action)
    {
        action = null;
        var m = Regex.Match(clean, @"^(?:open|visit|go to|navigate to|browse(?:\s+to)?)\s+(?<site>.+?)(?:\s+website)?[.!?]?$", Opt);
        if (!m.Success) return false;

        string rawSite = m.Groups["site"].Value.Trim();
        bool hasWebsiteKeyword = clean.TrimEnd('.', '!', '?').EndsWith("website", StringComparison.OrdinalIgnoreCase);
        if (BrowserControlService.LooksLikeUrl(rawSite) && BrowserControlService.ResolveKnownWebsiteUrl(rawSite) is { } directUrl)
        {
            action = new SkydiveAction(SkydiveIntent.OpenUrl, Target: directUrl);
            return true;
        }
        if (hasWebsiteKeyword && BrowserControlService.ResolveKnownWebsiteUrl(rawSite) is { } namedSiteUrl)
        {
            action = new SkydiveAction(SkydiveIntent.OpenUrl, Target: namedSiteUrl);
            return true;
        }
        return false;
    }

    private static bool TryParseComposeAndType(string strippedRaw, out SkydiveAction? action)
    {
        action = null;
        if (string.IsNullOrWhiteSpace(strippedRaw) || IsEmailOrMessageLead(strippedRaw)) return false;
        string clean = strippedRaw.Trim().TrimEnd('.', '!', '?').Trim();

        var m = Regex.Match(clean,
            @"^(?:type|write|draft|compose)\s+(?:(?:an?|the|some|short|brief|good)\s+)?(?<kind>answer|definition|explanation|summary|notes?|essay|paragraph|leave\s+letter|resignation\s+letter|cover\s+letter|letter|poem|speech|story)\s+(?:for|about|on|to|regarding)\s+(?<topic>.+)$",
            Opt);
        if (m.Success)
        {
            string kind = m.Groups["kind"].Value.Trim().ToLowerInvariant();
            string topic = m.Groups["topic"].Value.Trim();
            if (topic.Length > 0)
            {
                action = new SkydiveAction(SkydiveIntent.ComposeAndType, Target: kind, Text: topic);
                return true;
            }
        }

        var leaveMatch = Regex.Match(clean,
            @"^(?:(?:type|write)\s+(?:a|an)\s+|(?:draft|compose)\s+(?:(?:a|an)\s+)?)(?<kind>leave\s+letter|resignation\s+letter|cover\s+letter)(?:\s+(?<topic>.+))?$",
            Opt);
        if (leaveMatch.Success)
        {
            string kind = leaveMatch.Groups["kind"].Value.Trim().ToLowerInvariant();
            string topic = leaveMatch.Groups["topic"].Value.Trim();
            action = new SkydiveAction(SkydiveIntent.ComposeAndType, Target: kind, Text: topic.Length > 0 ? topic : kind);
            return true;
        }

        return false;
    }

    internal static bool TryParseQuickLocalAnswer(string clean, string lower, out SkydiveAction? action)
    {
        action = null;
        if (lower is "what time is it" or "what's the time" or "current time" or "time now" or "tell me the time")
        {
            action = new SkydiveAction(SkydiveIntent.ChatAnswer, Text: DateTime.Now.ToString("h:mm tt (dddd, d MMM yyyy)"));
            return true;
        }
        if (lower is "what is today's date" or "what is the date" or "today's date" or "what day is it")
        {
            action = new SkydiveAction(SkydiveIntent.ChatAnswer, Text: DateTime.Now.ToString("dddd, d MMMM yyyy"));
            return true;
        }

        string expr = Regex.Replace(lower,
            @"^(?:(?:what(?:'s|\s+is)|calculate|compute|evaluate|solve|find|how\s+much\s+is)\s+)", "", Opt).Trim();
        expr = Regex.Replace(expr, @"\b(?:plus|added\s+to)\b", "+", Opt);
        expr = Regex.Replace(expr, @"\b(?:minus|subtracted\s+by)\b", "-", Opt);
        expr = Regex.Replace(expr, @"\b(?:multiplied\s+by|times|into)\b", "*", Opt);
        expr = Regex.Replace(expr, @"\b(?:divided\s+by|over)\b", "/", Opt);
        expr = expr.Replace("×", "*", StringComparison.Ordinal).Replace("÷", "/", StringComparison.Ordinal);

        if (!Regex.IsMatch(expr, @"[\+\-\*/%]", Opt) || !Regex.IsMatch(expr, @"^[\d\.\s\+\-\*/%\(\)]+$"))
            return false;

        int pos = 0;
        if (!TryEvalExpression(expr, ref pos, out double result) || pos != expr.Length || !double.IsFinite(result))
            return false;

        string formatted = Math.Abs(result - Math.Round(result)) < 1e-9
            ? Math.Round(result).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : result.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
        action = new SkydiveAction(SkydiveIntent.ChatAnswer, Text: $"{Regex.Replace(expr, @"\s+", " ").Trim()} = {formatted}");
        return true;
    }

    private static bool TryEvalExpression(string s, ref int pos, out double value)
    {
        if (!TryEvalTerm(s, ref pos, out value)) return false;
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) return true;
            char op = s[pos];
            if (op is not ('+' or '-')) return true;
            pos++;
            if (!TryEvalTerm(s, ref pos, out double rhs)) return false;
            value = op == '+' ? value + rhs : value - rhs;
        }
    }

    private static bool TryEvalTerm(string s, ref int pos, out double value)
    {
        if (!TryEvalFactor(s, ref pos, out value)) return false;
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) return true;
            char op = s[pos];
            if (op is not ('*' or '/' or '%')) return true;
            pos++;
            if (!TryEvalFactor(s, ref pos, out double rhs)) return false;
            if (op is '/' or '%' && Math.Abs(rhs) < 1e-12) return false;
            value = op == '*' ? value * rhs : op == '/' ? value / rhs : value % rhs;
        }
    }

    private static bool TryEvalFactor(string s, ref int pos, out double value)
    {
        value = 0;
        SkipWs(s, ref pos);
        if (pos >= s.Length) return false;
        if (s[pos] == '+') { pos++; return TryEvalFactor(s, ref pos, out value); }
        if (s[pos] == '-') { pos++; bool ok = TryEvalFactor(s, ref pos, out double inner); value = -inner; return ok; }
        if (s[pos] == '(')
        {
            pos++;
            if (!TryEvalExpression(s, ref pos, out value)) return false;
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') return false;
            pos++;
            return true;
        }
        int start = pos;
        while (pos < s.Length && (char.IsAsciiDigit(s[pos]) || s[pos] == '.')) pos++;
        if (pos == start) return false;
        if (!double.TryParse(s[start..pos], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value)) return false;
        SkipWs(s, ref pos);
        return true;
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }
}
