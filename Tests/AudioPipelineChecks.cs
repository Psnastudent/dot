using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Dot.Skydive;

internal static class AudioPipelineChecks
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Skydive audio: " + detail);
    }

    private static short[] Tone(int hz = 950, int gain = 7000, int rate = 16_000, int channels = 1) =>
        Enumerable.Range(0, rate / 25 * channels)
            .Select(i => (short)(gain * Math.Sin(2 * Math.PI * hz * (i / channels) / rate))).ToArray();

    internal static void Run()
    {
        var mics = new MicrophoneOption[] { new("", "Default", -1), new("usb", "Headset", 3) };
        Check(AudioInput.Resolve(mics, "usb") == 3 && AudioInput.Resolve(mics, "") == -1, "explicit microphone and system default");
        try { AudioInput.Resolve(mics, "missing"); throw new Exception("Switched microphones silently."); }
        catch (MicrophoneUnavailableException) { }
        try { AudioInput.Resolve([.. mics, new("usb", "Duplicate", 4)], "usb"); throw new Exception("Used an ambiguous device."); }
        catch (MicrophoneUnavailableException) { }

        foreach (int rate in new[] { 44_100, 48_000 })
        {
            var resampler = new AudioConverter(rate, 2);
            var input = Tone(rate: rate, channels: 2);
            int count = 0;
            for (int i = 0; i < 25; i++)
            {
                var output = resampler.Convert(input);
                Check(VadSegmenter.ComputeLevelPercent(output) > 30, "downmix preserves voice level");
                count += output.Length;
            }
            Check(Math.Abs(count - 16000) <= 32, "streaming sample rate conversion maintains timing");
        }

        short[] strong = Tone(), quiet = new short[640];
        var vad = new VadSegmenter(adaptive: true);
        for (int i = 0; i < 12; i++) vad.Accept(strong);
        Check(vad.Snapshot(4 * 640).Length == 4 * 640, "rolling preview limit and fast voice onset");
        for (int i = 0; i < 10; i++)
            Check(vad.Accept(quiet) == VadState.Speaking, "short hesitation is not final");
        for (int i = 0; i < 10; i++) vad.Accept(strong);
        for (int i = 0; i < 30 && vad.Accept(quiet) != VadState.Completed; i++) { }
        Check(vad.SilenceMs >= 850 && vad.SilenceMs <= 1200, "endpoint adapts to measured hesitation");
        Check(vad.TakeFloat32().Length >= 32 * 640, "final transcript retains both halves");
        var fast = new VadSegmenter(adaptive: true);
        for (int i = 0; i < 5; i++) fast.Accept(quiet);
        for (int i = 0; i < 18; i++) fast.Accept(strong);
        for (int i = 0; i < 30 && fast.Accept(quiet) != VadState.Completed; i++) { }
        Check(fast.SilenceMs is >= 600 and < 850, "clear speech endpoint");
        var lowVoice = new VadSegmenter(adaptive: true, preRollFrames: 20);
        for (int i = 0; i < 12; i++) lowVoice.Accept(quiet);
        for (int i = 0; i < 12; i++)
            Check(lowVoice.Accept(Tone(175, 9000)) == VadState.Silent, "low-frequency sound alone cannot start recording");
        for (int i = 0; i < 10; i++) lowVoice.Accept(Tone(950, 2050));
        Check(lowVoice.HasVoice && lowVoice.CapturedSamples >= 22 * 640,
            "low vowel before a softer consonant must not mask onset or lose pre-roll");
        foreach (int focus in new[] { 1, 2 })
        {
            var fan = new VadSegmenter(adaptive: true, focusMode: focus);
            var noise = new Random(42);
            for (int i = 0; i < 100; i++)
            {
                var frame = Tone(100, 4500);
                for (int j = 0; j < frame.Length; j++) frame[j] += (short)noise.Next(-700, 701);
                Check(fan.Accept(frame) == VadState.Silent, "fan with soft noise cannot trigger a turn");
            }
        }
        var echo = new PlaybackGate();
        for (int i = 0; i < 20; i++) Check(!echo.Allow(12, 64), "stable output echo blocked");
        Check(echo.Allow(80, 64), "near-field voice allowed during playback");

        Check(AudioNotes.RemoveOverlap("நாளை project review.", "Project review நடக்கும்") == "நடக்கும்", "mixed overlapping windows");
        Check(AudioNotes.RemoveOverlap("A B", "C D") == "C D", "no words lost on disjoint windows");
        Check(AudioNotes.RemoveOverlap("hello", "hello again") == "hello again", "avoid single-word coincidences");
        int opened = 0, interrupted = 0, endpoint = 0;
        Task Frames(string id, Action? ready, Func<short[], bool> process, CancellationToken ct, CancellationToken finish)
        {
            opened++;
            Check(id == "usb", "chosen input reaches audio driver");
            ready?.Invoke();
            for (int i = 0; i < 10; i++)
                Check(!process(Tone(gain: 1000)) && interrupted == 0, "headset leakage cannot interrupt");
            for (int i = 0; i < 15; i++) process(Tone());
            for (int i = 0; i < 30; i++)
                if (process(new short[640])) return Task.CompletedTask;
            throw new InvalidOperationException("Missing endpoint");
        }
        using var engine = new WhisperSpeechEngine("missing.en.bin", Frames);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            engine.CaptureUtteranceAsync(() => throw new Exception("Opened a microphone."), null,
                TimeSpan.Zero, cancelled.Token).GetAwaiter().GetResult();
            throw new Exception("Cancelled capture returned audio.");
        }
        catch (OperationCanceledException) { }
        Check(opened == 0, "cancelled recording cannot open a device");
        var turn = engine.CaptureUtteranceAsync(null, null, TimeSpan.FromSeconds(10), default,
            microphoneId: "usb", language: ConversationLanguage.Tamil,
            endpointMs: ms => endpoint = ms, interrupt: () => interrupted++, outputLevel: () => 70).GetAwaiter().GetResult();
        Check(opened == 1 && interrupted == 1 && endpoint is >= 600 and < 850 && turn.Length > 15 * 640,
            "barge-in emits one interruption, retains the correction and measures the final pause");
        Task.Run(CheckQueueAsync).GetAwaiter().GetResult();
        Task.Run(CheckIncompleteTurnsAsync).GetAwaiter().GetResult();
        Console.WriteLine("PASS Skydive microphone selection, filtered sample rates, adaptive endpoints, echo gating and bounded transcription");
        Console.WriteLine("PASS Skydive partial approvals, recording limits, missing endpoints and interrupted recognition rejected");
    }

    private static async Task CheckIncompleteTurnsAsync()
    {
        var speech = Tone();
        var silence = new short[640];
        var deadline = new VadSegmenter(maxSeconds: 3);
        for (int i = 0; i < 8; i++) deadline.Accept(silence);
        VadState state = VadState.Silent;
        for (int i = 0; i < 67; i++) state = deadline.Accept(speech);
        Check(state == VadState.Truncated, "duration limit is distinct from a natural pause");

        // An interim which would be a valid approval may be displayed, then
        // must disappear without reaching the final decoder or action parser.
        const string interim = "send it";
        Check(SkydiveParser.Parse(interim, false, true)?.Intent == SkydiveIntent.Confirm, "fixture is an actionable phrase");
        foreach (var mode in new[] { "limit", "disconnect", "stop" })
        {
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = new CancellationTokenSource();
            string display = "";
            int endpoints = 0;
            async Task Source(string id, Action? ready, Func<short[], bool> frame, CancellationToken ct, CancellationToken finish)
            {
                for (int i = 0; i < 8; i++) frame(silence);
                for (int i = 0; i < 60; i++) Check(!frame(speech), "still listening during preview");
                await shown.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (mode == "disconnect") return;
                if (mode == "stop") stop.Cancel();
                for (int i = 0; i < 650; i++) if (frame(speech)) break;
            }

            using var engine = new WhisperSpeechEngine("missing.en.bin", Source, (_, _) => Task.FromResult(interim));
            try
            {
                await engine.CaptureUtteranceAsync(null, null, TimeSpan.FromSeconds(3), stop.Token,
                    preview: text => { display = text; if (text == interim) shown.TrySetResult(); },
                    endpointMs: _ => endpoints++);
                throw new Exception("An unfinished instruction reached final recognition.");
            }
            catch (OperationCanceledException) when (mode == "stop" && stop.IsCancellationRequested) { }
            catch (IncompleteUtteranceException) when (mode != "stop") { }
            Check(endpoints == 0 && shown.Task.IsCompletedSuccessfully && display == "", "interim cleared and never finalized on " + mode);
        }

        using var timeout = new WhisperSpeechEngine("missing.en.bin", (_, _, frame, _, _) =>
        {
            for (int i = 0; i < 80; i++) if (frame(silence)) return Task.CompletedTask;
            throw new Exception("Silence should time out.");
        });
        var empty = await timeout.CaptureUtteranceAsync(null, null, TimeSpan.FromSeconds(3), default);
        Check(empty.Length == 0, "silence timeout yields no actionable audio");
        using var nearTimeout = new WhisperSpeechEngine("missing.en.bin", (_, _, frame, _, _) =>
        {
            for (int i = 0; i < 74; i++) frame(silence);
            for (int i = 0; i < 12; i++) Check(!frame(speech), "voice starting at the deadline must not be split");
            for (int i = 0; i < 30; i++) if (frame(silence)) return Task.CompletedTask;
            throw new Exception("No endpoint for voice at the deadline.");
        });
        var completeAudio = await nearTimeout.CaptureUtteranceAsync(null, null, TimeSpan.FromSeconds(3), default);
        Check(completeAudio.Length > 12 * 640, "near-timeout turn includes onset");
        var transcript = new FinalTranscript();
        transcript.Add("don't", 0.1f, 0.8f, true);
        transcript.Add("open chrome", 0.9f, 0.02f, true);
        try { transcript.Finish(); throw new Exception("A low-confidence negation was lost."); }
        catch (IncompleteUtteranceException) { }
        var marked = new FinalTranscript();
        marked.Add("[unclear", 0.8f, 0.02f, true);
        marked.Add("speech] open Chrome", 0.8f, 0.02f, true);
        try { marked.Finish(); throw new Exception("Noise was silently stripped from a command."); }
        catch (IncompleteUtteranceException) { }
        var complete = new FinalTranscript();
        complete.Add("Chrome", 0.89f, 0.1f, true);
        complete.Add("open பண்ணு", 0.81f, 0.01f, true);
        Check(complete.Finish() == "Chrome open பண்ணு", "whole mixed-language command retained");
    }

    private static async Task CheckQueueAsync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new List<string>();
        async Task<string> Decode(float[] input, CancellationToken ct)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return input[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        float[] one = [1], two = [2];
        await using var queue = new AudioNotes(Decode, answer.Add, _ => { }, default);
        queue.Post(one, false);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        queue.Post(two, false);
        Check(answer.Count == 0, "microphone does not wait for decoding");
        release.TrySetResult();
        await queue.FinishAsync();
        Check(answer.SequenceEqual(["1", "2"]) && one[0] == 0 && two[0] == 0, "FIFO delivery and PCM cleared");

        var joined = new List<string>();
        int chunks = 0;
        await using var split = new AudioNotes((audio, _) =>
        {
            if (chunks++ == 0) return Task.FromResult("திட்டம் project review.");
            Check(audio.Length == 12800 + 640 && audio[0] == 1 && audio[^1] == 2, "rolling PCM tail");
            return Task.FromResult("Project review நாளை.");
        }, joined.Add, _ => { }, default);
        split.Post(Enumerable.Repeat(1f, 14000).ToArray(), true);
        split.Post(Enumerable.Repeat(2f, 640).ToArray(), false);
        await split.FinishAsync();
        Check(joined.SequenceEqual(["திட்டம் project review.", "நாளை."]), "forced cut deduplicated");

        int calls = 0;
        var decoding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var obsolete = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previews = new AudioPreview(
            (_, _) => { decoding.TrySetResult(); return obsolete.Task; },
            s => { if (s.Length > 0) calls++; }, default);
        var vad = new VadSegmenter(adaptive: true);
        for (int i = 0; i < 80; i++) vad.Accept(Tone());
        previews.Update(vad);
        await decoding.Task.WaitAsync(TimeSpan.FromSeconds(2));
        previews.Cancel();
        obsolete.TrySetResult("stale");
        await previews.DisposeAsync();
        Check(calls == 0, "cancelled interims cannot replace the final");
    }
}
