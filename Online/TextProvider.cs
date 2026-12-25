using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Online;

// The entire message to review. No account, file, action, transcript or history fields.
internal sealed record OutboundText
{
    internal static readonly Dictionary<string,string> Models = new()
    {
        ["OpenAI"] = "gpt-5-mini", ["Gemini"] = "gemini-3.5-flash-lite", ["Claude"] = "claude-haiku-5-5"
    };
    internal string Provider { get; }
    internal string Model { get; }
    internal string Text { get; }
    internal Uri Destination { get; }

    internal OutboundText(string provider, string model, string text)
    {
        if (!Regex.IsMatch(model, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,90}\z"))
            throw new ArgumentException("Enter a valid model ID for this provider.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 6000)
            throw new ArgumentException("Enter a message of up to 6,000 characters.");
        Provider = provider;
        Model = model;
        Text = text;
        Destination = new Uri(provider switch
        {
            "OpenAI" => "https://api.openai.com/v1/responses",
            "Gemini" => $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
            "Claude" => "https://api.anthropic.com/v1/messages",
            _ => throw new ArgumentException("Choose a provider.")
        });
    }
    public override string ToString() => $"{Provider} · {Model}";
}

internal sealed class TextProvider : IDisposable
{
    readonly HttpClient client;
    internal TextProvider(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(105), MaxResponseContentBufferSize = 2_000_000 };
    }

    public static void CheckKey(string key)
    {
        if (key.Length is < 8 or > 1000 || key.Any(c => c < 33 || c > 126))
            throw new ArgumentException("Enter the provider’s API key without spaces.");
    }

    // Only the explicit confirmation handler can call this. No auto retries, redirects or tools.
    internal async Task<string> SendConfirmedAsync(OutboundText message, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = message.Model;
        var text = message.Text;
        var content = message.Provider switch
        {
            "OpenAI" => JsonContent.Create(new { model, input = text, store = false, max_output_tokens = 2048 }),
            "Gemini" => JsonContent.Create(new
            {
                contents = new[] { new { role = "user", parts = new[] { new { text } } } },
                generationConfig = new { maxOutputTokens = 2048 }
            }),
            "Claude" => JsonContent.Create(new { model, max_tokens = 2048,
                messages = new[] { new { role = "user", content = text } } }),
            _ => throw new InvalidOperationException("Unknown provider.")
        };
        return await SendConfirmedJsonAsync(message, key, content, ct).ConfigureAwait(false);
    }

    // Share authentication, transport safeguards and reply filtering with reviewed images.
    internal async Task<string> SendConfirmedJsonAsync(OutboundText message, string key, JsonContent content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, message.Destination) { Content = content };
        ct.ThrowIfCancellationRequested();
        CheckKey(key);
        switch (message.Provider)
        {
            case "OpenAI":
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                break;
            case "Gemini":
                request.Headers.Add("x-goog-api-key", key);
                break;
            case "Claude":
                request.Headers.Add("x-api-key", key);
                request.Headers.Add("anthropic-version", "2023-06-01");
                break;
            default: throw new InvalidOperationException("Unknown provider.");
        }

        try
        {
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Check this provider’s API key and access.",
                    HttpStatusCode.BadRequest or HttpStatusCode.NotFound => "Check the model ID and your access to it.",
                    HttpStatusCode.TooManyRequests => "The provider reported a rate or billing limit.",
                    _ => $"The provider returned HTTP {(int)response.StatusCode}. No retry was sent."
                });
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            var root = json.RootElement;
            IEnumerable<JsonElement> nodes = message.Provider switch
            {
                "OpenAI" => Items(root,"output").Where(n => Value(n,"type") == "message")
                    .SelectMany(n => Items(n,"content")).Where(n => Value(n,"type") == "output_text"),
                "Claude" => Items(root,"content").Where(n => Value(n,"type") == "text"),
                "Gemini" => Items(root,"candidates").Take(1).Where(n => n.ValueKind == JsonValueKind.Object && n.TryGetProperty("content",out _))
                    .SelectMany(n => Items(n.GetProperty("content"),"parts"))
                    .Where(n => n.ValueKind == JsonValueKind.Object && (!n.TryGetProperty("thought",out var field) || field.ValueKind != JsonValueKind.True)),
                _ => []
            };
            var answer = string.Join("\n", nodes.Select(n => Value(n,"text"))).Trim();
            if (answer.Length == 0) throw new InvalidOperationException("The provider returned no text.");
            return answer;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new InvalidOperationException("Request timed out. The provider may have received it."); }
        catch (Exception error) when (error is HttpRequestException or JsonException)
        { throw new InvalidOperationException("Unable to read the provider’s response. No retry was sent."); }
    }

    static string Value(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    public void Dispose() => client.Dispose();
}
