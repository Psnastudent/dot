using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Dot.Skydive;

// Ollama calls Report on the decoder task. Only complete phrases go to the one
// speech consumer. The UI gets a coalesced preview. Neither can trigger a tool.
internal sealed class StreamingReply : IProgress<string>
{
    private readonly StringBuilder text = new(), phrase = new();
    private readonly Channel<string> queue = Channel.CreateBounded<string>(2);
    private readonly Task speaking;
    private readonly Action<string> render;
    private readonly TurnDiagnostics timing;
    private readonly CancellationToken ct;
    private readonly long start = Stopwatch.GetTimestamp();
    private long nextPreview;
    private bool aloud;

    internal StreamingReply(TurnDiagnostics timing, Action<string> render, Func<string, Task>? speak, CancellationToken ct)
    {
        this.timing = timing;
        this.render = render;
        this.ct = ct;
        aloud = speak != null;
        speaking = speak == null ? Task.CompletedTask : Consume(speak);
    }

    private async Task Consume(Func<string, Task> speak)
    {
        await foreach (var sentence in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            await speak(sentence).ConfigureAwait(false);
        }
    }

    public void Report(string chunk)
    {
        ct.ThrowIfCancellationRequested();
        if (chunk.Length == 0) return;
        if (text.Length == 0) timing.FirstToken((long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        text.Append(chunk);
        if (Environment.TickCount64 >= nextPreview)
        {
            render(text.ToString());
            nextPreview = Environment.TickCount64 + 55;
        }
        if (!aloud) return;
        if (text.Length == chunk.Length && chunk.TrimStart().StartsWith('{')) aloud = false;
        if (!aloud) return;
        foreach (char c in chunk)
        {
            phrase.Append(c);
            if (phrase.Length >= 10 && c is '.' or '?' or '!' or '।' or '\n' ||
                phrase.Length >= 150 && char.IsWhiteSpace(c))
            {
                if (queue.Writer.TryWrite(phrase.ToString().Trim())) phrase.Clear();
            }
        }
    }

    internal async Task CompleteAsync()
    {
        if (text.Length > 0) render(text.ToString());
        if (aloud && phrase.ToString().Trim() is { Length: > 0 } tail)
        {
            // A failed speaker must not leave a writer waiting on a full channel.
            var write = queue.Writer.WriteAsync(tail, ct).AsTask();
            await await Task.WhenAny(write, speaking).ConfigureAwait(false);
        }
        queue.Writer.TryComplete();
        await speaking.ConfigureAwait(false);
    }

    internal async Task AbortAsync()
    {
        queue.Writer.TryComplete();
        try { await speaking.ConfigureAwait(false); }
        catch (Exception) when (ct.IsCancellationRequested) { }
    }
}
