using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static Dot.Assistant.ConversationLanguage;

namespace Dot.Assistant;

internal enum ConversationLanguage { Auto, Tamil, Tanglish, English }

/// <summary>One in-memory dialogue. No tools, command parsing, persistence or remote providers.</summary>
internal sealed class LocalConversation(int contextLimit = 1800)
{
    private readonly List<(string Role, string Content)> history = [];
    private ConversationLanguage previous = Auto;

    internal void Clear()
    {
        history.Clear();
        previous = Auto;
    }

    internal void Remember(string user, string answer, ConversationLanguage language)
    {
        previous = Language(user, language);
        history.Add(("user", user));
        history.Add(("assistant", answer));
        while (history.Count > 8 || history.Sum(m => m.Content.Length) > contextLimit)
            history.RemoveRange(0, 2);
    }

    internal IReadOnlyList<(string Role, string Content)> RecentTurns() => history.ToList();

    internal List<(string Role, string Content)> Turns(string user)
    {
        var turns = history.ToList();
        int budget = Math.Min(4200 - user.Length, contextLimit);
        // Tamil script takes more tokens per character on the small local model.
        if (HasTamil(user) || previous == Tamil) budget = Math.Min(budget, 1250 - user.Length);
        while (turns.Count > 0 && turns.Sum(m => m.Content.Length) > budget) turns.RemoveRange(0, 2);
        turns.Add(("user", user));
        return turns;
    }

    private static bool HasTamil(string value) => value.Any(c => c is >= '\u0b80' and <= '\u0bff');
    private static string Words(string value) =>
        Regex.Replace(value.Replace('’', '\'').Trim().ToLowerInvariant(), @"[.,?!…\s]+", " ").Trim();

    internal ConversationLanguage Language(string user, ConversationLanguage preference)
    {
        if (preference != Auto) return preference;
        string line = Words(user);
        if (Regex.IsMatch(line, @"\b(in|to|speak|use) english\b|\benglish (la|le)\b|ஆங்கிலத்தில்")) return English;
        if (Regex.IsMatch(line, @"\b(in|to|speak|use) tanglish\b|\btanglish (la|le)\b|தங்கிலிஷ்")) return Tanglish;
        if (HasTamil(user) || Regex.IsMatch(line, @"\b(in|to|speak|use) tamil\b|\btamil ?(la|le)\b")) return Tamil;
        if (Regex.IsMatch(line, @"\b(vanakkam|vanakam|epp?adi|epdi|irukk?a|irukken|irukku|enna|nalla|nallaah|sollu|sollunga|pesu|pesalaam|pannu|venum|romba|konjam|innum|padikka|naalaiku|naalaikku|nalaiku|enakku|panra|saptiya|nandri|seri|machan|mudiyala|aama|venam|illai|thoonga)\b")) return Tanglish;
        if (previous != Auto && (line.Split(' ').Length <= 2 || line is "tell me more" or "one more example" or
            "make it shorter" or "say that again" or "what about that" or "can you give me an example" or
            "can you explain that" or "can you make it simpler" or "how does that work"))
            return previous;
        return line.All(c => c < 128 || !char.IsLetter(c)) ? English : Auto;
    }

    internal string Instructions(string user, ConversationLanguage preference)
    {
        string style = Language(user, preference) switch
        {
            Tamil => "பேசுற மாதிரி எளிய தமிழில் பதில் சொல்லுங்க. Write in Tamil script. Example: சரி, கொஞ்சம் கொஞ்சமா ஆரம்பிக்கலாம். எங்க சிரமமா இருக்கு?",
            Tanglish => "Reply in Tanglish, everyday spoken Tamil written only in English letters. Example: Seri, konjam konjama aarambikalaam. Edhu kashtama irukku?",
            English => "Use conversational English.",
            _ => "Use the user's language."
        };
        return " Sound warm and natural when read aloud. Answer directly in one or two short sentences unless asked for detail. " +
            "Use recent turns for follow-ups. Skip repeated greetings and filler. If the user's meaning is unclear, ask one short question. " + style;
    }

