using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Skydive;

// One user-approved clip per socket. No access to capture devices, credentials,
// history, tools or other Dot sessions. Never retry an interrupted upload.
internal static class GeminiLive
{
    internal const string Host = "generativelanguage.googleapis.com";
    internal const string Model = "gemini-live-1";
    internal static bool ValidModel(string? model) => model is { Length: <= 91 } &&
        System.Text.RegularExpressions.Regex.IsMatch(model, @"\Agemini-[a-zA-Z0-9_.-]+\z");
    internal const int MaxInputBytes = 30 * 16000 * 2;
    internal const int MaxOutputBytes = 60 * 24000 * 2;
    private static readonly Uri Endpoint = new(
        $"wss://{Host}/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent");

    internal static async Task SendApprovedAsync(string key, byte[] pcm16, Action<byte[]> onPcm24,
        Action<string> onTextChunk, CancellationToken ct, string model, Action recheck)
    {
        ct.ThrowIfCancellationRequested();
        if (!ValidModel(model)) throw new ArgumentException("Check the Gemini Live model ID.");
        recheck();
        ValidateClip(pcm16);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 512 || key.Any(c => c is <= ' ' or > '~'))
            throw new ArgumentException("Check the Gemini API key in Settings.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));
        using var socket = new ClientWebSocket();
        using var transport = new HttpMessageInvoker(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(12)
        });
        try
        {
            // Google SDK authentication header keeps keys out of URLs.
            socket.Options.SetRequestHeader("x-goog-api-key", key);
            await socket.ConnectAsync(Endpoint, transport, deadline.Token).ConfigureAwait(false);
            await ExchangeAsync(socket, pcm16, onPcm24, onTextChunk, deadline.Token, model, recheck).ConfigureAwait(false);
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", deadline.Token).ConfigureAwait(false);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException("Gemini Live took too long. The clip will not be sent again.");
        }
        catch (Exception)
        {
            // Never surface provider payloads, close reasons or transport details.
            throw new InvalidOperationException("Gemini Live could not complete this turn. Check the connection, key and model access.");
        }
    }

    private static void ValidateClip(byte[] pcm)
    {
        if (pcm == null || pcm.Length is < 2 or > MaxInputBytes || pcm.Length % 2 != 0)
            throw new ArgumentException("Review one 16 kHz mono PCM16 clip of up to 30 seconds.");
    }

    internal static async Task ExchangeAsync(WebSocket socket, byte[] pcm16, Action<byte[]> onPcm24,
        Action<string> onTextChunk, CancellationToken ct, string model = Model, Action? recheck = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!ValidModel(model)) throw new ArgumentException("Check the Gemini Live model ID.");
        ValidateClip(pcm16);
        var buffer = new byte[512 * 1024];
        int remaining = 10 * 1024 * 1024;
        async Task<JsonDocument> Receive()
        {
            int bytes = 0;
            while (bytes < buffer.Length)
            {
                ct.ThrowIfCancellationRequested();
                var frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, bytes, buffer.Length - bytes), ct)
                    .ConfigureAwait(false);
                if (frame.MessageType == WebSocketMessageType.Close || (remaining -= frame.Count) < 0)
                    throw new InvalidDataException();
                bytes += frame.Count;
                if (frame.EndOfMessage) return JsonDocument.Parse(buffer.AsMemory(0, bytes));
            }
            throw new InvalidDataException();
        }

        async Task Send(object value)
        {
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            byte[] message = JsonSerializer.SerializeToUtf8Bytes(value);
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(message), WebSocketMessageType.Text, true, ct)
                    .ConfigureAwait(false);
            }
            finally { CryptographicOperations.ZeroMemory(message); }
        }

        try
        {
            await Send(new
            {
                setup = new
                {
                    model = "models/" + model,
                    generationConfig = new { responseModalities = new[] { "AUDIO" } },
                    outputAudioTranscription = new { },
                    realtimeInputConfig = new { automaticActivityDetection = new { disabled = true } },
                    systemInstruction = new
                    {
                        parts = new[] { new { text = "Reply briefly in the speaker's language. Use Tamil, English or mixed Tamil and English as appropriate. You cannot access this computer or perform actions." } }
                    }
                }
            }).ConfigureAwait(false);
            using (var ack = await Receive().ConfigureAwait(false))
            {
                if (!ack.RootElement.TryGetProperty("setupComplete", out var ok) || ok.ValueKind != JsonValueKind.Object ||
                    ack.RootElement.TryGetProperty("error", out _)) throw new InvalidDataException();
            }

            await Send(new { realtimeInput = new { activityStart = new { } } }).ConfigureAwait(false);
            const int chunk = 3200; // 100 ms at 16 kHz
            for (int offset = 0; offset < pcm16.Length; offset += chunk)
            {
                var data = pcm16.AsMemory(offset, Math.Min(chunk, pcm16.Length - offset));
                await Send(new { realtimeInput = new { audio = new { mimeType = "audio/pcm;rate=16000", data } } })
                    .ConfigureAwait(false);
            }
            await Send(new { realtimeInput = new { activityEnd = new { } } }).ConfigureAwait(false);

            int outputBytes = 0, letters = 0;
            while (true)
            {
                using var message = await Receive().ConfigureAwait(false);
                var packet = message.RootElement;
                if (packet.TryGetProperty("error", out _) || packet.TryGetProperty("toolCall", out _) ||
                    packet.TryGetProperty("goAway", out _)) throw new InvalidDataException();
                if (!packet.TryGetProperty("serverContent", out var content)) continue;
                if (content.TryGetProperty("interrupted", out var interrupted) && interrupted.GetBoolean())
                    throw new InvalidDataException();

                if (content.TryGetProperty("modelTurn", out var turn) && turn.TryGetProperty("parts", out var parts))
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (!part.TryGetProperty("inlineData", out var inline)) continue;
                        var mime = inline.GetProperty("mimeType").GetString();
                        if (mime is not ("audio/pcm;rate=24000" or "audio/pcm")) throw new InvalidDataException();
                        var audio = inline.GetProperty("data").GetBytesFromBase64();
                        if (audio.Length % 2 != 0 || (outputBytes += audio.Length) > MaxOutputBytes)
                            throw new InvalidDataException();
                        ct.ThrowIfCancellationRequested();
                        if (audio.Length > 0) onPcm24(audio);
                    }
                }
                if (content.TryGetProperty("outputTranscription", out var transcription) &&
                    transcription.TryGetProperty("text", out var value) && value.GetString() is { Length: > 0 } text)
                {
                    if ((letters += text.Length) > 16000) throw new InvalidDataException();
                    ct.ThrowIfCancellationRequested();
                    onTextChunk(text);
                }
                if (!content.TryGetProperty("turnComplete", out var done) || !done.GetBoolean()) continue;
                if (outputBytes == 0) throw new InvalidDataException();
                ct.ThrowIfCancellationRequested();
                return;
            }
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }
}
