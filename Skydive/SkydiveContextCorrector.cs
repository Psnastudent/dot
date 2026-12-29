using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

/// <summary>
/// Context-aware command normalizer modeled safely after BUADive's ContextSpeechCorrector:
/// normalizes ASR homophones, hesitations, and misheard app/profile/control names strictly
/// BEFORE the command parser, while never mutating dictated text, message bodies, recipients, or credentials.
/// </summary>
internal static class SkydiveContextCorrector
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex CredentialGuard = new(
        @"\b(?:password|passcode|passkey|api[-_ ]?key|secret|otp|pin\s*code|verification\s*code|cvv|kadavuchol|கடவுச்சொல்)\b",
        Opt);

    private static readonly HashSet<string> ProtectedCommandWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "close", "stop", "play", "pause", "next", "previous", "prev", "skip", "mute",
        "scroll", "down", "up", "click", "tap", "press", "double", "right", "show", "where",
        "highlight", "point", "find", "search", "google", "message", "text", "whatsapp",
        "email", "mail", "send", "draft", "type", "dictate", "write", "ask", "read", "tell",
        "profile", "account", "chrome", "windows", "window", "tab", "button", "switch", "focus",
        "go", "to", "on", "in", "my", "the", "a", "an", "and", "then", "pannu", "podu",
        "niruthu", "moodu", "thirappu", "anuppu", "paaru", "kaattu", "sollu", "kora", "athigam",
        "song", "pattu", "songs", "music", "track", "file", "files", "documents", "downloads"
    };

    /// <summary>Splits at quoted text or message/typing payload markers so payloads are never altered.</summary>
    internal static int ProtectedPayloadStart(string text)
    {
        int earliest = text.Length;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '"' or '“' or '”' or '‘' or '’')
            {
                earliest = Math.Min(earliest, i);
                break;
            }
            if (c == '\'')
            {
                bool prevAlnum = i > 0 && char.IsLetterOrDigit(text[i - 1]);
                bool nextAlnum = i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]);
                if (!(prevAlnum && nextAlnum))
                {
                    earliest = Math.Min(earliest, i);
                    break;
                }
            }
        }

        var marker = Regex.Match(text,
            @"(?:^|\s)(?:saying|that|message|body|type\s+pannu|type|dictate|write|ezhuthu|pannu\s+nu|nu\s+anuppu)\s+", Opt);
        if (marker.Success)
            earliest = Math.Min(earliest, marker.Index + marker.Length);

        var colon = text.IndexOf(':');
        if (colon > 0 && colon + 1 < text.Length)
            earliest = Math.Min(earliest, colon + 1);

        return earliest;
    }

    internal static string Correct(
        string raw,
        IEnumerable<string>? contextCandidates = null,
        bool useFuzzyVocab = true)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string original = Regex.Replace(raw.Trim(), @"\s+", " ");
        if (CredentialGuard.IsMatch(original)) return original;

        int splitAt = ProtectedPayloadStart(original);
        string head = original[..splitAt];
        string tail = original[splitAt..];

        // 1. Strip leading ASR hesitations & pause commas/question marks inside command prefix
        head = Regex.Replace(head, @"[?,]+(?=\s+(?:uh|um|open|launch|close|stop|play|click|scroll|chrome|spotify)\b)", " ", Opt);
        head = Regex.Replace(head,
            @"\b(?<v>open|launch|start|close|stop|play|pause|click|tap|press|switch\s+to|go\s+to|find|highlight|show)(?:\?+\s+|,+\s+(?!\s*(?:open|launch|start|close|stop|play|pause|next|previous|prev|skip|mute|volume|scroll|click|tap|press|type|write|dictate|undo|redo|copy|paste|cut|save|select)\b))",
            "${v} ", Opt);
        head = Regex.Replace(head, @"^(?:(?:uh|um|erm|oh|ok|okay|actually|well)[,\s?!]+)+", "", Opt).TrimStart();
        if (head.Length == 0 && tail.Length == 0) return original;

        // 2. Repair missing space when ASR glues lowercase command verb to uppercase brand ("openChrome" -> "open Chrome")
        head = Regex.Replace(head, @"\b(open|close|play|click|switch|find|ask)(?=[A-Z][a-z])", "$1 ", RegexOptions.CultureInvariant);

        // 3. Built-in homophone normalization on command prefix only (preserve switch verbs properly)
        head = NormalizeHomophones(head);

        // 4. Context vocabulary repair against installed apps, Chrome profiles & visible safe UI labels
        if (useFuzzyVocab && contextCandidates != null && head.Length > 0)
        {
            var vocab = contextCandidates
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Where(v => v.Length is >= 4 and <= 40 && !v.Contains('@') && !v.Any(char.IsDigit))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (vocab.Length > 0)
                head = ApplyContextVocabulary(head, vocab);
        }

        string combined = tail.Length > 0 ? head + tail : head.Trim();
        return Regex.Replace(combined, @"\s+", " ").Trim();
    }

    private static string NormalizeHomophones(string head)
    {
        string work = head;
        // Preserve leading verb when normalizing "close crumb" / "switch to krumm" -> "<verb> Chrome"
        work = Regex.Replace(work, @"\b(?<verb>open|close|switch\s+to|focus|start|launch)\s+(?:crumb|comb|chroom|croam|krumm|krum)\b",
            "${verb} Chrome", Opt);
        work = Regex.Replace(work, @"\b(?:scrawl|crawl|skroll)\s+(?<dir>up|down)\b", "scroll ${dir}", Opt);
        work = Regex.Replace(work, @"\b(?:close|clothes)\s+(?<det>(?:the|this|that)\s+)?top\b", "close ${det}tab", Opt);
        work = Regex.Replace(work, @"\bclothes\s+(?<det>(?:the|this|that)\s+)?window\b", "close ${det}window", Opt);
        work = Regex.Replace(work, @"\b(?:calci|calcy|calculater)\b", "Calculator", Opt);
        work = Regex.Replace(work, @"\bnote\s+pad\b", "Notepad", Opt);
        work = Regex.Replace(work, @"\bsportify\b", "Spotify", Opt);
        work = Regex.Replace(work, @"\bsettins\b", "Settings", Opt);
        work = Regex.Replace(work, @"\bchat\s*g\.?\s*p\.?\s*t\.?\b", "ChatGPT", Opt);
        return work;
    }

    private static string ApplyContextVocabulary(string head, IReadOnlyList<string> vocab)
    {
        var singleWords = vocab.Where(v => !v.Contains(' ')).ToArray();
        if (singleWords.Length == 0) return head;

        return Regex.Replace(head, @"\b[A-Za-z]{4,24}\b", match =>
        {
            string tok = match.Value;
            if (ProtectedCommandWords.Contains(tok)) return tok;

            string? best = null;
            int bestScore = 0;
            bool tied = false;
            foreach (string candidate in singleWords)
            {
                if (candidate.Equals(tok, StringComparison.OrdinalIgnoreCase))
                    return candidate;
                int score = SkydivePhonetics.ScoreNameMatch(candidate, tok);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                    tied = false;
                }
                else if (score == bestScore && score > 0)
                {
                    tied = true;
                }
            }
            return !tied && best != null && bestScore >= 86 ? best : tok;
        });
    }
}
