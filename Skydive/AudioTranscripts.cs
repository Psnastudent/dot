using System;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Dot.Skydive;

internal sealed class IncompleteUtteranceException(string reason) : InvalidOperationException(reason);

// Dropping a noisy segment can change "don't open Chrome" into "open Chrome".
// Reject the entire candidate if even one spoken part was discarded. Previews
// and notes are display-only and can keep their existing best-effort behavior.
internal sealed class FinalTranscript(bool allowFragments = false)
{
    private readonly StringBuilder text = new();
    private bool incomplete;

    internal void Add(string segment, float probability, float noSpeech, bool commandMode)
    {
        if (string.IsNullOrWhiteSpace(segment)) return;
        if (!float.IsFinite(probability) || !float.IsFinite(noSpeech) ||
            WhisperSpeechEngine.IsLikelyNoiseHallucination(segment, probability, noSpeech, commandMode))
        {
            incomplete = true;
            return;
        }
        if (text.Length > 0) text.Append(' ');
        text.Append(segment.Trim());
    }

    internal string Finish()
    {
        var whole = text.ToString();
        if (!allowFragments && whole.Length != 0 && (incomplete || WhisperSpeechEngine.ContainsAnnotation(whole)))
            throw new IncompleteUtteranceException("Part of that phrase was unclear. Please repeat the whole request.");
        return WhisperSpeechEngine.CleanTranscript(whole);
    }
}

/// <summary>A replace-only view of a rolling six-second window. At most one decode,
/// no pending backlog, and no partial token can enter the final transcript.</summary>
internal sealed class AudioPreview(
    Func<float[], CancellationToken, Task<string>> decode,
    Action<string> show, CancellationToken ct) : IAsyncDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? current;
    private Task work = Task.CompletedTask;
    private int next = 16_000 * 2;
    private string previous = "";

    internal void Update(VadSegmenter vad)
    {
        if (!work.IsCompleted || ct.IsCancellationRequested || vad.SilenceMs > 0 ||
            !vad.HasVoice || vad.CapturedSamples < next) return;
        // Overlap windows. Replacing the entire preview avoids stitching estimated
        // boundaries or displaying a trailing phrase twice on every update.
        next = vad.CapturedSamples + 16_000 * 3;
        var audio = vad.Snapshot(16_000 * 6);
        current?.Dispose();
        var source = current = CancellationTokenSource.CreateLinkedTokenSource(ct);
        work = Task.Run(async () =>
        {
            try
            {
                string text = await decode(audio, source.Token).ConfigureAwait(false);
                lock (gate)
                {
                    if (source.IsCancellationRequested || text.Length == 0 || previous == text) return;
                    previous = text;
                    show(text);
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception) { /* Optional preview. Final recognition reports any model failure. */ }
            finally { Array.Clear(audio); }
        });
    }

    internal void Cancel()
    {
        current?.Cancel();
        next = 16_000 * 2;
        lock (gate)
        {
            if (previous.Length > 0) show("");
            previous = "";
        }
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        await work.ConfigureAwait(false);
        current?.Dispose();
    }
}

/// <summary>Single-reader final decoder. The microphone keeps collecting speech while
/// Whisper decodes earlier phrases. Explicit back pressure prevents silent data loss.</summary>
internal sealed class AudioNotes : IAsyncDisposable
{
    private readonly Channel<(float[] Samples, bool Overlap)> queue =
        Channel.CreateBounded<(float[], bool)>(new BoundedChannelOptions(3) { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource session;
    private readonly Task drain;
    private float[] prefix = [];
    private int queued;
    internal bool IsBusy => Volatile.Read(ref queued) != 0;

    internal AudioNotes(Func<float[], CancellationToken, Task<string>> decode, Action<string> final,
        Action<int> recognitionMs, CancellationToken ct)
    {
        session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        drain = Task.Run(async () =>
        {
            var token = session.Token;
            string previous = "";
            await foreach (var item in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    long start = Environment.TickCount64;
                    string text = await decode(item.Samples, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    recognitionMs((int)(Environment.TickCount64 - start));
                    string fresh = item.Overlap ? RemoveOverlap(previous, text) : text;
                    previous = text;
                    if (fresh.Length > 0) final(fresh);
                }
                finally
                {
                    Array.Clear(item.Samples);
                    Interlocked.Decrement(ref queued);
                }
            }
        });
    }

    internal void Check()
    {
        if (drain.IsCompleted) drain.GetAwaiter().GetResult();
    }

    internal void Post(float[] samples, bool cut)
    {
        try { Check(); }
        catch { Array.Clear(samples); throw; }
        bool overlap = prefix.Length != 0;
        var tail = cut ? samples[^Math.Min(12800, samples.Length)..] : [];
        if (overlap)
        {
            // Never feed the prefix back to the VAD. The last words must not
            // trigger a new phrase on their own when the user stops speaking.
            float[] joined = [.. prefix, .. samples];
            Array.Clear(samples);
            Array.Clear(prefix);
            samples = joined;
        }
        prefix = tail;
        Interlocked.Increment(ref queued);
        if (queue.Writer.TryWrite((samples, overlap))) return;
        Interlocked.Decrement(ref queued);
        Array.Clear(samples);
        throw new InvalidOperationException("Transcription fell behind. Recording stopped. Resume with shorter phrases or disable live previews.");
    }

    internal static string RemoveOverlap(string previous, string current)
    {
        var a = previous.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var b = current.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static string Key(string s) => s.Trim('.', '!', '?', ',', '…');
        for (int n = Math.Min(6, Math.Min(a.Length, b.Length)); n >= 2; n--)
        {
            int i = 0;
            while (i < n && Key(a[a.Length - n + i]).Equals(Key(b[i]), StringComparison.OrdinalIgnoreCase)) i++;
            if (i == n) return string.Join(' ', b[n..]);
        }
        return current;
    }

    internal Task FinishAsync()
    {
        queue.Writer.TryComplete();
        return drain;
    }

    public async ValueTask DisposeAsync()
    {
        session.Cancel();
        queue.Writer.TryComplete();
        try { await drain.ConfigureAwait(false); }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        finally
        {
            Array.Clear(prefix);
            while (queue.Reader.TryRead(out var item)) Array.Clear(item.Samples);
            session.Dispose();
        }
    }
}
