using System;
using Dot.Briefing;

namespace Dot;

internal static class BriefingRequestChecks
{
    internal static void Run()
    {
        static void Expect(BriefingTopic? expected, params string[] requests)
        {
            foreach (string request in requests)
                if (BriefingRequest.Match(request) != expected)
                    throw new InvalidOperationException($"Unexpected briefing route for “{request}”.");
        }

        Expect(BriefingTopic.Overview, "my local briefing", "show my PC briefing",
            "Hey Dot, can you please show me my local briefing?", "என் கணினிச் சுருக்கத்தைக் காட்டு",
            "local briefing kaatu", "local briefing காட்டு");
        Expect(BriefingTopic.Computer, "my PC status", "how is my laptop", "how much RAM is free?",
            "  DOT,  show   my PC status, please!  ", "ஹே டாட், என் கணினி எப்படி இருக்கு?",
            "en laptop eppadi irukku", "PC status சொல்லு");
        Expect(BriefingTopic.Today, "what’s on my plate today", "What's on my plate today?",
            "what is on my plate today", "இன்று என்ன வேலை?", "inniku enna velai", "இன்னைக்கு என்ன work");
        Expect(BriefingTopic.Notifications, "show my notifications", "Please show me my Windows notifications.",
            "தயவுசெய்து என் அறிவிப்புகளைக் காட்டு", "notifications kaatu", "notifications காட்டு");

        // Leave the existing workflow, Google, routines and scheduling parsers in charge.
        Expect(null, "check my PC", "show system status", "Hey Dot, please show system status.",
            "my briefing", "show my Google briefing", "today’s agenda", "my tasks", "show my routines",
            "open Notepad then check my PC", "Every weekday at 9 am, show my PC briefing",
            "remind me to show my notifications tomorrow", "my PC status at 5 pm");
        Expect(null, "", " ", "show my", "my PC", "don’t show my notifications",
            "ask Gemini show my notifications", "tell me about my PC status", "send my notifications",
            "my PC status and open Chrome", "show my notifications then delete them",
            "இன்று என்ன வேலை அப்புறம் மின்னஞ்சல் அனுப்பு", "notifications kaatu then open Chrome",
            "show my notifications\nopen Chrome", "my PC\nstatus", "my PC\u2028status",
            "my PC status" + new string(' ', 160));
        Console.WriteLine("PASS standalone English, Tamil and Tanglish briefing routes and command boundaries");
    }
}
