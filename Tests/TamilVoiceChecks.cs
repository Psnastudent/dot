using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dot.Skydive;

internal static class TamilVoiceChecks
{
    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Tamil voice check failed: " + reason);
        }

        const string sample = "வணக்கம், நீங்கள் எப்படி இருக்கிறீர்கள்?";
        Check(SkydiveSpeaker.ContainsTamil(sample) && SkydiveSpeaker.ContainsTamil("Dot, வணக்கம்!") &&
              !SkydiveSpeaker.ContainsTamil("Hello") && !SkydiveSpeaker.ContainsTamil("Vanakkam"), "Tamil script routing");
        Check(SkydiveSpeaker.CleanForSpeech("**வணக்கம்,**\r\nநீங்கள் எப்படி இருக்கிறீர்கள்?") == sample,
              "single-line text with Tamil vowel marks preserved");
        var start = PiperTamil.StartInfo(5);
        Check(!start.UseShellExecute && start.CreateNoWindow && start.RedirectStandardInput &&
              start.RedirectStandardOutput && start.RedirectStandardError &&
              start.StandardInputEncoding?.GetPreamble().Length == 0 &&
              start.ArgumentList.Contains("--output-raw") && start.ArgumentList.Contains("--quiet"),
              "hidden UTF-8 pipe and raw in-memory output");

        // Stop a queued reply while the previous backend is still winding down.
        int calls = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var speaker = new SkydiveSpeaker((_, _, _, _) =>
        {
            calls++;
            return release.Task;
        });
        var first = speaker.SpeakAsync(sample, null, 0, default);
        var queued = speaker.SpeakAsync(sample, null, 0, default);
        speaker.Stop();
        release.SetResult();
        Task.WhenAll(first, queued).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(calls == 1 && !speaker.IsSpeaking, "mute discards a pending reply");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            PiperTamil.SynthesizeAsync(sample, 0, cancel.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancelled Tamil synthesis started");
        }
        catch (OperationCanceledException) { }

        // Never open the microphone or output device. This check also runs without the optional pack.
        using var pcm = PiperTamil.SynthesizeAsync(sample, 0, default).GetAwaiter().GetResult();
        if (PiperTamil.IsInstalled)
        {
            Check(SkydiveSpeaker.TamilVoiceReady && pcm != null && pcm.Length > PiperTamil.SampleRate &&
                  pcm.Length % 2 == 0 && pcm.Position == 0 && pcm.GetBuffer().AsSpan(0, (int)pcm.Length).ContainsAnyExcept((byte)0),
                  "non-silent local PCM16");
            Array.Clear(pcm!.GetBuffer());
        }
        else Check(pcm == null, "optional engine missing");
        Console.WriteLine("PASS Tamil speech routing, cancellation and " +
                          (pcm == null ? "missing-pack fallback" : "offline PCM synthesis"));
    }
}
