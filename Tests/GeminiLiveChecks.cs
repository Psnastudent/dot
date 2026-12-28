using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Core;
using Dot.Google;
using Dot.Skydive;

namespace Dot;

internal static class GeminiLiveChecks
{
    internal static void Run()
    {
        Task.Run(TestAsync).GetAwaiter().GetResult();
        CheckProviderFallbackAndSummary();
    }

    private static async Task TestAsync()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Gemini Live check failed: " + reason);
        }

        const string ready = """{"setupComplete":{}}""";
        const string audio = """{"serverContent":{"modelTurn":{"parts":[{"inlineData":{"mimeType":"audio/pcm;rate=24000","data":"AQIDBA=="}}]},"outputTranscription":{"text":"வணக்கம்"}}}""";
        const string done = """{"serverContent":{"turnComplete":true}}""";
        var samples = Enumerable.Range(0, 32320).Select(i => (byte)(i % 255)).ToArray();
        var received = new List<byte>();
        var transcript = new StringBuilder();
        using var ws = new FixtureSocket(ready, audio, audio, done);
        await GeminiLive.ExchangeAsync(ws, samples, bytes => received.AddRange(bytes), s => transcript.Append(s), default);
        Check(ws.WrittenAtFirstReceive == 1, "wait for setup before audio");
        var setup = ws.Written[0].GetProperty("setup");
        Check(setup.GetProperty("model").GetString() == "models/" + GeminiLive.Model &&
            !setup.TryGetProperty("tools", out _) && setup.TryGetProperty("outputAudioTranscription", out _) &&
            setup.GetProperty("realtimeInputConfig").GetProperty("automaticActivityDetection").GetProperty("disabled").GetBoolean(),
            "audio-only manual turn boundaries");
        var body = ws.Written.Skip(1).Select(item => item.GetProperty("realtimeInput")).ToList();
        Check(body[0].TryGetProperty("activityStart", out _) && body[^1].TryGetProperty("activityEnd", out _),
            "one start and one end");
        var clips = body.Skip(1).SkipLast(1).Select(item => item.GetProperty("audio")).ToArray();
        Check(clips.Length > 1 && clips.All(item => item.GetProperty("mimeType").GetString() == "audio/pcm;rate=16000") &&
            clips.SelectMany(item => item.GetProperty("data").GetBytesFromBase64()).SequenceEqual(samples),
            "exact approved audio only, including final short chunk");
        Check(received.SequenceEqual(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 }) &&
            transcript.ToString() == "வணக்கம்வணக்கம்", "fragmented PCM and caption streaming");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var cancelSocket = new FixtureSocket(ready);
        try
        {
            await GeminiLive.ExchangeAsync(cancelSocket, samples, _ => { }, _ => { }, cancelled.Token);
            throw new Exception("Ignored cancellation");
        }
        catch (OperationCanceledException) { }
        Check(cancelSocket.Written.Count == 0, "cancel before first message");
        foreach (int length in new[] { 0, 5, 960002 })
        {
            using var invalid = new FixtureSocket(ready);
            try
            {
                await GeminiLive.ExchangeAsync(invalid, new byte[length], _ => { }, _ => { }, default);
                throw new Exception("Invalid PCM accepted");
            }
            catch (ArgumentException) { }
            Check(invalid.Written.Count == 0, "reject before upload");
        }

        foreach (var responses in new[]
        {
            new[] { """{"error":{"message":"sensitive fixture"}}""" },
            new[] { ready, """{"toolCall":{"functionCalls":[]}}""" },
            new[] { ready, audio.Replace("24000", "16000") },
            new[] { ready, """{"serverContent":{"interrupted":true}}""" },
            new[] { ready, done }
        })
        {
            using var bad = new FixtureSocket(responses);
            try
            {
                await GeminiLive.ExchangeAsync(bad, samples, _ => throw new Exception("Unexpected audio"), _ => { }, default);
                throw new Exception("Unexpected message accepted");
            }
            catch (InvalidDataException e) { Check(!e.Message.Contains("sensitive fixture"), "sanitize errors"); }
            if (responses.Length == 1) Check(bad.Written.Count == 1, "no clip after setup failure");
        }
        Console.WriteLine("PASS Gemini Live single approved clip, fragmented audio, captions, cancellation and failure handling");
    }

    private static void CheckProviderFallbackAndSummary()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Gemini Live / provider fallback check failed: " + reason);
        }

        var root = Directory.CreateTempSubdirectory("DotGeminiProvider");
        try
        {
            var secrets = new FakeSecretStore();
            var prefs = Preferences.Load(root.FullName, secrets);
            prefs.Model = "fixture";
            prefs.PrivateMode = true;
            prefs.Skydive.AllowDesktopControl = false;

            var localStub = new StubLocalOllama();
            var remoteStub = new StubRemoteProvider();
            using var ai = new LocalAi(localStub);
            using var voice = new Voice(_ => throw new Exception("Unexpected microphone"), _ => throw new Exception("Unexpected speaker"));
            using var http = new HttpClient(new GoogleWriteChecks.FakeGoogle());
            var google = new GoogleService(root.FullName, http, _ => throw new Exception("Unexpected browser"), prefs.Secrets);
            var audit = new List<string>();
            var logs = new List<(string Who, string Text)>();
            using var engine = new SkydiveOrchestrator(
                prefs, ai, voice, google, audit.Add, () => throw new Exception("Unexpected Google setup"),
                apiHandler: remoteStub);
            engine.LogEntry += (who, text) => logs.Add((who, text));

            Check(!engine.SelectProvider("OpenAI") && engine.SelectProvider("Gemini Live") &&
                engine.SelectProvider("ChatGPT") && engine.SelectProvider("Gemini") && engine.SelectProvider("Local"),
                "only supported UI provider names accepted");
            Check(engine.SetConversation(true, ConversationLanguage.English), "enable local conversation");

            Task.Run(async () =>
            {
                try
                {
                    await engine.ProposeSummaryAsync(default);
                    throw new Exception("ProposeSummaryAsync succeeded with empty history");
                }
                catch (InvalidOperationException) { }

                // No saved key or Gemini Live blocked in Private mode falls back cleanly to local chat
                Check(engine.SelectProvider("Gemini Live"), "select Gemini Live");
                localStub.Reply = "Gravity pulls objects toward mass.";
                await engine.RunTypedCommandAsync("Explain gravity briefly");
                Check(localStub.ChatCalls == 1 && remoteStub.Calls == 0 &&
                    logs.Any(l => l.Who == "Skydive" && l.Text.Contains("Gemini Live requires a key") &&
                                  logs.Any(r => r.Text.Contains("Gravity pulls objects"))),
                    "Gemini Live without key/private falls back to local AI");

                // Save OpenAI key, switch to ChatGPT: decline in review cancels without touching remote or local
                using (var changes = new SecretChanges(prefs.Secrets))
                {
                    prefs.ProviderKeyIds["OpenAI"] = changes.Put(null, "sk-test-synthetic-key-123456");
                    changes.Commit();
                }
                Check(engine.SelectProvider("ChatGPT"), "select ChatGPT");
                engine.ReviewProvider = (_, _) => Task.FromResult(false);
                await engine.RunTypedCommandAsync("Explain gravity again");
                Check(remoteStub.Calls == 0 && localStub.ChatCalls == 1 &&
                    audit.Contains("Skydive provider request cancelled"),
                    "declining provider review aborts turn without remote or local fallback");

                engine.ReviewProvider = (_, _) =>
                {
                    prefs.ProviderModels["OpenAI"] = "changed-during-review";
                    return Task.FromResult(true);
                };
                await engine.RunTypedCommandAsync("Explain tides in one sentence");
                Check(remoteStub.Calls == 0 && localStub.ChatCalls == 1, "model change during preview cancels");
                prefs.ProviderModels.Remove("OpenAI");
                engine.ReviewProvider = (_, _) =>
                {
                    prefs.Secrets.Write(prefs.ProviderKeyIds["OpenAI"], "sk-test-replaced-123456");
                    return Task.FromResult(true);
                };
                await engine.RunTypedCommandAsync("What about low tide?");
                Check(remoteStub.Calls == 0 && localStub.ChatCalls == 1, "key replaced in place cancels");

                // Approve request, simulate offline/HTTP 503 failure -> falls back cleanly to local AI
                engine.ReviewProvider = (_, _) => Task.FromResult(true);
                remoteStub.Status = HttpStatusCode.ServiceUnavailable;
                localStub.Reply = "Offline fallback answer.";
                await engine.RunTypedCommandAsync("Explain gravity when offline");
                Check(remoteStub.Calls == 1 && localStub.ChatCalls == 2 &&
                    logs.Any(l => l.Text.Contains("Trying local chat")) &&
                    logs.Any(l => l.Who == "Skydive" && l.Text.Contains("Offline fallback answer")),
                    "online outage falls back to local AI safely");

                // Approve request with healthy response -> uses remote answer without touching local AI
                remoteStub.Status = HttpStatusCode.OK;
                remoteStub.Reply = "Confirmed remote answer.";
                await engine.RunTypedCommandAsync("Explain tides");
                Check(remoteStub.Calls == 2 && localStub.ChatCalls == 2 &&
                    logs.Any(l => l.Who == "ChatGPT" && l.Text.Contains("Confirmed remote answer")),
                    "approved healthy provider skips local AI");

                // ProposeSummaryAsync validates and rejects credentials from local model output
                localStub.Reply = "User prefers learning physics in English.";
                string summary = await engine.ProposeSummaryAsync(default);
                Check(summary == "User prefers learning physics in English.", "ProposeSummaryAsync returns clean sentence");

                localStub.Reply = "My password is secret123";
                try
                {
                    await engine.ProposeSummaryAsync(default);
                    throw new Exception("ProposeSummaryAsync accepted secret");
                }
                catch (ArgumentException) { }
            }).GetAwaiter().GetResult();

            Console.WriteLine("PASS ConversationProvider offline/cancelled fallback and ProposeSummaryAsync safety");
        }
        finally
        {
            if (root.Exists) root.Delete(recursive: true);
        }
    }

    private sealed class StubLocalOllama : HttpMessageHandler
    {
        internal int ChatCalls { get; private set; }
        internal string Reply = "OK";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri?.AbsolutePath == "/api/tags")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"models":[{"name":"fixture","size":42}]}""")
                });
            ChatCalls++;
            string body = JsonSerializer.Serialize(new { message = new { content = Reply }, done = true });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class StubRemoteProvider : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string Reply = "OK";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Status != HttpStatusCode.OK)
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent("{}") });
            string payload = JsonSerializer.Serialize(new
            {
                output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = Reply } } } }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }

    private sealed class FixtureSocket(params string[] responses) : WebSocket
    {
        private readonly Queue<byte[]> incoming = new(responses.Select(Encoding.UTF8.GetBytes));
        private int position;
        public int WrittenAtFirstReceive { get; private set; } = -1;
        public List<JsonElement> Written { get; } = [];
        public override WebSocketState State => WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;

        public override Task SendAsync(ArraySegment<byte> data, WebSocketMessageType type, bool end, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!end || type != WebSocketMessageType.Text) throw new InvalidDataException();
            Written.Add(JsonSerializer.Deserialize<JsonElement>(data.AsSpan()));
            return Task.CompletedTask;
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (WrittenAtFirstReceive < 0) WrittenAtFirstReceive = Written.Count;
            byte[] packet = incoming.Peek();
            int count = Math.Min(7, packet.Length - position);
            packet.AsSpan(position, count).CopyTo(buffer.AsSpan());
            bool finished = (position += count) == packet.Length;
            if (finished) { incoming.Dequeue(); position = 0; }
            return Task.FromResult(new WebSocketReceiveResult(count, WebSocketMessageType.Binary, finished));
        }

        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus status, string? reason, CancellationToken token) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? reason, CancellationToken token) => Task.CompletedTask;
        public override void Dispose() { }
    }
}
