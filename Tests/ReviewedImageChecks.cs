using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Online;

internal static class ReviewedImageChecks
{
    const string Key = "synthetic-image-key";
    const string Question = "  What does \"இது\" mean?\n ";
    const string Pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

    internal static void Run() => Task.Run(RunAsync).GetAwaiter().GetResult();

    static async Task RunAsync()
    {
        foreach (var (provider, response) in new[]
        {
            ("OpenAI", """{"output":[{"type":"message","content":[{"type":"output_text","text":"OK"}]}]}"""),
            ("Gemini", """{"candidates":[{"content":{"parts":[{"thought":true,"text":"hidden"},{"text":"OK"}]}}]}"""),
            ("Claude", """{"content":[{"type":"tool_use","text":"hidden"},{"type":"text","text":"OK"}]}""")
        })
        {
            var message = new OutboundText(provider, "example-model", Question);
            var fake = new FakeHandler(response);
            using var adapter = new ReviewedImageProvider(fake);
            var answer = await adapter.SendConfirmedAsync(message, Convert.FromBase64String(Pixel), Key, default);
            Check(answer == "OK" && fake.Calls == 1 && fake.Target == message.Destination, "single destination and answer");
            using var json = JsonDocument.Parse(fake.Body);
            var root = json.RootElement;
            var instruction = provider switch
            {
                "OpenAI" => root.GetProperty("instructions"),
                "Gemini" => root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text"),
                _ => root.GetProperty("system")
            };
            Check(instruction.GetString()!.Contains("untrusted", StringComparison.OrdinalIgnoreCase), "image boundary");
            var messages = root.GetProperty(provider switch { "OpenAI" => "input", "Gemini" => "contents", _ => "messages" });
            Check(messages.GetArrayLength() == 1 && messages[0].GetProperty("role").GetString() == "user", "no history");
            var parts = messages[0].GetProperty(provider == "Gemini" ? "parts" : "content");
            Check(parts.GetArrayLength() == 2 && parts[1].GetProperty("text").GetString() == Question, "exact question");
            Check(!root.TryGetProperty("tools", out _) && !fake.Body.Contains(Key), "no tools or credentials in payload");
            if (provider != "Gemini") Check(root.GetProperty("model").GetString() == message.Model, "selected model");
            switch (provider)
            {
                case "OpenAI":
                    Check(!root.GetProperty("store").GetBoolean() && parts[0].GetProperty("type").GetString() == "input_image"
                        && parts[0].GetProperty("image_url").GetString() == "data:image/png;base64," + Pixel
                        && parts[1].GetProperty("type").GetString() == "input_text", "OpenAI image and text");
                    break;
                case "Gemini":
                    var inline = parts[0].GetProperty("inlineData");
                    Check(inline.GetProperty("mimeType").GetString() == "image/png" &&
                        inline.GetProperty("data").GetString() == Pixel, "Gemini inline image");
                    break;
                case "Claude":
                    var source = parts[0].GetProperty("source");
                    Check(parts[0].GetProperty("type").GetString() == "image" && source.GetProperty("type").GetString() == "base64"
                        && source.GetProperty("media_type").GetString() == "image/png" && source.GetProperty("data").GetString() == Pixel
                        && parts[1].GetProperty("type").GetString() == "text", "Claude base64 image");
                    break;
            }
        }

        var rejected = new FakeHandler(Key + Question, HttpStatusCode.TemporaryRedirect);
        using var client = new ReviewedImageProvider(rejected);
        var packet = new OutboundText("Gemini", "example", Question);
        var image = Convert.FromBase64String(Pixel);
        var tooLarge = new byte[5_000_001];
        image.CopyTo(tooLarge, 0);
        image.CopyTo(tooLarge, tooLarge.Length - image.Length);
        await Expect<ArgumentException>(() => client.SendConfirmedAsync(packet, [], Key, default));
        await Expect<ArgumentException>(() => client.SendConfirmedAsync(packet, image[1..], Key, default));
        await Expect<ArgumentException>(() => client.SendConfirmedAsync(packet, image[..^1], Key, default));
        await Expect<ArgumentException>(() => client.SendConfirmedAsync(packet, tooLarge, Key, default));
        await Expect<ArgumentException>(() => client.SendConfirmedAsync(packet, image, "bad key", default));
        await Expect<OperationCanceledException>(() => client.SendConfirmedAsync(packet, image, Key, new CancellationToken(true)));
        Check(rejected.Calls == 0, "no requests for invalid or canceled input");
        await Expect<InvalidOperationException>(() => client.SendConfirmedAsync(packet, image, Key, default));
        Check(rejected.Calls == 1, "no retry or redirect");
        using var malformed = new ReviewedImageProvider(new FakeHandler("{" + Key));
        await Expect<InvalidOperationException>(() => malformed.SendConfirmedAsync(packet, image, Key, default));
    }

    sealed class FakeHandler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        internal int Calls;
        internal Uri? Target;
        internal string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Target = request.RequestUri!;
            Check(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json", "JSON POST");
            Check(Target.Host switch
            {
                "api.openai.com" => request.Headers.Authorization?.ToString() == "Bearer " + Key,
                "generativelanguage.googleapis.com" => request.Headers.GetValues("x-goog-api-key").Single() == Key,
                "api.anthropic.com" => request.Headers.GetValues("x-api-key").Single() == Key,
                _ => false
            }, "provider authentication");
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }

    static async Task Expect<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T e)
        {
            Check(!e.ToString().Contains(Key) && !e.ToString().Contains(Question) && !e.ToString().Contains(Pixel), "error redaction");
            return;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception("Reviewed image check failed: " + reason);
    }
}
