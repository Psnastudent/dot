using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

// Exercise both input paths with synthetic transcripts and an in-memory Ollama.
internal static class ConversationRoutingChecks
{
    internal static void Run(string testRoot)
    {
        string root = Path.Combine(testRoot, "Conversation");
        var prefs = Preferences.Load(root, new FakeSecretStore());
        prefs.Model = "fixture";
        prefs.PrivateMode = true;
        prefs.Skydive.AllowDesktopControl = false;
        prefs.Skydive.Contacts["Sam"] = "+1 555 0101";
        var model = new FakeModel();
        using var ai = new LocalAi(model);
        using var voice = new Voice(_ => throw new Exception("Unexpected microphone"), _ => throw new Exception("Unexpected speaker"));
        using var http = new HttpClient(new GoogleWriteChecks.FakeGoogle());
        var google = new GoogleService(root, http, _ => throw new Exception("Unexpected browser"), prefs.Secrets);
        var audit = new List<string>();
        using var engine = new SkydiveOrchestrator(prefs, ai, voice, google, audit.Add, () => throw new Exception("Unexpected Google setup"));
        var replies = new List<string>();
        engine.LogEntry += (role, text) => { if (role == "Skydive") replies.Add(text); };
        void Hear(string text) => Finish(engine.SimulateUtteranceAsync(text));

        Check(!engine.ConversationMode, "command mode remains the default");
        var topics = new List<Briefing.BriefingTopic>();
        engine.PresentBriefing = (topic, _) => { topics.Add(topic); return Task.FromResult(true); };
        Finish(engine.RunTypedCommandAsync("show my PC briefing"));
        Check(engine.SetConversation(true, ConversationLanguage.Auto), "enter local conversation for briefing");
        Hear("pc status sollu");
        engine.LocalAccess = false;
        Hear("show my notifications");
        engine.LocalAccess = true;
        Check(engine.SelectProvider("Claude"), "switch to online provider for negative test");
        Hear("இன்று என்ன வேலை?");
        Check(topics.SequenceEqual([Briefing.BriefingTopic.Overview, Briefing.BriefingTopic.Computer]) &&
            model.Turns.Count == 0 && replies.Count == 0 && engine.PendingAction == null,
            "briefing stays out of providers, chat, action approval and non-local mode");
        Check(engine.SelectProvider("Local") && engine.SetConversation(false, ConversationLanguage.Auto), "restore commands");
        Console.WriteLine("PASS typed and simulated voice briefing routing excludes provider sessions");
        Finish(CheckNaturalPhrasing());
        prefs.Skydive.ContinuousMode = prefs.Skydive.HeadsetInterruption = true;
        prefs.PrivateMode = false;
        Check(!engine.HeadsetChatEnabled, "continuous Commands never uses playback audio as a command");
        Check(engine.SetConversation(true, ConversationLanguage.Auto) && engine.HeadsetChatEnabled, "local chat headset opt-in");
        prefs.PrivateMode = true;
        Check(!engine.HeadsetChatEnabled, "private mode disables headset interruption");
        prefs.PrivateMode = false;
        prefs.VoiceEnabled = false;
        Check(!engine.HeadsetChatEnabled, "mute disables headset interruption");
        prefs.VoiceEnabled = true;
        engine.LocalAccess = false;
        Check(!engine.HeadsetChatEnabled, "leaving local mode invalidates the headset turn");
        engine.LocalAccess = true;
        Check(engine.SelectProvider("Claude") && !engine.HeadsetChatEnabled, "online chat cannot monitor voice replies");
        Check(engine.SelectProvider("Local") && engine.HeadsetChatEnabled, "return to local chat");
        prefs.Skydive.HeadsetInterruption = false;
        Check(!engine.HeadsetChatEnabled, "disabling headset monitoring invalidates a correction");
        Check(SkydiveOrchestrator.IsChatCorrection("இன்னும் கொஞ்சம் எளிமையா சொல்லுங்க") &&
            SkydiveOrchestrator.IsChatCorrection("please explain that another way") &&
            !SkydiveOrchestrator.IsChatCorrection("switch to commands") &&
            !SkydiveOrchestrator.IsChatCorrection("start live notes") &&
            !SkydiveOrchestrator.IsChatCorrection(""), "headset corrections cannot activate a workspace or commands");
        prefs.Skydive.ContinuousMode = false;
        prefs.PrivateMode = true;
        Check(engine.SetConversation(false, ConversationLanguage.Auto), "reset to command mode");
        engine.AskWatchedWindow = (_, _) => throw new Exception("Unexpected Watch question");
        Check(!engine.SetConversation(true, ConversationLanguage.Auto), "cannot take over Watch");
        engine.AskWatchedWindow = null;
        Hear("ask Claude explain gravity");
        var preview = engine.PendingAction;
        Check(preview is { Intent: SkydiveIntent.AskAiProvider, RequiresConfirmation: true } &&
            !engine.SetConversation(true, ConversationLanguage.Auto) && ReferenceEquals(preview, engine.PendingAction),
            "cannot replace a pending approval");
        engine.CancelPending();
        Hear("start dictation");
        Check(engine.InDictationMode && !engine.SetConversation(true, ConversationLanguage.Auto), "cannot interrupt dictation");
        engine.StopAll();

        Check(engine.SetConversation(true, ConversationLanguage.Auto), "enable conversation");
        Check(!engine.PreviewVoice("message Sam").Contains("contact", StringComparison.OrdinalIgnoreCase), "test skips contact matching");
        Hear("வணக்கம்");
        Check(replies.Last().Contains("வணக்கம்") && model.Turns.Count == 0, "Tamil greeting without model startup");
        const string eclipse = "சூரிய கிரகணம் எப்படி ஏற்படுகிறது?";
        const string answer = "நிலவு சூரியனை மறைக்கும்போது சூரிய கிரகணம் ஏற்படும்.";
        model.Reply = answer;
        Finish(engine.RunTypedCommandAsync(eclipse));
        Hear("ஏன்?");
        Check(model.Turns.Last().TakeLast(3).SequenceEqual([eclipse, answer, "ஏன்?"]), "short Tamil follow-up sees the typed turn");
        Check(engine.SetConversation(true, ConversationLanguage.Tanglish), "change reply language");
        Hear("innum simple ah?");
        Check(model.Turns.Last().Contains(eclipse) && model.Turns.Last().Last() == "innum simple ah?", "Tanglish preserves context and spelling");

        // Both the input and the model's JSON would normally generate an external preview.
        model.Reply = """{"intent":"web_search","text":"synthetic"}""";
        Hear("ask Claude explain gravity");
        Check(engine.PendingAction == null && replies.Last() == model.Reply, "conversation input and JSON reply are inert");
        int requests = model.Turns.Count;
        Hear("நிறுத்து.");
        Check(engine.ConversationMode && engine.ReplyLanguage == ConversationLanguage.Tanglish &&
            model.Turns.Count == requests && engine.State == SkydiveState.Idle, "Tamil stop preserves chosen mode");
        model.Reply = "Synthetic answer";
        Hear("How does a compass work?");
        Check(model.Turns.Last().Length == 1, "stop forgets earlier turns");

        // Hold one reply across Clear with a second utterance queued behind it.
        model.Reply = "Discard this answer";
        model.Delay = true;
        var running = engine.RunTypedCommandAsync("Explain a violet spiral.");
        try
        {
            Finish(model.Started.Task);
            var queued = engine.SimulateUtteranceAsync("search google for synthetic queued question");
            Check(!engine.SetConversation(false, ConversationLanguage.English), "cannot switch in flight");
            requests = model.Turns.Count;
            engine.ResetConversation();
            model.Release.TrySetResult();
            Finish(Task.WhenAll(running, queued));
            Check(model.Cancelled && !replies.Contains(model.Reply) && engine.PendingAction == null &&
                model.Turns.Count == requests && engine.ConversationMode, "clear invalidates running and queued turns");
        }
        finally { model.Release.TrySetResult(); }

        model.Reply = "A new conversation";
        Hear("Where do robins nest?");
        Check(model.Turns.Last().Length == 1, "clear starts with empty history");

        // Cancelling only the current turn cancels the delayed request and discards its late reply,
        // while retaining the existing conversation history for follow-up questions.
        model.ResetGate("Late reply from interrupted turn", delay: true);
        var interruptedTurn = engine.SimulateUtteranceAsync("What do they eat?");
        try
        {
            Finish(model.Started.Task);
            engine.CancelCurrentTurn();
            model.Release.TrySetResult();
            Finish(interruptedTurn);
            Check(model.Cancelled && !replies.Contains("Late reply from interrupted turn") && engine.ConversationMode,
                "CancelCurrentTurn discards late reply");
        }
        finally { model.Release.TrySetResult(); }
        model.Reply = "Insects and berries";
        Hear("Tell me more.");
        Check(model.Turns.Last().Contains("Where do robins nest?"), "CancelCurrentTurn preserves prior conversation turns");

        // A new typed command interrupts an active prior typed request cleanly.
        model.ResetGate("Stale first typed answer", delay: true);
        var slowFirst = engine.RunTypedCommandAsync("First slow question");
        try
        {
            Finish(model.Started.Task);
            model.Reply = "Fresh typed answer";
            var freshSecond = engine.RunTypedCommandAsync("Second immediate question");
            model.Release.TrySetResult();
            Finish(Task.WhenAll(slowFirst, freshSecond));
            Check(model.Cancelled && !replies.Contains("Stale first typed answer") && replies.Last() == "Fresh typed answer",
                "new typed turn supersedes earlier turn without late status");
        }
        finally { model.Release.TrySetResult(); }

        // StopAll clears AskWatchedWindow synchronously even before dispatcher listeners run.
        engine.AskWatchedWindow = (_, _) => Task.CompletedTask;
        engine.StopAll();
        Check(engine.AskWatchedWindow == null, "StopAll clears AskWatchedWindow synchronously");
        Hear("Where do robins nest?");

        Hear("stop listening");
        Check(engine.ConversationMode && replies.Last() == model.Reply, "English stop stays in conversation");
        Check(engine.SetConversation(false, ConversationLanguage.Auto), "return to commands");
        model.Reply = """{"intent":"chat","reply":"Fresh command context"}""";
        Hear("Explain the life cycle of a robin.");
        Check(model.Turns.Last().SequenceEqual(["Explain the life cycle of a robin."]), "command planner cannot read dialogue");
        Check(!audit.Any(entry => entry.Contains(eclipse) || entry.Contains("violet spiral")), "audit excludes message content");
        Console.WriteLine("PASS bilingual local dialogue, approval isolation, cancellation and history reset");
    }

