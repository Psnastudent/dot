using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Dot.Wake;
using NAudio.Wave;

namespace Dot;

internal static class LocalRecognitionChecks
{
    internal static void Run()
    {
        const int rate = WakeDetector.Rate;
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Local speech check failed: " + name);
        }
        foreach ((byte[] input, int hz) in new (byte[], int)[]
                 { ([], rate), ([1], rate), (new byte[rate * 60 + 2], rate), ([1, 1], 8000), ([1, 1], 96000) })
            Check(LocalRecognition.Decode(input, hz, default) == ("", 0f), "reject invalid or overlong input");
        try
        {
            LocalRecognition.Decode(new byte[rate], rate, new CancellationToken(true));
            throw new InvalidOperationException("Cancelled local speech still decoded.");
        }
        catch (OperationCanceledException) { }
        Check(LocalRecognition.Decode(new byte[rate * 2], rate, default) == ("", 0f), "silence");

        // Decode only the known public Vosk fixture, never arbitrary recordings.
        const string path = @"D:\wt\Dot\.build\wake\test.wav";
        if (!File.Exists(path)) return;
        var fixture = File.ReadAllBytes(path);
        Check(Convert.ToHexString(SHA256.HashData(fixture)) == "DCFEA5712C43A43BA7AE8083AFB39D36993E5A69C46E88B68AAA72B65CB615BB",
            "public sample hash");
        using var source = new WaveFileReader(new MemoryStream(fixture));
        Check(source.WaveFormat.Encoding == WaveFormatEncoding.Pcm && source.WaveFormat.Channels == 1 &&
            source.WaveFormat.BitsPerSample == 16 && source.WaveFormat.SampleRate == rate, "sample format");
        var pcm = new byte[source.Length];
        source.ReadExactly(pcm);
        var result = LocalRecognition.Decode(pcm, rate, default);
        Check(result.Text.StartsWith("one zero zero zero one", StringComparison.Ordinal) &&
            result.Text.EndsWith("zero one eight zero three", StringComparison.Ordinal), "joined final utterances");
        Check(result.Confidence is > 0 and <= 1, "word confidence");
        Console.WriteLine("PASS offline Vosk speech sample, silence, size limits and cancellation");

        // Feed the same public fixture through the production pipeline, without a live microphone.
        if (System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers().Count == 0) return;
        using var inputStream = new MemoryStream(fixture);
        using var speech = new Voice(engine => engine.SetInputToWaveStream(inputStream),
            _ => throw new InvalidOperationException("Unexpected output during a speech test."));
        bool ready = false, checkedAudio = false;
        var received = speech.DictateAsync(() => ready = true, default, checking: () => checkedAudio = true)
            .GetAwaiter().GetResult();
        Check(ready && checkedAudio && !string.IsNullOrWhiteSpace(received.Text), "second pass on Windows speech audio");
        Check((received.Text + " " + received.Alternative).Contains("one zero zero zero one", StringComparison.OrdinalIgnoreCase),
            "production path retained the spoken digits in at least one reading");
        Console.WriteLine("PASS recognized digits after Windows and offline decoding from the same sample");
    }
}
