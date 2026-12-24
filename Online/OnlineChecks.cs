using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Online;

// Every request is intercepted before transport. No real provider, account or key is used.
internal static class OnlineChecks
{
    private const string Key = "synthetic-key-00000";
    private const string Model = "example-model_v2.1";
    private const string Text = "  Only this \"reviewed\" message.\nஅன்பு & <hello>  ";

    public static async Task RunAsync()
    {
        await CheckProvider("OpenAI", "https://api.openai.com/v1/responses",
            new { model = Model, input = Text, store = false, max_output_tokens = 2048 },
            """
            {"output":[{"type":"reasoning","text":"hidden"},
             {"type":"message","content":[{"type":"output_text","text":"One"},
              {"type":"refusal","text":"hidden"},{"type":"output_text","text":"Two"}]}]}
            """);
        await CheckProvider("Gemini", "https://generativelanguage.googleapis.com/v1beta/models/example-model_v2.1:generateContent",
            new { contents = new[] { new { role = "user", parts = new[] { new { text = Text } } } },
                  generationConfig = new { maxOutputTokens = 2048 } },
            """
            {"candidates":[{"content":{"parts":[{"thought":true,"text":"hidden"},{"text":"One"},{"text":"Two"}]}},
             {"content":{"parts":[{"text":"other candidate"}]}}]}
            """);
        await CheckProvider("Claude", "https://api.anthropic.com/v1/messages",
            new { model = Model, max_tokens = 2048, messages = new[] { new { role = "user", content = Text } } },
            """
            {"content":[{"type":"thinking","text":"hidden"},{"type":"text","text":"One"},
             {"type":"tool_use","text":"hidden"},{"type":"text","text":"Two"}]}
            """);

        foreach (string model in new[] { "../escape", "a/b", "id?value=1", "id#frag", "bad\nname", new string('a', 92) })
            await Expect<ArgumentException>(() => Task.FromResult(new OutboundText("Gemini", model, Text)));
        await Expect<ArgumentException>(() => Task.FromResult(new OutboundText("Other", Model, Text)));
        foreach (string text in new[] { "  ", new string('x', 6001) })
            await Expect<ArgumentException>(() => Task.FromResult(new OutboundText("Claude", Model, text)));

        await CheckCancellation();
        await CheckErrors();
    }

    private static async Task CheckProvider(string provider, string endpoint, object expected, string response)
    {
        var packet = new OutboundText(provider, Model, Text);
        Check(packet.Destination.AbsoluteUri == endpoint && !packet.ToString().Contains(Text), "review destination and label");
        var fake = new FakeHandler(async (request, ct) =>
        {
            var uri = request.RequestUri!;
            Check(request.Method == HttpMethod.Post && uri.AbsoluteUri == endpoint &&
                uri.Query == "" && uri.UserInfo == "" && uri.Fragment == "", provider + " fixed HTTPS endpoint");
            bool Header(string name, string value) => request.Headers.TryGetValues(name, out var values) && values.SequenceEqual([value]);
            Check(provider switch
            {
                "OpenAI" => request.Headers.Count() == 1 && Header("Authorization", "Bearer " + Key),
                "Gemini" => request.Headers.Count() == 1 && Header("x-goog-api-key", Key),
                "Claude" => request.Headers.Count() == 2 && Header("x-api-key", Key) && Header("anthropic-version", "2023-06-01"),
                _ => false
            }, provider + " only expected authentication and version headers");
            var content = request.Content!;
            Check(content.Headers.ContentType?.MediaType == "application/json" &&
                  content.Headers.All(h => h.Key is "Content-Type" or "Content-Length"), "JSON body headers");
            using var body = JsonDocument.Parse(await content.ReadAsByteArrayAsync(ct));
            Check(JsonElement.DeepEquals(body.RootElement, JsonSerializer.SerializeToElement(expected)),
                provider + " exact single-message payload, no history, credentials, tools or attachments");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        });
        using var service = new TextProvider(fake);
        var answer = await service.SendConfirmedAsync(packet, Key, default);
        Check(answer == "One\nTwo" && fake.Calls == 1, provider + " single send, visible response text only");
    }

    private static async Task CheckCancellation()
    {
        var packet = new OutboundText("Claude", Model, Text);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeHandler(async (_, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new Exception("Expected transport cancellation");
        });
        using var service = new TextProvider(fake);
        var limit = TimeSpan.FromSeconds(3);
        foreach (string key in new[] { "short", Key + " ", Key + "\r\nX-Header: test", new string('a', 1001) })
            await Expect<ArgumentException>(() => service.SendConfirmedAsync(packet, key, default));
        await Expect<OperationCanceledException>(() => service.SendConfirmedAsync(packet, Key, new CancellationToken(true)));
        Check(fake.Calls == 0, "invalid credentials and pre-cancelled requests stay local");
        using var stop = new CancellationTokenSource();
        var send = service.SendConfirmedAsync(packet, Key, stop.Token);
        await entered.Task.WaitAsync(limit);
        stop.Cancel();
        await Expect<OperationCanceledException>(() => send.WaitAsync(limit));
        Check(fake.Calls == 1, "cancellation reaches the in-flight transport without retries");
    }

    private static async Task CheckErrors()
    {
        foreach (var (status, hint) in new[] { (301, "301"), (302, "302"), (307, "307"), (308, "308"),
            (400, "model"), (401, "key"), (403, "key"), (404, "model"), (429, "limit"), (503, "503") })
        {
            await CheckFailure(() => new HttpResponseMessage((HttpStatusCode)status)
            {
                Headers = { Location = new Uri("https://redirect.invalid/" + Key) },
                ReasonPhrase = Key, Content = new StringContent(Key + Text)
            }, hint);
        }
        await CheckFailure(() => throw new HttpRequestException(Key + Text), "read");
        await CheckFailure(() => throw new TaskCanceledException(Key + Text), "timed out");
        await CheckFailure(() => new HttpResponseMessage { Content = new StringContent("{" + Key) }, "read");
        await CheckFailure(() => new HttpResponseMessage
            { Content = new StringContent(JsonSerializer.Serialize(new { error = Key, output = Text })) }, "no text");
    }

    private static async Task CheckFailure(Func<HttpResponseMessage> reply, string hint)
    {
        var fake = new FakeHandler((_, _) => Task.FromResult(reply()));
        using var service = new TextProvider(fake);
        var packet = new OutboundText("OpenAI", Model, Text);
        var error = await Expect<InvalidOperationException>(() => service.SendConfirmedAsync(packet, Key, default));
        Check(fake.Calls == 1 && error.Message.Contains(hint, StringComparison.OrdinalIgnoreCase),
            "safe error, no redirect or retry for " + hint);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(++Calls == 1, "unexpected extra request");
            return reply(request, ct);
        }
    }

    private static async Task<T> Expect<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T e)
        {
            Check(!e.ToString().Contains(Key) && !e.ToString().Contains(Text), "error redaction");
            return e;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Online provider check failed for " + label);
    }
}
