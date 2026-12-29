using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

/// <summary>Phonetic normalization and Indian-English / Tamil slang word-set repair for local Whisper transcripts.</summary>
internal static class SkydivePhonetics
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static readonly string[] SongNouns =
        ["song", "songs", "songa", "sanga", "songu", "sangu", "pattu", "patu", "paatu", "paattu", "paata", "patta", "paadal", "music", "track", "audio"];

    internal static readonly string[] PlayVerbs =
        ["play", "podu", "podo", "pane", "panne", "thodangu", "resume", "start"];

    internal static readonly string[] PauseVerbs =
        ["niruthu", "nirthu", "stop", "pause", "close", "moodu", "mudu", "cut", "vendam", "pothum", "off", "aaf"];

    internal static readonly string[] NextWords =
        ["adutha", "next", "mathu", "maathu", "vera", "innoru", "skip"];

    internal static readonly string[] PrevWords =
        ["munnadi", "pinnadi", "previous", "prev", "back"];

    private static readonly (string Tamil, string Roman)[] TamilScriptPhrases =
    [
        ("அடுத்த பாட்டு", "adutha pattu"),
        ("அடுத்த பாடல்", "adutha pattu"),
        ("முன்னாடி பாட்டு", "munnadi pattu"),
        ("முந்தைய பாட்டு", "munnadi pattu"),
        ("பாட்டு போடு", "pattu podu"),
        ("பாட்டுப் போடு", "pattu podu"),
        ("பாட்டுபோடு", "pattu podu"),
        ("பட்டு போடு", "pattu podu"),
        ("பாட்டு பிளே பண்ணு", "pattu play pannu"),
        ("பாட்டு நிறுத்து", "pattu niruthu"),
        ("பாட்டினிருத்து", "pattu niruthu"),
        ("பாட்டி நிருத்து", "pattu niruthu"),
        ("பாட்டுநிறுத்து", "pattu niruthu"),
        ("பாடல் போடு", "pattu podu"),
        ("ப்ளே பண்ணு", "play pannu"),
        ("நிறுத்து", "niruthu"),
        ("ஓபன் பண்ணு", "open pannu"),
        ("குரோம் திற", "chrome open pannu"),
        ("குறும் திற", "chrome open pannu"),
        ("குறும் திரை", "chrome open pannu"),
        ("க்ரோம் திற", "chrome open pannu"),
        ("திற", "open pannu"),
        ("மூடு", "close pannu"),
        ("க்ளோஸ் பண்ணு", "close pannu"),
        ("அனுப்பு", "anuppu"),
        ("மெசேஜ்", "message"),
        ("வாட்ஸ்அப்", "whatsapp"),
        ("வால்யூம் குறை", "volume kora"),
        ("சவுண்ட் குறை", "sound kora"),
        ("வால்யூம் அதிகம் பண்ணு", "volume athigam pannu"),
        ("சவுண்ட் ஏத்து", "sound ethu"),
        ("ஸ்கிரீன் பாரு", "screen paaru"),
        ("இது என்ன", "ithu enna")
    ];

    internal static string NormalizeTranscriptPreservingPayload(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        int splitAt = SkydiveContextCorrector.ProtectedPayloadStart(raw);
        if (splitAt >= raw.Length)
            return NormalizeTranscript(raw);
        string head = NormalizeTranscript(raw[..splitAt]);
        string tail = raw[splitAt..];
        if (head.Length == 0) return tail;
        return tail.StartsWith(' ') ? head + tail : head + " " + tail;
    }

    internal static string NormalizeTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string text = Regex.Replace(raw.Trim(), @"\s+", " ");

        foreach (var (tamil, roman) in TamilScriptPhrases)
            if (text.Contains(tamil, StringComparison.Ordinal))
                text = text.Replace(tamil, roman, StringComparison.Ordinal);

        // App & Chrome profile recognition fixes (frequent Indian-English Whisper mishearings)
        text = Regex.Replace(text, @"^(?:wapan|oopan|opan|openin)\s+(?=.+)", "open ", Opt);
        text = Regex.Replace(text, @"\bprofiling\b", "profile in", Opt);
        text = Regex.Replace(text, @"\b(?:propine|profying|profyle|propile|pro\s+file|pro\s+fine|bro\s+file|bro\s+fine)\b", "profile", Opt);
        text = Regex.Replace(text, @"\b(?:accounnt|acount|accnt)\b", "account", Opt);
        text = Regex.Replace(text, @"\b(?:sportify|spot\s+ify|spoti\s+fy|spotifi|spot\s+if\s+i)(?:ah|a)?\b", "spotify", Opt);
        text = Regex.Replace(text, @"\byou\s+tube(?:ah|a)?\b", "youtube", Opt);
        text = Regex.Replace(text, @"\b(?:chat\s+g\s*p\s*t|chat\s+dbt|chat\s+gpd|sad\s+gpt)(?:ah|a)?\b", "chatgpt", Opt);
        text = Regex.Replace(text, @"\banti\s+gravity\b", "antigravity", Opt);
        text = Regex.Replace(text, @"\b(?:claud|clawed|clod)\b", "claude", Opt);
        text = Regex.Replace(text, @"\bjemini\b", "gemini", Opt);
        text = Regex.Replace(text, @"\b(?:whatsap|vatsap|whatsappp)(?:ah|a)?\b", "whatsapp", Opt);
        text = Regex.Replace(text, @"\b(?:chrom(?:aa|a)|krumm|krum|chroom|croam|crumb)\b", "chrome", Opt);
        text = Regex.Replace(text, @"\b(?:scrawl|crawl|skroll)\s+(?<dir>up|down)\b", "scroll ${dir}", Opt);
        text = Regex.Replace(text, @"\b(?<lead>open|launch|start|close|go to|message|msg|chat|on|in|ku)\s+what'?s\s+up\b", "${lead} whatsapp", Opt);
        text = Regex.Replace(text, @"\bwhat'?s\s+up\s+(?<tail>open|close|message|msg|chat|la|ku|anuppu|pannu)\b", "whatsapp ${tail}", Opt);

        // Split common English+Tamil fused Whisper tokens ("playpane", "pe pane", "openpan", "stoppane")
        text = Regex.Replace(text, @"\b(?:play|pe|pay|pla)\s*(?:pann?u|pane|panne|panu|pan|pen|pennu|panna|panno|pano)\b", "play pannu", Opt);
        text = Regex.Replace(text, @"\b(?<verb>open|close|stop|pause|mute|click|press|send|type|scroll|search|explain|check|restart|refresh)\s*(?:pann?u|pane|panne|panu|pan|pen|panno|pano)\b", "${verb} pannu", Opt);

        // General Tanglish verb/direction phonetic cleanup
        text = Regex.Replace(text, @"\bnext\s+(?:is\s+)?(?:ang\s*po|angpo|sang\s*po|sangpo|song\s*po|song\s*podu)\b", "next song podu", Opt);
        text = Regex.Replace(text, @"\b(?:s[aã]o\s*nde?|sao\s*nd[ae]?|sound(?:u|a|e)?|satham)\s+(?:ah\s+)?(?:kore|korai|kora|kurai|kura)\b", "sound kora", Opt);
        text = Regex.Replace(text, @"\b(?:panno|pano|pannunga|pannuda|panu)\b", "pannu", Opt);
        text = Regex.Replace(text, @"\b(?:podo|podunga|poduda|podu da)\b", m => m.Value.Contains("da", StringComparison.OrdinalIgnoreCase) ? "podu da" : "podu", Opt);
        text = Regex.Replace(text, @"\b(?:niruthunga|nirthu|neruthu|nerothu|nerutthu|nurutthu|naruthu|neeruthu|nirothu)\b", "niruthu", Opt);
        text = Regex.Replace(text, @"\b(?:aduthu|adhutha|aduthe|adutta|adutha)\b", "adutha", Opt);
        text = Regex.Replace(text, @"\b(?:munnadi|munadi|munnadhi|munthaya)\b", "munnadi", Opt);
        text = Regex.Replace(text, @"\b(?:pinnadi|pinadi|pinnadhi)\b", "pinnadi", Opt);
        text = Regex.Replace(text, @"\b(?:anuppunga|anupu)\b", "anuppu", Opt);
        text = Regex.Replace(text, @"\b(?:moodunga|mudu|mudunga)\b", "moodu", Opt);
        text = Regex.Replace(text, @"\b(?:thirappunga|thirapu|therappu)\b", "thirappu", Opt);
        text = Regex.Replace(text, @"\b(?:paarunga|parunga|paru)\b", "paaru", Opt);
        text = Regex.Replace(text, @"\b(?:kaattunga|kaatu|kattu)\b", "kaattu", Opt);
        text = Regex.Replace(text, @"\b(?:sollunga|solu)\b", "sollu", Opt);
        text = Regex.Replace(text, @"\b(?:korai|kurai)\b", "kora", Opt);
        text = Regex.Replace(text, @"\b(?:adhigam|athikam|jasthi|jasti|jaasthi)\b", "athigam", Opt);
        text = Regex.Replace(text, @"\b(?:yeththu|yethu)\b", "ethu", Opt);
        text = Regex.Replace(text, @"\b(?:keezha|keela|keelay)\b", "keezha", Opt);
        text = Regex.Replace(text, @"\b(?:mela|maela|melay)\b", "mela", Opt);
        text = Regex.Replace(text, @"\btallu\b", "thallu", Opt);
        text = Regex.Replace(text, @"\b(?:vendam|venam|vena|vendaa)\b", m => m.Value.Equals("vena", StringComparison.OrdinalIgnoreCase) ? "vena" : "vendam", Opt);

        // Tamil song words & attached accusative suffixes ("Patu", "Paattu", "Songa", "Sanga" near command verbs)
        text = Regex.Replace(text, @"\b(?:paattu|paatu|pattu|patu|patta|paata|paataa|pataa)\b", "pattu", Opt);
        text = Regex.Replace(text, @"\b(?:part\s+(?:two|to|2)|batu|patto)\b(?=\s+(?:podu|pannu|niruthu|mathu|play|pause|stop|skip|change))", "pattu", Opt);
        text = Regex.Replace(text, @"(?<=\b(?:adutha|munnadi|pinnadi|innoru|vera)\s)\b(?:part\s+(?:two|to|2)|batu|patto)\b", "pattu", Opt);
        text = Regex.Replace(text, @"\b(?:song-?(?:ah|a)|songa|songu|songs-?(?:ah|a))\b", "song", Opt);
        text = Regex.Replace(text, @"\b(?:sanga|sangu|sangaa)\b(?=\s+(?:play|podu|pannu|pane|stop|pause|niruthu|mathu|close|skip|change)\b)", "song", Opt);
        text = Regex.Replace(text, @"(?<=\b(?:adutha|munnadi|pinnadi|innoru|vera|play|next|previous|skip|stop|pause)\s)\b(?:sanga|sangu|sangaa)\b", "song", Opt);

        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    internal static int ScoreWordAgainstSet(string token, string[] words)
    {
        if (string.IsNullOrWhiteSpace(token)) return 0;
        string clean = token.Trim();
        int best = 0;
        foreach (string w in words)
        {
            int s = ScoreTokenPair(w, clean);
            if (s > best) best = s;
            if (best == 100) break;
        }
        return best;
    }

    internal static int ScoreNameMatch(string candidate, string query)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(query)) return 0;
        string cTrim = candidate.Trim();
        string qTrim = query.Trim();
        if (cTrim.Equals(qTrim, StringComparison.OrdinalIgnoreCase)) return 100;

        int tokenScore = UiInspector.FuzzyTokenScore(cTrim, qTrim);
        if (tokenScore >= 85) return tokenScore;

        string[] qTokens = Tokenize(qTrim);
        string[] cTokens = Tokenize(cTrim);
        if (qTokens.Length == 0 || cTokens.Length == 0) return tokenScore;

        int softHits = 0;
        int similarityTotal = 0;
        foreach (string qt in qTokens)
        {
            int bestToken = 0;
            foreach (string ct in cTokens)
            {
                int pairScore = ScoreTokenPair(ct, qt);
                if (pairScore > bestToken) bestToken = pairScore;
            }
            if (bestToken >= 72) softHits++;
            similarityTotal += bestToken;
        }

        int avgToken = similarityTotal / qTokens.Length;
        int fullPhrase = ScoreTokenPair(string.Concat(cTokens), string.Concat(qTokens));
        int combined = softHits == qTokens.Length ? Math.Max(avgToken, fullPhrase) : Math.Max(fullPhrase, avgToken / 2);
        return Math.Max(tokenScore, combined);
    }

    private static int ScoreTokenPair(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return 100;
        string ka = PhoneticKey(a, softLabial: false);
        string kb = PhoneticKey(b, softLabial: false);
        if (ka.Length >= 3 && ka == kb) return 95;

        string sa = PhoneticKey(a, softLabial: true);
        string sb = PhoneticKey(b, softLabial: true);
        if (sa.Length >= 4 && sa == sb) return 88;

        int maxLen = Math.Max(sa.Length, sb.Length);
        if (maxLen < 3) return 0;
        int dist = EditDistance(sa, sb);
        int ratio = ((maxLen - dist) * 100) / maxLen;
        return dist <= (maxLen >= 7 ? 2 : 1) ? Math.Max(ratio, 78) : ratio;
    }

    internal static string PhoneticKey(string word, bool softLabial = false)
    {
        string s = word.ToLowerInvariant().Trim();
        s = Regex.Replace(s, @"[^a-z]", "");
        if (s.Length == 0) return "";

        s = s.Replace("th", "d", StringComparison.Ordinal)
             .Replace("dh", "d", StringComparison.Ordinal)
             .Replace("bh", "b", StringComparison.Ordinal)
             .Replace("ph", "p", StringComparison.Ordinal)
             .Replace("kh", "k", StringComparison.Ordinal)
             .Replace("gh", "g", StringComparison.Ordinal)
             .Replace("sh", "s", StringComparison.Ordinal)
             .Replace("ch", "s", StringComparison.Ordinal)
             .Replace("zh", "l", StringComparison.Ordinal)
             .Replace("qu", "k", StringComparison.Ordinal)
             .Replace("w", "v", StringComparison.Ordinal)
             .Replace("y", "i", StringComparison.Ordinal)
             .Replace("z", "s", StringComparison.Ordinal);

        if (softLabial)
        {
            s = s.Replace('b', 'v')
                 .Replace('t', 'd')
                 .Replace('m', 'n');
        }

        s = s.Replace("ee", "i", StringComparison.Ordinal)
             .Replace("oo", "u", StringComparison.Ordinal);
        if (s.EndsWith('h') && s.Length > 3) s = s[..^1];

        var sb = new StringBuilder(s.Length);
        char prev = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != prev) sb.Append(c);
            prev = c;
        }
        return sb.ToString();
    }

    internal static string[] Tokenize(string s) =>
        s.ToLowerInvariant().Split([' ', ',', '.', '-', '_', ':', '"', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    private static int EditDistance(string a, string b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) dp[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
            }
        }
        return dp[a.Length, b.Length];
    }
}