    private static async Task CheckNaturalPhrasing()
    {
        var spoken = new List<string>();
        var visible = "";
        async Task Stream(string input)
        {
            spoken.Clear();
            var reply = new StreamingReply(new TurnDiagnostics(), text => visible = text,
                text => { spoken.Add(text); return Task.CompletedTask; }, default);
            // Arbitrary network boundaries, even in decimal numbers and code fences.
            foreach (char c in input) reply.Report(c.ToString());
            await reply.CompleteAsync().ConfigureAwait(false);
            Check(visible == input, "speech formatting leaves the on-screen reply unchanged");
        }
        await Stream("Meet with Dr. Devi at 3.15 p.m. today. “Ready yet?”").ConfigureAwait(false);
        Check(spoken.SequenceEqual(["Meet with Dr. Devi at 3.15 p.m. today.", "“Ready yet?”"]), "honorific, time and closing quote");
        await Stream("Take a look at https://example.com/a.b first... சரியா?").ConfigureAwait(false);
        Check(spoken.SequenceEqual(["Take a look at https://example.com/a.b first...", "சரியா?"]), "URLs, ellipses and Tamil punctuation");
        await Stream("Example ```csharp\nDoNotSpeak();\n``` done.").ConfigureAwait(false);
        Check(spoken.Count > 0 && spoken.All(s => !s.Contains("DoNotSpeak")), "never read streamed code fences aloud");
        await Stream(" \n {\"intent\":\"web_search\"}").ConfigureAwait(false);
        Check(spoken.Count == 0, "structured output stays silent even after empty tokens");
    }

    private static void Finish(Task task) => task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Conversation routing failed: " + label);
    }

    private sealed class FakeModel : HttpMessageHandler
    {
        internal readonly List<string[]> Turns = [];
        internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Reply = "";
        internal bool Delay, Cancelled;

        internal void ResetGate(string reply, bool delay)
        {
            Reply = reply;
            Delay = delay;
            Cancelled = false;
            Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == "/api/tags")
                return Json("""{"models":[{"name":"fixture","size":42}]}""");
            Check(request.RequestUri?.AbsolutePath == "/api/chat", "only local Ollama chat");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct).ConfigureAwait(false));
            var messages = body.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            Check(!messages.Any(m => m.TryGetProperty("images", out _)), "no image context");
            Turns.Add(messages.Where(m => m.GetProperty("role").GetString() != "system")
                .Select(m => m.GetProperty("content").GetString()!).ToArray());
            if (Delay)
            {
                Delay = false;
                Started.TrySetResult();
                await Release.Task.ConfigureAwait(false);
                Cancelled = ct.IsCancellationRequested;
            }
            return Json(JsonSerializer.Serialize(new { message = new { content = Reply }, done = true }));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }
}
