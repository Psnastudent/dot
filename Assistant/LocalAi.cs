using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Assistant;

/// <summary>Uses only Dot's private, local-only Ollama process.</summary>
public sealed class LocalAi : IDisposable
{
    private readonly object gate = new();
    private HttpClient? client;
    private OllamaServer? server;
    private bool disposed;

    public LocalAi() { }

    internal LocalAi(HttpMessageHandler handler)
    {
        client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://127.0.0.1:1/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private HttpClient Client()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (client != null && server?.HasExited != true) return client;
            client?.Dispose();
            server?.Dispose();
            client = null;
            server = new OllamaServer();
            client = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                ConnectCallback = server.ConnectAsync
            }) { BaseAddress = server.Address, Timeout = Timeout.InfiniteTimeSpan };
            return client;
        }
    }

    public async Task<IReadOnlyList<string>> ModelsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var local = await Task.Run(Client, ct).ConfigureAwait(false);
        return await ListModels(local, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<string>> ListModels(HttpClient local, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        try
        {
            using var result = await local.GetAsync("api/tags", token).ConfigureAwait(false);
            if (!result.IsSuccessStatusCode)
                throw new InvalidOperationException("Ollama did not return the list of installed models.");
            using var tags = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            return tags.RootElement.GetProperty("models").EnumerateArray()
                .Where(IsLocalChatModel)
                .OrderBy(m => m.GetProperty("size").GetInt64())
                .Select(m => m.GetProperty("name").GetString()!)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Dot’s private Ollama server took too long to start. Please retry.");
        }
    }

    private static bool IsLocalChatModel(JsonElement model)
    {
        if (!model.TryGetProperty("name", out var label) || string.IsNullOrWhiteSpace(label.GetString()) ||
            label.GetString()!.Contains("cloud", StringComparison.OrdinalIgnoreCase) ||
            model.TryGetProperty("remote_model", out _) || model.TryGetProperty("remote_host", out _) ||
            !model.TryGetProperty("size", out var size) || !size.TryGetInt64(out long bytes) || bytes <= 0)
            return false;

        return !model.TryGetProperty("capabilities", out var capabilities) ||
               capabilities.ValueKind != JsonValueKind.Array || capabilities.GetArrayLength() == 0 ||
               capabilities.EnumerateArray().Any(c => c.GetString() == "completion");
    }

    private static async Task VerifyVision(HttpClient local, string model, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var result = await local.PostAsJsonAsync("api/show", new { model }, deadline.Token).ConfigureAwait(false);
            if (!result.IsSuccessStatusCode) throw new InvalidOperationException("Could not verify local image support.");
            using var doc = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
            var info = doc.RootElement;
            if (info.TryGetProperty("remote_model", out _) || info.TryGetProperty("remote_host", out _) ||
                !info.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Array ||
                !capabilities.EnumerateArray().Any(c => c.GetString() == "vision"))
                throw new InvalidOperationException("Choose a local model with vision in Settings to ask about your screen.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Dot timed out checking image support. The image stayed in Dot.");
        }
    }

    public async Task<string> ChatAsync(string model, string system,
        IReadOnlyList<(string Role, string Content)> history, CancellationToken ct,
        IProgress<string>? progress = null, byte[]? image = null, int maxReplyTokens = 384)
    {
        ct.ThrowIfCancellationRequested();
        if (image != null && (image.Length == 0 || history.Count == 0 || history[^1].Role != "user"))
            throw new ArgumentException("Attach a non-empty image to the latest user question.");
        // Re-check at send time. A saved selection can be stale or point at a cloud alias.
        var local = await Task.Run(Client, ct).ConfigureAwait(false);
        if (!(await ListModels(local, ct).ConfigureAwait(false)).Contains(model, StringComparer.Ordinal))
            throw new InvalidOperationException("Choose a local chat model installed in Ollama.");
        if (image != null) await VerifyVision(local, model, ct).ConfigureAwait(false);

        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(system))
            messages.Add(new { role = "system", content = system });
        for (int i = 0; i < history.Count; i++)
        {
            var (role, content) = history[i];
            if (role is not ("user" or "assistant")) throw new ArgumentException("Invalid chat role.");
            if (image != null && i == history.Count - 1)
                messages.Add(new { role, content, images = new[] { image } });
            else messages.Add(new { role, content });
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = JsonContent.Create(new
            {
                model, messages, stream = true, think = false, keep_alive = image == null ? "60s" : "0s",
                options = new
                {
                    num_ctx = 2048, num_predict = image == null ? Math.Clamp(maxReplyTokens, 1, 384) : 256, num_batch = 128,
                    num_thread = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                    temperature = image == null ? 0.3 : 0.1
                }
            })
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var token = deadline.Token;
        try
        {
            using var response = await local.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw Failure(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));

            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
            var answer = new StringBuilder();
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var chunk = JsonDocument.Parse(line);
                var data = chunk.RootElement;
                if (data.TryGetProperty("error", out _)) throw Failure(line);
                if (data.TryGetProperty("message", out var msg) &&
                    msg.TryGetProperty("content", out var field) && field.GetString() is { Length: > 0 } text)
                {
                    answer.Append(text);
                    progress?.Report(text);
                    token.ThrowIfCancellationRequested();
                }
                if (data.TryGetProperty("done", out var done) && done.GetBoolean())
                {
                    var reply = answer.ToString();
                    if (string.IsNullOrWhiteSpace(reply))
                        throw new InvalidOperationException("Ollama returned an empty reply. Try a shorter question.");
                    return reply;
                }
            }
            throw new InvalidOperationException("The local model disconnected before finishing its reply.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The local model took too long. Try a shorter question or a smaller model.");
        }
    }

    private static InvalidOperationException Failure(string error) =>
        error.Contains("memory", StringComparison.OrdinalIgnoreCase)
            ? new("There isn't enough free memory for this model. Close some apps or select a smaller model.")
            : new("Ollama could not answer. Check the local model in Ollama and retry.");

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            client?.Dispose();
            server?.Dispose();
        }
    }
}
