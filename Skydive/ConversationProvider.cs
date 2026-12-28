using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dot.Online;

namespace Dot.Skydive;

internal sealed class ReviewClip : IDisposable
{
    internal byte[] Bytes { get; private set; } = [];
    internal void Capture(ReadOnlySpan<float> samples)
    {
        if (samples.Length > GeminiLive.MaxInputBytes / 2) return;
        Dispose();
        Bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(Bytes.AsSpan(i * 2),
                (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue));
    }
    public void Dispose() { Array.Clear(Bytes); Bytes = []; }
}

internal sealed record ConversationReview(string Service, string Model, string Host, string Question, byte[]? Audio)
{
    internal string Preview => Audio == null
        ? $"{Service} · {Model}\n{Host}\n\nOnly this text will be shared.\n\n{Question}"
        : $"{Service} · {Model}\n{Host}\n\nShare {Audio.Length / 32000d:0.0} seconds of recorded audio, including any background voices. Play the clip to check it.\n\nLocal transcript (may contain errors)\n{Question}";
}

internal sealed partial class SkydiveOrchestrator
{
    internal string Provider { get; private set; } = "Local";
    internal Func<ConversationReview, CancellationToken, Task<bool>>? ReviewProvider;
    private bool CanPlayAudio => !WindowPrivacy.Enabled && !prefs.PrivateMode && prefs.VoiceEnabled && prefs.Skydive.SpeakReplies;

    internal bool SelectProvider(string provider)
    {
        if (IsBusy || PendingAction != null || disposed || provider is not ("Local" or "ChatGPT" or "Gemini" or "Claude" or "Gemini Live"))
            return false;
        Provider = provider;
        return true;
    }

    internal Task PreviewClipAsync(byte[] audio, CancellationToken ct) =>
        CanPlayAudio ? speaker.PlayClipAsync(audio, ct) : Task.CompletedTask;

    // false requests local fallback. Cancelling the review always ends this turn.
    private async Task<bool> TryProviderAsync(string user, bool speak, ReviewClip? clip, CancellationToken ct)
    {
        string selected = Provider;
        bool live = selected == "Gemini Live";
        string target = live ? "Gemini" : AiAppBridge.MapApiProvider(selected);
        if (ReviewProvider == null || !prefs.ProviderKeyIds.TryGetValue(target, out var keyId) ||
            (live && (clip?.Bytes is not { Length: > 0 } || !CanPlayAudio)))
        {
            LogEntry?.Invoke("Skydive", live ? "Gemini Live requires a key, a voice turn and audible replies. Using local chat."
                : "No saved API key. Using local chat.");
            return false;
        }

        string CurrentModel() => live ? prefs.Skydive.LiveModel : prefs.ProviderModels.GetValueOrDefault(target, OutboundText.Models[target]);
        string model = CurrentModel();
        string? key;
        try { key = prefs.ReadProviderKey(target); }
        catch { key = null; }
        if (string.IsNullOrWhiteSpace(key))
        {
            LogEntry?.Invoke("Skydive", "Credential unavailable. Using local chat.");
            return false;
        }
        var packet = live ? null : new OutboundText(target, model, user);
        var review = new ConversationReview(selected, model, packet?.Destination.Host ?? GeminiLive.Host, user, live ? clip!.Bytes : null);
        var originalAudio = review.Audio == null ? null : System.Security.Cryptography.SHA256.HashData(review.Audio);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool StillApproved() => !ct.IsCancellationRequested && LocalAccess && selected == Provider &&
            CurrentModel() == model && prefs.ProviderKeyIds.GetValueOrDefault(target) == keyId &&
            System.Diagnostics.Stopwatch.GetElapsedTime(started) < ActionPolicy.ApprovalLifetime &&
            (!live || CanPlayAudio);
        SetState(SkydiveState.Confirming, "Review the request in Skydive.");
        audit("Skydive provider review shown");
        bool approved = await ReviewProvider(review, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        try
        {
            approved = approved && StillApproved() && key == prefs.ReadProviderKey(target) &&
                (originalAudio == null || originalAudio.AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(review.Audio!)));
        }
        catch { approved = false; }
        if (!approved)
        {
            audit("Skydive provider request cancelled");
            SetState(SkydiveState.Idle, "Nothing sent.");
            return true;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            audit("Skydive approved request to " + selected);
            if (live)
            {
                var caption = new StringBuilder();
                SetState(SkydiveState.Speaking, "Gemini Live · one approved clip");
                await speaker.StreamApprovedAsync((play, token) =>
                    GeminiLive.SendApprovedAsync(key, review.Audio!, play, part =>
                    {
                        caption.Append(part);
                        ReplyPreview?.Invoke(caption.ToString());
                    }, token, model, () =>
                    {
                        if (!StillApproved()) throw new InvalidOperationException("Audio approval changed.");
                    }), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (caption.Length > 0) LogEntry?.Invoke(selected, caption.ToString());
            }
            else
            {
                SetState(SkydiveState.Thinking, "Waiting for " + selected + "…");
                var answer = await apiClient.SendConfirmedAsync(packet!, key, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                LogEntry?.Invoke(selected, answer);
                if (speak && CanPlayAudio) await SpeakInternalAsync(answer, ct).ConfigureAwait(false);
            }
            SetState(SkydiveState.Idle, "Ready");
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            audit("Skydive provider request interrupted");
            LogEntry?.Invoke("Skydive", "Online turn interrupted. The service may have received the request. Trying local chat.");
            return false;
        }
        finally { ReplyPreview?.Invoke(""); }
    }
}
