using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Dot.Assistant;
using Dot.Skydive;
using NAudio.Wave;

internal static class NaturalVoiceChecks
{
    internal const string English = "Hey, I'm Dot. Want to pick up where we left off?";
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Natural voice: " + message);
    }

    private static short[] Sample(string voice)
    {
        var samples = KittenVoice.SynthesizeAsync(English, voice, 0, default).GetAwaiter().GetResult();
        Check(samples != null && samples.Length > KittenVoice.SampleRate && samples.Any(x => x > 300),
            "no audible English PCM for " + voice);
        return samples!;
    }

    internal static void Run()
    {
        Check(KittenVoice.Names.Distinct().Count() == 8 && KittenVoice.Selected(null) &&
            !KittenVoice.Selected("Windows voice"), "the optional pack must respect existing voice choices");
        string? pronunciation = null;
        var greeting = new LocalConversation().QuickReply("vanakkam", ConversationLanguage.Tanglish,
            s => pronunciation = s);
        Check(greeting != null && !SkydiveSpeaker.ContainsTamil(greeting) &&
            pronunciation != null && SkydiveSpeaker.ContainsTamil(pronunciation),
            "spoken Tamil pronunciation leaves the Tanglish text intact");
        string longLine = string.Join(" ", Enumerable.Repeat("Let's meet at 3.15 tomorrow.", 12));
        var pieces = SkydiveSpeaker.Phrases(longLine).ToList();
        Check(pieces.Count > 1 && pieces.All(p => p.Length <= 170) && string.Join(" ", pieces) == longLine,
            "long speech preserves words, punctuation and numbers");
        Check(SkydiveSpeaker.CleanForSpeech("[Help](https://example.org)") == "Help", "speak link labels");
        Check(KittenVoice.SynthesizeAsync("வணக்கம்", null, 0, default).GetAwaiter().GetResult() == null,
            "English engine never reads Tamil script");
        Check(KittenVoice.SynthesizeAsync(English, "unlisted", 0, default).GetAwaiter().GetResult() == null,
            "unknown voice cannot select a model file");
        if (KittenVoice.IsInstalled)
        {
            var samples = Sample(KittenVoice.DefaultName);
            Array.Clear(samples);
            using var cancel = new CancellationTokenSource();
            var pending = KittenVoice.SynthesizeAsync(longLine[..140], KittenVoice.DefaultName, 0, cancel.Token);
            cancel.CancelAfter(25);
            try { pending.GetAwaiter().GetResult(); throw new Exception("Stop did not cancel inference."); }
            catch (OperationCanceledException) { }
            Array.Clear(Sample("Luna · KittenTTS"));
        }
        else Check(KittenVoice.SynthesizeAsync(English, null, 0, default).GetAwaiter().GetResult() == null, "missing pack fallback");
        Console.WriteLine("PASS offline voice selection, phrasing, Tanglish pronunciation and " +
            (KittenVoice.IsInstalled ? "KittenTTS synthesis, Stop and recovery" : "missing pack fallback"));
    }

    internal static void Render(string folder)
    {
        Directory.CreateDirectory(folder);
        using var process = Process.GetCurrentProcess();
        foreach (var voice in KittenVoice.Names)
        {
            var path = Path.Combine(folder, voice.Split(' ')[0] + ".wav");
            var cpu = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            var samples = Sample(voice);
            clock.Stop();
            process.Refresh();
            Console.WriteLine($"{voice}: {clock.ElapsedMilliseconds} ms wall, {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms CPU, " +
                $"{samples.Length / (double)KittenVoice.SampleRate:F2}s audio, {process.WorkingSet64 >> 20} MiB working set");
            using var file = new WaveFileWriter(path, new WaveFormat(KittenVoice.SampleRate, 16, 1));
            file.WriteSamples(samples, 0, samples.Length);
        }
        using var tamil = PiperTamil.SynthesizeAsync("வணக்கம்! எப்படி இருக்கீங்க? இன்னைக்கு என்ன செய்யலாம்?", 0, default).GetAwaiter().GetResult();
        if (tamil != null)
        {
            using var file = new WaveFileWriter(Path.Combine(folder, "Tamil.wav"), new WaveFormat(PiperTamil.SampleRate, 16, 1));
            tamil.CopyTo(file);
        }
    }
}