    // Common conversational turns have an immediate reply even with Ollama cold.
    // Whole-phrase matches keep a greeting before a real question from swallowing it.
    internal string? QuickReply(string user, ConversationLanguage preference, Action<string>? tamilPronunciation = null)
    {
        string line = Words(user);
        string Say(string tamil, string tanglish, string english)
        {
            var language = Language(user, preference);
            if (language == Tanglish)
                tamilPronunciation?.Invoke(tamil.Replace("தமிழ்ல பேசலாம்", "தங்கிலிஷ்ல பேசலாம்", StringComparison.Ordinal));
            return language switch { Tamil => tamil, Tanglish => tanglish, _ => english };
        }

        if (line is "தமிழில் பேசு" or "தமிழ்ல பேசு" or "தமிழ்ல பேசுங்க" or "தமிழ்ல பேசலாமா" ||
            Regex.IsMatch(line, @"^(?:(?:(?:can you |could you )?speak (?:in )?|switch to )(?:english|tamil|tanglish)|(?:tamil|english|tanglish) la (?:pesu|pesunga|pesalama))$"))
            return Say("சரி, தமிழ்ல பேசலாம். என்ன பேசணும்?", "Seri, Tanglish la pesalaam. Enna pesanum?", "Sure, let's talk in English. What's on your mind?");

        if (line is "hey" or "hi" or "hello" or "hi dot" or "hey dot" or "hello dot" or "வணக்கம்" or "வணக்கம் டாட்" or "vanakkam" or "vanakam")
            return history.Count == 0
                ? Say("வணக்கம்! இன்னைக்கு உங்க நாள் எப்படி போகுது?", "Vanakkam! Innaikku unga naal epdi pogudhu?", "Hey! How's your day going?")
                : Say("சொல்லுங்க, கேக்குறேன்.", "Sollunga, kekkuren.", "I'm here. What's on your mind?");

        if (Regex.IsMatch(line, @"^(?:(?:hi|hello|hey|வணக்கம்|வடக்கம்|vanakkam|vanakam) )?(?:dot |நீங்க |நீங்கள் |நீ |neenga |nee )?(?:how are you(?: doing)?|எப்படி (?:இருக்கிறீர்கள்|இருக்கீங்க|இருக்கிறாய்|இருக்க|இருக்கீங்கன்னு)|(?:epp?adi|epdi) irukk?(?:a|inga|eenga))$"))
            return Say("நல்லா இருக்கேன்! நீங்க எப்படி இருக்கீங்க?", "Nalla irukken! Neenga epdi irukeenga?", "I'm doing well, thanks! How are you?");

        if (line is "நல்லா இருக்கேன்" or "நான் நல்லா இருக்கேன்" or "nalla irukken" or "nalla iruken" or "i'm good" or "i am good" or "i'm fine")
            return Say("கேட்கவே சந்தோஷமா இருக்கு! இன்னைக்கு என்ன பண்ணப் போறீங்க?", "Santhosham! Innaikku enna panna poreenga?", "Glad to hear it! What are you up to today?");
        if (line is "நன்றி" or "ரொம்ப நன்றி" or "nandri" or "romba nandri" or "thanks" or "thank you" or "thanks dot")
            return Say("சந்தோஷம்!", "Sandhosham!", "Anytime!");
        if (line is "good morning" or "காலை வணக்கம்" or "kaalai vanakkam")
            return Say("காலை வணக்கம்! இன்னைக்கு எங்கிருந்து ஆரம்பிக்கலாம்?", "Kaalai vanakkam! Innaikku edhula aarambikalaam?", "Morning! What would you like to start with?");
        if (line is "good night" or "goodnight" or "இனிய இரவு" or "நான் தூங்கப் போறேன்" or "thoonga poren")
            return Say("நல்லா தூங்குங்க. நாளைக்குப் பேசலாம்!", "Nalla thoongunga. Naalaikku pesalaam!", "Sleep well. Talk to you tomorrow!");
        if (line is "உன் பெயர் என்ன" or "உங்க பேரு என்ன" or "un peru enna" or "what's your name" or "who are you")
            return Say("என் பேரு டாட். உங்க கணினியிலேயே வேலை செய்யுற உதவியாளர் நான்.", "En peru Dot. Unga laptop la irukkura assistant.", "I'm Dot, your local desktop assistant.");
        if (line is "ஒரு மாதிரி இருக்கு" or "மனசு சரியில்ல" or "எனக்கு கவலையா இருக்கு" or "romba stress ah irukku" or "i'm stressed" or "i'm feeling down")
            return Say("நான் கேக்குறேன். எது உங்களை அதிகமா கவலைப்படுத்துது?", "Naan kekkuren. Edhu ungala romba kashtapaduthudhu?", "I'm listening. What's weighing on you most?");
        // A short answer is meaningful only immediately after our own offer.
        // Keep the whole exchange conversational. No timer or task is created.
        const string focusTamil = "சின்னதா ஒரு வழி சொல்லட்டுமா?";
        const string focusTanglish = "Chinnadha oru vazhi sollattuma?";
        const string focusEnglish = "Want a quick idea to help you get started?";
        if (line is "i can't focus" or "i cant focus" or "i can't concentrate" or "கவனம் செலுத்த முடியல" or
            "என்னால கவனம் செலுத்த முடியல" or "focus panna mudiyala" or "padikka mudiyala")
            return Say(focusTamil, focusTanglish, focusEnglish);
        if (history.Count >= 2 && history[^1].Content is focusTamil or focusTanglish or focusEnglish)
        {
            if (line is "yes" or "yes please" or "sure" or "okay" or "சரி" or "ஆமா" or "சொல்லுங்க" or "aama" or "seri" or "sollu")
                return Say("ஒரே ஒரு சின்ன வேலையைத் தேர்ந்தெடுங்க. அடுத்த அஞ்சு நிமிஷம் அதை மட்டும் செய்து பாருங்க.",
                    "Oru chinna velaiya eduthukkonga. Adutha anju nimisham adha mattum senju paarunga.",
                    "Pick one small thing you can start right now. Give it just five minutes.");
            if (line is "no" or "no thanks" or "வேணாம்" or "வேண்டாம்" or "venam" or "illai")
                return Say("சரி, பரவாயில்ல.", "Seri, paravailla.", "Okay, no pressure.");
        }
        if (history.Count > 0 && line is "திரும்ப சொல்லு" or "மறுபடியும் சொல்லுங்க" or "thirumba sollu" or "repeat that" or "say that again")
            return history[^1].Content;
        return null;
    }

    internal async Task<string> ReplyAsync(LocalAi ai, string model, string user, ConversationLanguage language, CancellationToken ct,
        IProgress<string>? progress = null, string memory = "")
    {
        string system = "You are Dot, an offline conversation partner. Reply only in plain text. You cannot see the screen, run tools or perform actions. Never claim you did." +
            Instructions(user, language) + memory;
        string response = await ai.ChatAsync(model, system, Turns(user), ct, progress, maxReplyTokens: 192).ConfigureAwait(false);
        return response.Trim();
    }
}
