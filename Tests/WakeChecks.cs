using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Dot.Wake;
using NAudio.Wave;

namespace Dot;

internal static class WakeChecks
{
    const int FrameBytes = WakeDetector.Rate * 2 * WakeDetector.FrameMilliseconds / 1000;

    static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("Wake check failed: " + label);
    }

    internal static void Run()
    {
        const string match = """
            {"text":"hey dot","result":[{"word":"hey","conf":0.91,"start":1.0,"end":1.2},
                {"word":"dot","conf":0.78,"start":1.23,"end":1.56}]}
            """;
        Check(WakeDetector.Matches(match, 50), "two complete words");
        Check(!WakeDetector.Matches(match, 0), "lower sensitivity");
        Check(WakeDetector.Matches(match, 100), "higher sensitivity");
        Check(!WakeDetector.Matches("""{"partial":"hey dot"}""", 100), "ignore partial");
        Check(!WakeDetector.Matches("""{"text":"hey dot [unk]"}""", 100), "ignore extra speech");
        Check(!WakeDetector.Matches(match.Replace("hey dot", "hey dog"), 100), "ignore similar phrase");
        Check(!WakeDetector.Matches(match.Replace("1.23", "2.23").Replace("1.56", "2.56"), 100), "separate phrases");
        using var detector = new WakeDetector();
        var silence = new byte[FrameBytes];
        for (int i = 0; i < 30; i++) Check(!detector.Accept(silence, silence.Length, 100), "silence");
    }

    // Opt-in paced benchmark. Only the upstream Vosk test sample is accepted.
    // It is decoded in memory, never played. No microphone or user inputs.
    internal static void Benchmark(string fixturePath)
    {
        var fixture = File.ReadAllBytes(fixturePath);
        Check(Convert.ToHexString(SHA256.HashData(fixture)) == "DCFEA5712C43A43BA7AE8083AFB39D36993E5A69C46E88B68AAA72B65CB615BB",
            "expected alphacep/vosk-api python/example/test.wav");
        using var sample = new WaveFileReader(new MemoryStream(fixture));
        Check(sample.WaveFormat.SampleRate == WakeDetector.Rate && sample.WaveFormat.Channels == 1 &&
            sample.WaveFormat.BitsPerSample == 16 && sample.WaveFormat.Encoding == WaveFormatEncoding.Pcm, "sample PCM format");
        using var process = Process.GetCurrentProcess();
        long baseline = process.WorkingSet64;
        var loading = Stopwatch.StartNew();
        using var detector = new WakeDetector();
        Console.WriteLine($"Model loaded in {loading.ElapsedMilliseconds} ms. {Environment.ProcessorCount} logical CPUs.");
        var frame = new byte[FrameBytes];
        for (int i = 0; i < 40; i++) detector.Accept(frame, frame.Length, 50);
        foreach (bool speech in new[] { false, true })
        {
            int hits = 0;
            var latencies = new double[60_000 / WakeDetector.FrameMilliseconds];
            var cpu = process.TotalProcessorTime;
            var elapsed = Stopwatch.StartNew();
            for (int i = 0; i < latencies.Length; i++)
            {
                if (speech)
                {
                    int read = sample.Read(frame, 0, frame.Length);
                    if (read < frame.Length)
                    {
                        sample.Position = 0;
                        Check(sample.Read(frame, read, frame.Length - read) == frame.Length - read, "fixture restart");
                    }
                }
                var start = Stopwatch.GetTimestamp();
                if (detector.Accept(frame, frame.Length, 50)) hits++;
                latencies[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var wait = (i + 1) * WakeDetector.FrameMilliseconds - elapsed.ElapsedMilliseconds;
                if (wait > 0) Thread.Sleep((int)wait);
            }
            elapsed.Stop();
            double cores = (process.TotalProcessorTime - cpu).TotalSeconds / elapsed.Elapsed.TotalSeconds;
            process.Refresh();
            Console.WriteLine($"{(speech ? "repeated public speech" : "silence")}: {elapsed.Elapsed.TotalSeconds:F2} s, " +
                $"CPU {100 * cores / Environment.ProcessorCount:F2}% total ({100 * cores:F1}% one logical core), " +
                $"p95 {latencies.Order().ElementAt((int)(.95 * latencies.Length)):F1} ms / frame, {hits} wakes, " +
                $"working set {process.WorkingSet64 / 1048576.0:F1} MiB, delta {(process.WorkingSet64 - baseline) / 1048576.0:F1} MiB");
        }
    }
}
