using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Assistant;

public static class AiChecks
{
    public static async Task RunAsync()
    {
        await CheckSocketOwnership();
        var handler = new FakeOllama();
        using var ai = new LocalAi(handler);
        Check((await ai.ModelsAsync(default)).SequenceEqual(["small:latest"]), "model filter");
        var progress = new Fragments();
        var history = new[] { ("user", "Say hello") };
        string reply = await ai.ChatAsync("small:latest", "You are Dot", history, default, progress);
        Check(reply == "Hi there!" && progress.Parts.SequenceEqual(["Hi", " there!"]), "streamed reply");

        foreach (var model in new[] { "large:cloud", "alias", "missing", "small:latest-cloud" })
            await Expect<InvalidOperationException>(() => ai.ChatAsync(model, "", history, default));
        Check(handler.Posts == 1, "reject cloud and uninstalled names before sending any text");

        handler.Body = """{"message":{"content":"incomplete"},"done":false}""";
        await Expect<InvalidOperationException>(() => ai.ChatAsync("small:latest", "", history, default));
        handler.Body = """{"error":"cannot allocate memory"}""";
        await Expect<InvalidOperationException>(() => ai.ChatAsync("small:latest", "", history, default));
        await Expect<OperationCanceledException>(() => ai.ChatAsync("small:latest", "", history, new CancellationToken(true)));
        Check(handler.Posts == 3, "cancelled request did not submit a prompt");

        handler.Body = """
            {"message":{"content":"one"},"done":false}
            {"message":{"content":"two"},"done":true}
            """;
        using var cancel = new CancellationTokenSource();
        var interrupted = new Fragments(cancel.Cancel);
        await Expect<OperationCanceledException>(() => ai.ChatAsync("small:latest", "", history, cancel.Token, interrupted));
        Check(interrupted.Parts.SequenceEqual(["one"]), "stop mid-stream");

        byte[] image = [1, 5, 9, 42];
        handler.Show = """{"capabilities":["completion"]}""";
        await Expect<InvalidOperationException>(() => ai.ChatAsync("small:latest", "", history, default, image: image));
        handler.Show = """{"capabilities":["completion","vision"],"remote_model":"remote"}""";
        await Expect<InvalidOperationException>(() => ai.ChatAsync("small:latest", "", history, default, image: image));
        await Expect<ArgumentException>(() => ai.ChatAsync("small:latest", "", [("assistant", "hello")], default, image: image));
        await Expect<ArgumentException>(() => ai.ChatAsync("small:latest", "", history, default, image: []));
        Check(handler.Posts == 4, "no image sent to non-vision or remote models");
        handler.Show = """{"capabilities":["completion","vision"]}""";
        handler.ExpectedImage = image;
        await ai.ChatAsync("small:latest", "system", [("user", "one"), ("assistant", "two"), ("user", "three")], default, image: image);
        Check(handler.Posts == 5 && handler.ShowCalls == 3, "verify local image support first");
        handler.ExpectedImage = null;
        await ai.ChatAsync("small:latest", "", history, default);
        Check(handler.Posts == 6 && handler.ShowCalls == 3, "image applies to one request");
    }

    private static async Task CheckSocketOwnership()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Check(OllamaServer.Owner(port, 0) == Environment.ProcessId, "verify loopback listener PID");
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var server = await listener.AcceptTcpClientAsync();
        int clientPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;
        Check(OllamaServer.Owner(port, clientPort) == Environment.ProcessId, "verify established socket PID");
        Check(OllamaServer.Owner(port, port) == 0, "reject mismatched socket");
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("Local AI check failed for " + label);
    }

    private static async Task Expect<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private sealed class Fragments(Action? onPart = null) : IProgress<string>
    {
        public List<string> Parts { get; } = [];
        public void Report(string value)
        {
            Parts.Add(value);
            onPart?.Invoke();
        }
    }

    private sealed class FakeOllama : HttpMessageHandler
    {
        public int Posts { get; private set; }
        public int ShowCalls { get; private set; }
        public byte[]? ExpectedImage { get; set; }
        public string Show { get; set; } = "";
        public string Body { get; set; } = """
            {"message":{"thinking":"ignored","content":""},"done":false}
            {"message":{"content":"Hi"},"done":false}
            {"message":{"content":" there!"},"done":true}
            """;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri!.Host == "127.0.0.1" && request.RequestUri.Port != 11434, "private local endpoint");
            if (request.RequestUri.AbsolutePath == "/api/tags")
                return Json("""
                    {"models":[
                        {"name":"large:cloud","size":123456789},
                        {"name":"alias","remote_host":"https://example.invalid/","size":123456789},
                        {"name":"small:latest-cloud","size":123456789},
                        {"name":"embed","capabilities":["embedding"],"size":123456789},
                        {"name":"small:latest","capabilities":["completion"],"size":123456789}
                    ]}
                    """);

            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (request.RequestUri.AbsolutePath == "/api/show")
            {
                ShowCalls++;
                Check(root.EnumerateObject().Count() == 1 && root.GetProperty("model").GetString() == "small:latest",
                    "capability check sends only model name");
                return Json(Show);
            }
            Check(request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/api/chat", "chat request");
            var items = root.GetProperty("messages").EnumerateArray().ToArray();
            for (int i = 0; i < items.Length; i++)
            {
                if (i == items.Length - 1 && ExpectedImage != null)
                {
                    var images = items[i].GetProperty("images");
                    Check(items[i].GetProperty("role").GetString() == "user" && images.GetArrayLength() == 1
                        && images[0].GetBytesFromBase64().SequenceEqual(ExpectedImage), "send one image on the final user turn");
                    Check(root.GetProperty("keep_alive").GetString() == "0s", "release vision model");
                }
                else Check(!items[i].TryGetProperty("images", out _), "prior turns contain no images");
            }
            Check(root.GetProperty("stream").GetBoolean() && !root.GetProperty("think").GetBoolean(), "chat options");
            if (++Posts == 1)
            {
                Check(root.GetProperty("messages")[0].GetProperty("content").GetString() == "You are Dot", "system prompt");
                Check(root.GetProperty("messages")[1].GetProperty("content").GetString() == "Say hello", "history");
            }
            return Json(Body);
        }

        private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    }
}
