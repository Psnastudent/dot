using System;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

/// <summary>Deterministic + phonetic parser for Tamil slang / Tanglish voice commands into SkydiveActions.</summary>
internal static class SkydiveTanglish
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static string StripConversationalFillers(string clean)
    {
        string text = Regex.Replace(clean.Trim(),
            @"^(?:(?:dei|da|di|machan|machi|macha|thala|nanba|bro|anna|akka|konjam|inga\s+paaru|seri|sari)[, ]+)+",
            "", Opt).Trim();
        text = Regex.Replace(text, @"\b(off|next|play|stop|pause)\s*,\s*", "$1 ", Opt).Trim();
        text = Regex.Replace(text,
            @"(?<=\b(?:pannu|podu|niruthu|moodu|thirappu|thira|paaru|kaattu|sollu|kora|po|maaru|amukku|thed[ua]|vendam|vena|illa|ama|aama|sari|seri|pothum|stop|cancel|play|pause|open|close|ok))[, ]+(?:da|di|pa|ma|nga|machan|machi|macha|bro|thala)+$",
            "", Opt).Trim();
        return text;
    }

    internal static bool TryParse(string cleanInput, bool inDictationMode, bool hasPendingConfirmation, out SkydiveAction? action)
    {
        action = null;
        if (string.IsNullOrWhiteSpace(cleanInput)) return false;

        string clean = StripConversationalFillers(cleanInput).TrimEnd('.', '!', '?').Trim();
        string lower = clean.ToLowerInvariant();
        if (lower.Length == 0) return false;

        if (Regex.IsMatch(lower, @"^(?:typing\s+niruthu|dictation\s+(?:stop|niruthu|moodu)|ezhuthurathu\s+niruthu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.StopDictation);
            return true;
        }
        if (inDictationMode) return false;

        if (hasPendingConfirmation)
        {
            if (Regex.IsMatch(lower, @"^(?:(?:ama|aama|aamam|seri|sari|ok)[, ]+)?(?:ama|aama|aamam|seri|sari|anuppu|send\s+pannu|podu)$", Opt))
            {
                action = new SkydiveAction(SkydiveIntent.Confirm);
                return true;
            }
            if (Regex.IsMatch(lower, @"^(?:vendam|vena|venam|illa|ila|cancel\s+pannu|niruthu|pothum|podhum)$", Opt))
            {
                action = new SkydiveAction(SkydiveIntent.Cancel);
                return true;
            }
        }
        else if (Regex.IsMatch(lower, @"^(?:vendam|vena|venam|cancel\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.Cancel);
            return true;
        }

        if (lower is "niruthu" or "pothum" or "podhum" or "stop pannu" or "amaidhi" or "summa iru")
        {
            action = new SkydiveAction(SkydiveIntent.Stop);
            return true;
        }

        // Dictate / Type
        var typeMatch = Regex.Match(clean, @"^(?:type\s+pannu|ezhuthu)\s+(?<text>.+)$", Opt);
        if (typeMatch.Success)
        {
            action = new SkydiveAction(SkydiveIntent.TypeText, Text: typeMatch.Groups["text"].Value);
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:(?:notepad|editor|wordpad)\s+la\s+)?(?:dictation|voice\s+typing)\s+(?:on\s+pannu|podu|start\s+pannu)$|^(?:dictate\s+pannu|type\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.StartDictation);
            return true;
        }
        var notepadOnlyType = Regex.Match(clean, @"^(?<app>.+?)\s+la\s+type\s+pannu$", Opt);
        if (notepadOnlyType.Success)
        {
            string app = AppCatalog.NormalizeAppAlias(notepadOnlyType.Groups["app"].Value);
            if (app.Length > 0)
            {
                action = new SkydiveAction(SkydiveIntent.OpenApp, Target: app);
                return true;
            }
        }

        // Volume & Media controls
        if (Regex.IsMatch(lower, @"^(?:(?:volume|sound|satham)\s+(?:ethu|athigam(?:\s+pannu)?|koodu|up\s+pannu|jasti)|athigam\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "volume_up");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:(?:volume|sound|satham)\s+(?:kora|kammi(?:\s+pannu)?|down\s+pannu)|konjam\s+kora)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "volume_down");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:mute\s+pannu|sound\s+mute\s+pannu|sound\s+off\s+pannu|satham\s+niruthu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "volume_mute");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:(?:adutha|vera|innoru)\s+(?:pattu|song|music)(?:\s+(?:podu|play\s+pannu))?|next\s+(?:pattu|song)(?:\s+(?:podu|play\s+pannu))?|(?:pattu|song|music)\s+(?:mathu|change(?:\s+pannu)?)|skip\s+(?:pattu|song))$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_next");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:munnadi|pinnadi|previous|prev|back)\s+(?:pattu|song|music)(?:\s+(?:podu|play\s+pannu))?$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_prev");
            return true;
        }
        if (Regex.IsMatch(lower,
            @"^(?:(?:the|this|my)\s+)?(?:(?:pattu|song|music)\s+)?(?:off|aaf|pause)\s+pannu$|^(?:(?:pattu|song|music)\s+(?:niruthu|stop\s+pannu|pause\s+pannu|close\s+pannu|off\s+pannu|aaf\s+pannu|vendam)|(?:pause|stop|off)\s+(?:(?:the|this)\s+)?(?:pattu|song|music))$|^spotify\s+(?:off|pause|stop)\s+pannu$",
            Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_pause");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:(?:pattu|song|music)\s+(?:podu|play\s+pannu)|play\s+pannu|spotify\s+play\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");
            return true;
        }

        // Play specific song/artist on Spotify in Tanglish (empty song fallback -> media_play)
        var spotifyLa = Regex.Match(clean, @"^(?:spotify\s+la\s+(?<song>.+?)\s+(?:podu|play\s+pannu)|(?<song>.+?)\s+(?:podu|play\s+pannu)\s+spotify\s+la)$", Opt);
        if (spotifyLa.Success)
        {
            string song = CleanSongTail(spotifyLa.Groups["song"].Value);
            action = song.Length > 0
                ? new SkydiveAction(SkydiveIntent.PlaySpotify, Text: song)
                : new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");
            return true;
        }
        var pattuSong = Regex.Match(clean, @"^(?<song>.+?)\s+(?:pattu|songs?)\s+(?:podu|play\s+pannu)$|^play\s+pannu\s+(?<song>.+?)$", Opt);
        if (pattuSong.Success)
        {
            string song = CleanSongTail(pattuSong.Groups["song"].Value);
            action = song.Length > 0
                ? new SkydiveAction(SkydiveIntent.PlaySpotify, Text: song)
                : new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");
            return true;
        }

        // WhatsApp in Tanglish
        var waBodyNu = Regex.Match(clean, @"^whatsapp\s+la\s+(?<to>.+?)\s+ku\s+(?<body>.+?)(?:\s+nu)?\s+(?:anuppu|message\s+pannu|msg\s+pannu|podu)$", Opt);
        if (waBodyNu.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                Recipient: waBodyNu.Groups["to"].Value.Trim(),
                Body: waBodyNu.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }
        var waSend = Regex.Match(clean, @"^(?<to>.+?)\s+ku\s+(?:whatsapp|message|msg)\s+(?:anuppu|pannu|podu)\s+(?<body>.+)$", Opt);
        if (waSend.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppSend,
                Recipient: waSend.Groups["to"].Value.Trim(),
                Body: waSend.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }
        var waOpen = Regex.Match(clean, @"^(?<to>.+?)\s+(?:ku\s+(?:whatsapp|chat)\s+(?:open\s+pannu|thirappu|po)|kitta\s+(?:chat\s+pannu|pesu))$", Opt);
        if (waOpen.Success)
        {
            action = new SkydiveAction(SkydiveIntent.WhatsAppOpen, Recipient: waOpen.Groups["to"].Value.Trim());
            return true;
        }

        // Chrome profile / account SOV
        var profileSov = Regex.Match(clean, @"^(?<profile>.+?)(?:\s+chrome)?\s+(?:profile|account)(?:\s+ah)?\s+(?:open\s+pannu|thirappu|thira|podu|select\s+pannu|ku\s+po)$", Opt);
        if (profileSov.Success && !string.IsNullOrWhiteSpace(profileSov.Groups["profile"].Value))
        {
            action = new SkydiveAction(SkydiveIntent.SignInHelper, Target: "Chrome", Text: profileSov.Groups["profile"].Value.Trim());
            return true;
        }

        // Tanglish user-scoped file search
        var fileFindSov = Regex.Match(clean,
            @"^(?:my\s+)?(?<folder>downloads|documents|desktop)\s+la\s+(?:(?<q>.+?)\s+)?(?:files?\s+)?(?:thed[ua]|kaattu|paaru)$",
            Opt);
        if (fileFindSov.Success)
        {
            string folder = fileFindSov.Groups["folder"].Value.Trim().ToLowerInvariant() switch
            {
                "downloads" => "Downloads",
                "documents" => "Documents",
                _ => "Desktop"
            };
            string q = Regex.Replace(fileFindSov.Groups["q"].Value.Trim(), @"^(?:files?|all)$", "", Opt).Trim();
            action = new SkydiveAction(SkydiveIntent.FindFiles, Target: folder, Text: q);
            return true;
        }

        // Tanglish Guide mode
        var guideSov = Regex.Match(clean, @"^(?<target>.+?)\s+(?:enga\s+irukku|enga\s+iruku|screen\s+la\s+kaattu)$", Opt);
        if (guideSov.Success && !string.IsNullOrWhiteSpace(guideSov.Groups["target"].Value))
        {
            action = new SkydiveAction(SkydiveIntent.HighlightTarget, Target: guideSov.Groups["target"].Value.Trim());
            return true;
        }

        // Email & Calendar
        if (Regex.IsMatch(lower, @"^(?:e?mail|inbox)\s+(?:paaru|check\s+pannu|kaattu)|^unread\s+mail\s+sollu$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.EmailRead);
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:calendar|schedule|meetings?)\s+(?:paaru|kaattu|sollu)|^innaiku\s+(?:enna\s+)?meetings?$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.CalendarRead);
            return true;
        }
        var emailSend = Regex.Match(clean, @"^(?<to>\S+@\S+|\S+)\s+ku\s+e?mail\s+anuppu\s+(?<body>.+)$", Opt);
        if (emailSend.Success)
        {
            action = new SkydiveAction(SkydiveIntent.EmailSend,
                Recipient: emailSend.Groups["to"].Value.Trim().TrimEnd(',', '.'),
                Subject: "Quick note",
                Body: emailSend.Groups["body"].Value.Trim(),
                RequiresConfirmation: true);
            return true;
        }

        // Screen explanation & AI bridge
        if (Regex.IsMatch(lower, @"^(?:screen\s+(?:ah\s+)?(?:paaru|kaattu)|screen\s+la\s+enna\s+irukku|enna\s+(?:error|problem|panra)(?:\s+ithu)?|ithu\s+enna(?:\s+error)?|idhu\s+enna(?:\s+error)?|padichu\s+(?:sollu|kaattu)|explain\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.ExplainScreen, Text: clean);
            return true;
        }
        var askAi = Regex.Match(clean, @"^(?<prov>claude|chatgpt|antigravity|gemini)\s+(?:kitta\s+kelu|ku\s+kelu)\s+(?<text>.+)$", Opt);
        if (askAi.Success)
        {
            action = new SkydiveAction(SkydiveIntent.AskAiProvider,
                Provider: SkydiveParser.NormalizeProvider(askAi.Groups["prov"].Value),
                Text: askAi.Groups["text"].Value.Trim());
            return true;
        }

        // Browser & Screen Tanglish helpers (back, refresh, results, folders, overlay numbers)
        if (lower is "pinnadi po" or "back po" or "page back po")
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "back");
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:page\s+)?refresh\s+pannu$|^reload\s+pannu$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "refresh");
            return true;
        }
        var resSov = Regex.Match(lower, @"^(?<ord>first|1st|second|2nd|third|3rd|fourth|4th|fifth|5th|\d{1,2})\s+result(?:\s+ah)?\s+(?:open\s+pannu|click\s+pannu|thira)$", Opt);
        if (resSov.Success)
        {
            int idx = SkydiveOrchestrator.ChoiceIndex(resSov.Groups["ord"].Value);
            if (idx >= 0) { action = new SkydiveAction(SkydiveIntent.BrowserControl, Target: "open_result", Amount: idx + 1); return true; }
        }
        if (Regex.IsMatch(lower, @"^numbers\s+(?:kaattu|podu|show\s+pannu)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: "numbers");
            return true;
        }
        var folderSov = Regex.Match(lower, @"^(?<f>downloads|documents|desktop|pictures|videos)(?:\s+folder)?\s+(?:open\s+pannu|thira|kaattu)$", Opt);
        if (folderSov.Success)
        {
            string f = folderSov.Groups["f"].Value.ToLowerInvariant() switch
            {
                "downloads" => "Downloads", "documents" => "Documents", "pictures" => "Pictures", "videos" => "Videos", _ => "Desktop"
            };
            action = new SkydiveAction(SkydiveIntent.FileAction, Target: "open_folder", Text: f);
            return true;
        }
        var urlSov = Regex.Match(clean, @"^(?<site>[a-z0-9.-]+\.[a-z]{2,}(?:/[^\s]*)?)(?:\s+website)?\s+(?:open\s+pannu|thira)$", Opt);
        if (urlSov.Success && BrowserControlService.ResolveKnownWebsiteUrl(urlSov.Groups["site"].Value) is { } sovUrl)
        {
            action = new SkydiveAction(SkydiveIntent.OpenUrl, Target: sovUrl);
            return true;
        }

        // Click & Scroll & Web Search
        var clickMatch = Regex.Match(clean, @"^(?<target>.+?)(?:\s+button)?(?:\s+ah)?\s+(?:click\s+pannu|press\s+pannu|amukku|select\s+pannu)$", Opt);
        if (clickMatch.Success)
        {
            string target = clickMatch.Groups["target"].Value.Trim();
            if (target.Length > 0) { action = new SkydiveAction(SkydiveIntent.ClickTarget, Target: target, Text: "left"); return true; }
        }
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?keezha\s+(?:scroll\s+pannu|po|thallu)|^scroll\s+(?:down\s+pannu|keezha)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.Scroll, Amount: -360);
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?mela\s+(?:scroll\s+pannu|po|thallu)|^scroll\s+(?:up\s+pannu|mela)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.Scroll, Amount: 360);
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?left\s+(?:scroll\s+pannu|po)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.Scroll, Target: "left", Amount: -360);
            return true;
        }
        if (Regex.IsMatch(lower, @"^(?:konjam\s+)?right\s+(?:scroll\s+pannu|po)$", Opt))
        {
            action = new SkydiveAction(SkydiveIntent.Scroll, Target: "right", Amount: 360);
            return true;
        }
        var searchMatch = Regex.Match(clean,
            @"^(?:(?<eng>google|chrome|youtube|github|wikipedia|bing|amazon|flipkart|browser)\s+la\s+)?(?<q>.+?)\s+(?:(?<eng2>google|chrome|youtube|github|wikipedia|bing|amazon|flipkart|browser)\s+la\s+)?(?:search\s+pannu|thed[ua])$|^(?:(?<eng>google|chrome|youtube|github|wikipedia|bing|amazon|flipkart|browser)\s+la\s+)search\s+pannu\s+(?<q>.+)$",
            Opt);
        if (searchMatch.Success)
        {
            string q = searchMatch.Groups["q"].Value.Trim();
            string eng = (searchMatch.Groups["eng"].Success ? searchMatch.Groups["eng"].Value : searchMatch.Groups["eng2"].Value).Trim().ToLowerInvariant();
            if (q.Length > 0)
            {
                string tgt = eng switch
                {
                    "youtube" => "YouTube",
                    "github" => "GitHub",
                    "wikipedia" => "Wikipedia",
                    "bing" => "Bing",
                    "amazon" => "Amazon",
                    "flipkart" => "Flipkart",
                    _ => ""
                };
                action = new SkydiveAction(
                    SkydiveIntent.WebSearch,
                    Target: tgt,
                    Text: q,
                    Provider: eng == "chrome" ? "Chrome" : "");
                return true;
            }
        }

        var drawTanglish = Regex.Match(clean,
            @"^(?<shape>house|veedu|வீடு|வீட்டை|star|natchathiram|நட்சத்திரம்|circle|vattam|வட்டம்|square|sathuram|சதுரம்|rectangle|sevvagam|செவ்வகம்|triangle|mukkonam|முக்கோணம்|heart|smiley|tree|maram|மரம்|sun|suriyan|சூரியன்)(?:\s+onnum)?\s+(?:varai|varayum|varayu|varainthu\s+kodu|draw\s+pannu|podu|வரை|வரையவும்)$",
            Opt);
        if (drawTanglish.Success)
        {
            var (subject, color) = PaintDrawer.ParseSubjectAndColor(drawTanglish.Groups["shape"].Value);
            action = new SkydiveAction(SkydiveIntent.PaintDraw, Target: subject, Text: color);
            return true;
        }

        // Close & Switch & Open app SOV/VSO
        var closeSov = Regex.Match(clean, @"^(?<app>.+?)(?:\s+ah)?\s+(?:close\s+pannu|moodu|off\s+pannu|cut\s+pannu)$|^(?:close\s+pannu|moodu)\s+(?<app>.+)$", Opt);
        if (closeSov.Success && SkydiveParser.BuildCloseAction(closeSov.Groups["app"].Value) is { } closeAction)
        {
            action = closeAction;
            return true;
        }
        var switchSov = Regex.Match(clean, @"^(?<app>.+?)\s+(?:ku\s+po|ku\s+maaru|kaattu)$", Opt);
        if (switchSov.Success)
        {
            string app = AppCatalog.NormalizeAppAlias(switchSov.Groups["app"].Value);
            if (app.Length > 0) { action = new SkydiveAction(SkydiveIntent.SwitchWindow, Target: app); return true; }
        }
        var openSov = Regex.Match(clean, @"^(?<app>.+?)(?:\s+ah)?\s+(?:open\s+pannu|thirappu|thira|start\s+pannu)$|^(?:open\s+pannu|thirappu|thira)\s+(?<app>.+)$", Opt);
        if (openSov.Success)
        {
            string app = AppCatalog.NormalizeAppAlias(openSov.Groups["app"].Value);
            if (app.Equals("whatsapp", StringComparison.OrdinalIgnoreCase))
            {
                action = new SkydiveAction(SkydiveIntent.WhatsAppOpen);
                return true;
            }
            if (app.Length > 0) { action = new SkydiveAction(SkydiveIntent.OpenApp, Target: app); return true; }
        }

        // Phonetic short-command safety net for muffled Whisper spellings of media commands
        if (TryPhoneticMediaFallback(lower, out action))
            return true;

        return false;
    }

    private static bool TryPhoneticMediaFallback(string lower, out SkydiveAction? action)
    {
        action = null;
        string[] tokens = SkydivePhonetics.Tokenize(lower);
        if (tokens.Length is < 2 or > 4) return false;

        int songIdx = -1, pauseIdx = -1, nextIdx = -1, prevIdx = -1, playIdx = -1;
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (token is "pannu" or "panno" or "pano") continue;

            int pauseScore = SkydivePhonetics.ScoreWordAgainstSet(token, SkydivePhonetics.PauseVerbs);
            int nextScore = SkydivePhonetics.ScoreWordAgainstSet(token, SkydivePhonetics.NextWords);
            int prevScore = SkydivePhonetics.ScoreWordAgainstSet(token, SkydivePhonetics.PrevWords);
            int playScore = SkydivePhonetics.ScoreWordAgainstSet(token, SkydivePhonetics.PlayVerbs);
            int songScore = SkydivePhonetics.ScoreWordAgainstSet(token, SkydivePhonetics.SongNouns);

            int topAction = Math.Max(Math.Max(pauseScore, nextScore), Math.Max(prevScore, playScore));
            if (topAction >= 80 && topAction >= songScore)
            {
                if (pauseScore == topAction && pauseIdx < 0) pauseIdx = i;
                else if (nextScore == topAction && nextIdx < 0) nextIdx = i;
                else if (prevScore == topAction && prevIdx < 0) prevIdx = i;
                else if (playScore == topAction && playIdx < 0) playIdx = i;
            }
            else if (songScore >= 80 && songIdx < 0)
            {
                songIdx = i;
            }
        }

        if (songIdx < 0) return false;
        if (pauseIdx >= 0 && pauseIdx != songIdx) { action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_pause"); return true; }
        if (nextIdx >= 0 && nextIdx != songIdx) { action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_next"); return true; }
        if (prevIdx >= 0 && prevIdx != songIdx) { action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_prev"); return true; }
        if (playIdx >= 0 && playIdx != songIdx)
        {
            // Keep SOV Tamil slips ("song of play pannu") as media_play, while preserving English VO requests ("play Pradeep Kumar songs") for Spotify search.
            bool onlyGeneric = songIdx < playIdx;
            if (!onlyGeneric)
            {
                onlyGeneric = true;
                for (int k = 0; k < tokens.Length; k++)
                {
                    if (k == playIdx || k == songIdx) continue;
                    if (tokens[k] is not ("pannu" or "panno" or "pano" or "the" or "this" or "that" or "my" or "a"))
                    {
                        onlyGeneric = false;
                        break;
                    }
                }
            }
            if (onlyGeneric)
            {
                action = new SkydiveAction(SkydiveIntent.KeyAction, Target: "media_play");
                return true;
            }
        }
        return false;
    }

    private static string CleanSongTail(string raw) =>
        Regex.Replace(raw.Trim(), @"^(?:the\s+)?(?:pattu|songs?|music)$|\s+(?:pattu|songs?|music)$", "", Opt).Trim();
}
