using System;
using System.Linq;
using Dot.Assistant;
using Dot.Skydive;

internal static class ConversationChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Conversation: " + reason);
        }

        var chat = new LocalConversation();
        const ConversationLanguage auto = ConversationLanguage.Auto;
        string hi = "வணக்கம், நீங்கள் எப்படி இருக்கிறீர்கள்?";
        var reply = chat.QuickReply(hi, auto);
        Check(reply?.Contains("நல்லா") == true, "Tamil greeting needs no model");
        chat.Remember(hi, reply!, auto);
        Check(chat.Language("why?", auto) == ConversationLanguage.Tamil, "short question keeps language");
        Check(chat.Language("Can we switch to English?", auto) == ConversationLanguage.English, "switch to English");
        Check(chat.Language("tamil la pesu", auto) == ConversationLanguage.Tamil, "request spoken Tamil");
        Check(chat.Language("Tanglish la sollu", auto) == ConversationLanguage.Tanglish, "request Tanglish");
        Check(chat.Language("How do I open Chrome?", auto) == ConversationLanguage.English, "new English question");
        Check(chat.Language("எப்படி?", ConversationLanguage.Tanglish) == ConversationLanguage.Tanglish, "fixed output script");
        Check(chat.QuickReply("vanakkam, epdi iruka?", auto)?.Contains("Nalla") == true, "casual Tanglish");
        Check(chat.QuickReply("Hello, how do rainbows form?", auto) == null, "never swallow a question after hello");
        Check(chat.QuickReply("open chrome", auto) == null, "no side effects");
        chat.Remember("naalaiku exam irukku", "Enna subject?", auto);
        Check(chat.Language("physics", auto) == ConversationLanguage.Tanglish, "one-word answer keeps language");
        for (int i = 0; i < 8; i++) chat.Remember("Question " + i, "Answer " + i, auto);
        var turns = chat.Turns("new question");
        Check(turns.Count <= 9 && turns.Count % 2 == 1 && turns[^1] == ("user", "new question") &&
            turns[0].Role == "user" && turns[^2] == ("assistant", "Answer 7") && !turns.Any(t => t.Content == hi),
            "bounded completed pairs only");
        chat.Remember(new string('x', 800), new string('y', 2200), auto);
        Check(chat.Turns("next").Count == 1, "oversized context dropped in pairs");
        Check(WhisperSpeechEngine.ConversationLanguageCode(ConversationLanguage.Tamil) == "ta" &&
            WhisperSpeechEngine.ConversationLanguageCode(ConversationLanguage.English) == "en",
            "force requested speech language");
        Check(WhisperSpeechEngine.IsEnglishOnlyModel(WhisperSpeechEngine.ConversationModel(ConversationLanguage.English, SkydiveSettings.DefaultWhisperModel)) &&
            !WhisperSpeechEngine.IsEnglishOnlyModel(WhisperSpeechEngine.ConversationModel(auto, SkydiveSettings.DefaultWhisperModel)),
            "conversation can use Tamil without changing commands");
        Console.WriteLine("PASS local Tamil, Tanglish, English, short follow-ups and bounded session context");
    }
}
