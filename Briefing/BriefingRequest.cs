using System.Text.RegularExpressions;

namespace Dot.Briefing;

internal enum BriefingTopic { Overview, Computer, Today, Notifications }

internal static class BriefingRequest
{
    // Only a complete, standalone request can open a local panel. Never extract
    // a phrase from a reminder, workflow, quoted prompt or provider question.
    internal static BriefingTopic? Match(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 160 ||
            Regex.IsMatch(input, @"[\p{Cc}\p{Zl}\p{Zp}]")) return null;

        string text = Regex.Replace(input, @"\s+", " ").Trim().TrimEnd('.', '?', '!', '…').TrimEnd()
            .Replace('’', '\'').ToLowerInvariant();
        text = Regex.Replace(text, @"^(?:(?:hey dot|dot|ஹே டாட்|டாட்)[ ,!]+)?(?:(?:can|could|would) you )?(?:(?:please|தயவுசெய்து)[ ,]+)?", "");
        text = Regex.Replace(text, @"[ ,]+please$", "");
        text = Regex.Replace(text, @"^(?:show (?:me )?|give me |tell me )", "");

        return text switch
        {
            "local briefing" or "my local briefing" or "pc briefing" or "my pc briefing" or
            "என் கணினிச் சுருக்கத்தைக் காட்டு" or "லோக்கல் பிரீஃபிங் காட்டு" or
            "local briefing kaatu" or "local briefing sollu" or "local briefing காட்டு"
                => BriefingTopic.Overview,

            "pc status" or "my pc status" or "my laptop status" or "my computer status" or
            "how is my laptop" or "how's my laptop" or "how is my pc" or "how's my pc" or
            "how is my computer" or "how much ram is free" or "how much battery is left" or
            "my cpu usage" or "my ram usage" or "my battery level" or "my disk space" or
            "என் கணினியின் நிலை" or "என் கணினி எப்படி இருக்கு" or "என் லேப்டாப் எப்படி இருக்கு" or
            "en laptop eppadi irukku" or "en laptop epdi iruku" or "pc status sollu" or
            "pc status சொல்லு" or "என் laptop எப்படி இருக்கு"
                => BriefingTopic.Computer,

            "what's on my plate today" or "whats on my plate today" or "what is on my plate today" or
            "my work today" or "today's work" or "what do i have to do today" or
            "இன்று என்ன வேலை" or "இன்றைக்கு என்ன வேலை" or "இன்னைக்கு என்ன வேலை" or
            "inniku enna velai" or "innaiku enna velai" or "inniku enna work" or "இன்னைக்கு என்ன work"
                => BriefingTopic.Today,

            "my notifications" or "windows notifications" or "my windows notifications" or
            "how many notifications do i have" or "any notifications" or
            "என் அறிவிப்புகளைக் காட்டு" or "அறிவிப்புகளை காட்டு" or "எத்தனை அறிவிப்புகள் இருக்கு" or
            "notifications kaatu" or "en notifications kaatu" or "notifications காட்டு"
                => BriefingTopic.Notifications,
            _ => null
        };
    }
}
