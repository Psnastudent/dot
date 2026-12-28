using System;
using System.Diagnostics;
using System.Threading;

namespace Dot.Skydive;

// Only measurements. No transcript, audio, account, path, or window information.
internal sealed class TurnDiagnostics
{
    private long start = Stopwatch.GetTimestamp();
    private long endpoint = -1, decode = -1, token = -1, playback = -1, interrupt = -1;
    private long elapsed => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    internal event Action<string>? Changed;
    internal void Begin()
    {
        start = Stopwatch.GetTimestamp();
        endpoint = decode = token = playback = interrupt = -1;
    }

    internal void Endpoint(int ms)
    {
        start = Stopwatch.GetTimestamp() - (long)(ms * (Stopwatch.Frequency / 1000.0));
        endpoint = ms;
    }

    internal void Decoded(long ms) { decode = ms; Publish(); }
    internal void FirstToken(long ms)
    {
        if (Interlocked.CompareExchange(ref token, ms, -1) == -1) Publish();
    }
    internal void Playback()
    {
        if (Interlocked.CompareExchange(ref playback, elapsed, -1) == -1) Publish();
    }
    internal void Interrupted(long ms) { interrupt = ms; Publish(); }

    private static string Value(long ms) => ms < 0 ? "–" : $"{ms} ms";
    internal string Summary => $"Pause {Value(endpoint)}   ·   Speech to text {Value(decode)}\nFirst token {Value(token)}   ·   Playback {Value(playback)}   ·   Stop {Value(interrupt)}";
    private void Publish() => Changed?.Invoke(Summary);
}
