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
    private bool aloud, started, inCode;
    private int ticks;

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
        foreach (char c in chunk)
        {
            if (!started)
            {
                if (char.IsWhiteSpace(c)) continue;
                if (c == '{') { aloud = false; return; }
                started = true;
            }
            // A code fence can span many network chunks and contain sentence
            // punctuation. Keep the code in the visible reply only.
            if (c == '`')
            {
                if (++ticks == 3)
                {
                    ticks = 0;
                    inCode = !inCode;
                    if (inCode) phrase.Append(" See the code shown on screen. ");
                }
                continue;
            }
            ticks = 0;
            if (inCode) continue;
            if (!char.IsWhiteSpace(c))
            {
                phrase.Append(c);
                continue;
            }
            // Wait for whitespace after a complete token. The next character
            // after a streamed period might be another digit, a URL or a quote.
            if (phrase.Length == 0) continue;
            if (IsBoundary(c) && queue.Writer.TryWrite(phrase.ToString().Trim()))
                phrase.Clear();
            else if (phrase[^1] != ' ')
                phrase.Append(' ');
        }
    }

    private bool IsBoundary(char space)
    {
        if (space == '\n') return true;
        int end = phrase.Length - 1;
        while (end >= 0 && phrase[end] is '"' or '\'' or '”' or '’' or ')' or ']' or '*') end--;
        if (end < 0) return false;
        char last = phrase[end];
        if (last == '.')
        {
            int start = end;
            while (start > 0 && phrase[start - 1] != ' ') start--;
            int length = end - start;
            if (length <= 10)
            {
                string word = phrase.ToString(start, length).ToLowerInvariant();
                if (word is "mr" or "mrs" or "ms" or "dr" or "prof" or "sr" or "jr" or "st" or
                    "e.g" or "i.e" or "a.m" or "p.m" or "vs" or "திரு" or "திருமதி" or "டாக்டர்" ||
                    start == 0 && int.TryParse(word, out _) ||
                    length == 1 && char.IsUpper(phrase[start]) ||
                    length > 2 && phrase[end - 2] == '.' && char.IsLetter(phrase[end - 1])) return false;
            }
        }
        return last is '.' or '?' or '!' or '।' or '…' ||
            phrase.Length >= 90 && last is (',' or ';' or ':') || phrase.Length >= 160;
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
