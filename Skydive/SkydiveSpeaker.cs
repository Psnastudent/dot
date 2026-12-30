using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using WinRtSynth = Windows.Media.SpeechSynthesis.SpeechSynthesizer;
using SapiSynth = System.Speech.Synthesis.SpeechSynthesizer;

namespace Dot.Skydive;

/// <summary>Natural speech synthesizer with markdown cleanup, OneCore voices, and instant barge-in stop.</summary>
internal sealed class SkydiveSpeaker : IDisposable
{
    private const int MaxSpokenChars = 900;
    private readonly Func<string, string?, int, CancellationToken, Task>? customBackend;
    private readonly SemaphoreSlim speakGate = new(1, 1);
    private CancellationTokenSource? activeSpeak;
    private int requestId;
    private bool speaking;
    private bool disposed;

    internal SkydiveSpeaker() { }

    internal SkydiveSpeaker(Func<string, string?, int, CancellationToken, Task> backend)
    {
        customBackend = backend;
    }

    internal event Action<bool>? SpeakingChanged;
    internal event Action<int>? LevelChanged;
    internal event Action? PlaybackStarted;
    private int outputLevel;
    internal int OutputLevel => Volatile.Read(ref outputLevel);
    private void Meter(int level)
    {
        Volatile.Write(ref outputLevel, level);
        LevelChanged?.Invoke(level);
    }
    internal bool IsSpeaking => Volatile.Read(ref speaking);
    internal static bool ContainsTamil(string text) => text.AsSpan().ContainsAnyInRange('\u0B80', '\u0BFF');
    internal static bool TamilVoiceReady => PiperTamil.IsInstalled || WindowsTamilVoice() != null;

    private static Windows.Media.SpeechSynthesis.VoiceInformation? WindowsTamilVoice()
    {
        try
        {
            return WinRtSynth.AllVoices.FirstOrDefault(v => v.Language.StartsWith("ta-", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    internal static IReadOnlyList<string> InstalledVoices()
    {
        var names = new List<string>();
        if (KittenVoice.IsInstalled) names.AddRange(KittenVoice.Names);
        try
        {
            foreach (var v in WinRtSynth.AllVoices)
            {
                if (!string.IsNullOrWhiteSpace(v.DisplayName) && !names.Contains(v.DisplayName, StringComparer.OrdinalIgnoreCase))
                    names.Add(v.DisplayName);
            }
        }
        catch { /* fallback below */ }

        try
        {
            using var sapi = new SapiSynth();
            foreach (var v in sapi.GetInstalledVoices())
            {
                if (v.Enabled && !string.IsNullOrWhiteSpace(v.VoiceInfo.Name) &&
                    !names.Contains(v.VoiceInfo.Name, StringComparer.OrdinalIgnoreCase))
                    names.Add(v.VoiceInfo.Name);
            }
        }
        catch { /* ignore missing SAPI */ }

        return names;
    }

    internal static string CleanForSpeech(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        string text = raw;
        text = Regex.Replace(text, @"```[\s\S]*?```", " See the code shown on screen. ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\[([^\]]+)\]\((?:[^)]+)\)", "$1", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"https?://\S+", "the link", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[`*_~#>]+", "", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"(?m)^\s*[-•]\s+", "", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\s+", " ").Trim();

        if (text.Length > MaxSpokenChars)
        {
            int cut = text.LastIndexOfAny(['.', '!', '?', ' '], MaxSpokenChars - 1);
            if (cut < MaxSpokenChars / 2) cut = MaxSpokenChars;
            text = text[..cut].TrimEnd(' ', ',', ';') + "...";
        }
        return text;
    }

    internal static IEnumerable<string> Phrases(string text)
    {
        // Keep short replies together for natural intonation. Bound the number of
        // phonemes in long paragraphs and avoid cutting numbers at a decimal point.
        while (text.Length > 170)
        {
            int split = -1;
            for (int i = 169; i >= 36; i--)
            {
                if (!char.IsWhiteSpace(text[i])) continue;
                if (split < 0) split = i;
                if (text[i - 1] is '.' or '?' or '!' or ';' or ',') { split = i; break; }
            }
            if (split < 0) break;
            yield return text[..split].Trim();
            text = text[split..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    internal static async Task<short[]?> PrepareEnglishAsync(string text, string? voice, int rate, CancellationToken ct)
    {
        if (WindowPrivacy.Enabled || !KittenVoice.Selected(voice) || !KittenVoice.IsInstalled ||
            ContainsTamil(text) || text.Length > 170) return null;
        try { return await KittenVoice.SynthesizeAsync(text, voice, rate, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ct.ThrowIfCancellationRequested();
            return null; // Optional pack missing or incompatible. Windows speech remains available.
        }
    }

    internal Task PlayPreparedAsync(short[] pcm, CancellationToken ct) =>
        RunOutputAsync(token => PlayKittenAsync(pcm, token), ct);

    private async Task PlayKittenAsync(short[] pcm, CancellationToken ct)
    {
        byte[] bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray();
        try
        {
            using var data = new MemoryStream(bytes, writable: false);
            using var wave = new RawSourceWaveStream(data, new WaveFormat(KittenVoice.SampleRate, 16, 1));
            await PlayAsync(wave, ct).ConfigureAwait(false);
        }
        finally { Array.Clear(bytes); }
    }

    internal async Task SpeakAsync(string rawText, string? voiceName, int rate, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string clean = CleanForSpeech(rawText);
        if (clean.Length == 0) return;
        await RunOutputAsync(token => customBackend != null
            ? customBackend(clean, voiceName, rate, token)
            : SpeakNativeAsync(clean, voiceName, rate, token), ct).ConfigureAwait(false);
    }

    private async Task RunOutputAsync(Func<CancellationToken, Task> produce, CancellationToken ct)
    {
        int request = CancelPrevious();
        await speakGate.WaitAsync(ct).ConfigureAwait(false);
        CancellationTokenSource? session = null;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Interlocked.Exchange(ref activeSpeak, session);
            // Mute or Private may have been selected while the preceding reply stopped.
            if (request != Volatile.Read(ref requestId) || (customBackend == null && WindowPrivacy.Enabled)) return;
            SetSpeaking(true);

            await produce(session.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || session?.IsCancellationRequested == true)
        {
            ct.ThrowIfCancellationRequested();
        }
        catch (ObjectDisposedException) when (disposed || ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            Meter(0);
            SetSpeaking(false);
            if (session != null)
            {
                Interlocked.CompareExchange(ref activeSpeak, null, session);
                session.Dispose();
            }
            if (!disposed) speakGate.Release();
        }
    }

    internal void Stop() => CancelPrevious();

    internal Task PlayClipAsync(byte[] audio, CancellationToken ct) => RunOutputAsync(async token =>
    {
        using var data = new MemoryStream(audio, writable: false);
        using var wave = new RawSourceWaveStream(data, new WaveFormat(16000, 16, 1));
        await PlayAsync(wave, token).ConfigureAwait(false);
    }, ct);

    internal Task StreamApprovedAsync(Func<Action<byte[]>, CancellationToken, Task> receive, CancellationToken ct) =>
        RunOutputAsync(async token =>
        {
            var buffer = new BufferedWaveProvider(new WaveFormat(24000, 16, 1))
            {
                BufferLength = GeminiLive.MaxOutputBytes, ReadFully = true
            };
            using var output = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task? playback = null;
            try
            {
                await receive(block =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        buffer.AddSamples(block, 0, block.Length);
                        playback ??= PlayAsync(buffer, output.Token);
                        if (playback.IsFaulted) throw new InvalidOperationException("Check your playback device.");
                    }
                    finally { Array.Clear(block); }
                }, token).ConfigureAwait(false);
                buffer.ReadFully = false;
                if (playback != null) await playback.ConfigureAwait(false);
            }
            finally
            {
                output.Cancel();
                if (playback != null)
                    try { await playback.ConfigureAwait(false); } catch (Exception) when (output.IsCancellationRequested) { }
                buffer.ClearBuffer();
            }
        }, ct);

    private int CancelPrevious()
    {
        int request = Interlocked.Increment(ref requestId);
        var current = Volatile.Read(ref activeSpeak);
        if (current != null)
        {
            try { current.Cancel(); }
            catch (ObjectDisposedException) { /* already finished */ }
        }
        return request;
    }

    private void SetSpeaking(bool value)
    {
        Volatile.Write(ref speaking, value);
        SpeakingChanged?.Invoke(value);
    }

    private async Task SpeakNativeAsync(string text, string? voiceName, int rate, CancellationToken ct)
    {
        foreach (string part in Phrases(text))
        {
            ct.ThrowIfCancellationRequested();
            if (WindowPrivacy.Enabled) return;
            var pcm = await PrepareEnglishAsync(part, voiceName, rate, ct).ConfigureAwait(false);
            if (pcm == null)
                await SpeakFallbackAsync(part, voiceName, rate, ct).ConfigureAwait(false);
            else
            {
                try { await PlayKittenAsync(pcm, ct).ConfigureAwait(false); }
                finally { Array.Clear(pcm); }
            }
        }
    }

    private async Task SpeakFallbackAsync(string text, string? voiceName, int rate, CancellationToken ct)
    {
        bool tamil = ContainsTamil(text);
        bool playing = false;
        if (KittenVoice.Selected(voiceName)) voiceName = null;
        try
        {
            if (tamil)
            {
                using var pcm = await PiperTamil.SynthesizeAsync(text, rate, ct).ConfigureAwait(false);
                if (pcm != null)
                {
                    try
                    {
                        using var wave = new RawSourceWaveStream(pcm, new WaveFormat(PiperTamil.SampleRate, 16, 1));
                        playing = true;
                        await PlayAsync(wave, ct).ConfigureAwait(false);
                    }
                    finally { Array.Clear(pcm.GetBuffer()); }
                    return;
                }
            }

            using var synth = new WinRtSynth();
            if (tamil)
            {
                var voice = WindowsTamilVoice();
                if (voice == null) return;
                synth.Voice = voice;
            }
            else if (!string.IsNullOrWhiteSpace(voiceName))
            {
                var match = WinRtSynth.AllVoices.FirstOrDefault(v =>
                    v.DisplayName.Equals(voiceName, StringComparison.OrdinalIgnoreCase) ||
                    v.DisplayName.Contains(voiceName, StringComparison.OrdinalIgnoreCase));
                if (match != null) synth.Voice = match;
            }
            else
            {
                var preferred = WinRtSynth.AllVoices.FirstOrDefault(v =>
                    v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));
                if (preferred != null) synth.Voice = preferred;
            }
            synth.Options.SpeakingRate = Math.Clamp(1.0 + rate * 0.08, 0.6, 2.0);

            using var speechStream = await synth.SynthesizeTextToStreamAsync(text).AsTask(ct).ConfigureAwait(false);
            using var netStream = speechStream.AsStreamForRead();
            using var reader = new WaveFileReader(netStream);
            playing = true;
            await PlayAsync(reader, ct).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException) { throw; }
        catch when (!playing)
        {
            if (tamil) return; // Text only if there is no working local Tamil voice.
            // Fallback to SAPI5 if WinRT OneCore audio fails on this session.
        }

        await Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            using var sapi = new SapiSynth();
            using var audio = new MemoryStream();
            sapi.SetOutputToWaveStream(audio);
            sapi.Rate = Math.Clamp(rate, -10, 10);
            if (!string.IsNullOrWhiteSpace(voiceName))
            {
                var match = sapi.GetInstalledVoices()
                    .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Name.Contains(voiceName, StringComparison.OrdinalIgnoreCase));
                if (match != null) sapi.SelectVoice(match.VoiceInfo.Name);
            }
            using var reg = ct.Register(() =>
            {
                try { sapi.SpeakAsyncCancelAll(); } catch { /* ignore */ }
            });
            try
            {
                var prompt = sapi.SpeakAsync(text);
                while (!prompt.IsCompleted)
                    await Task.Delay(30, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                sapi.SetOutputToNull();
                audio.Position = 0;
                using var reader = new WaveFileReader(audio);
                await PlayAsync(reader, ct).ConfigureAwait(false);
            }
            finally { Array.Clear(audio.GetBuffer()); }
        }, ct).ConfigureAwait(false);
    }

    internal sealed class MeteredAudio(IWaveProvider source, Action<int> report) : IWaveProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;
        public int Read(byte[] buffer, int offset, int count)
        {
            int read = source.Read(buffer, offset, count);
            if (read >= 2 && WaveFormat.BitsPerSample == 16)
                report(VadSegmenter.ComputeLevelPercent(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(
                    buffer.AsSpan(offset, read))));
            return read;
        }
    }

    private async Task PlayAsync(IWaveProvider audio, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (WindowPrivacy.Enabled) return;
        using var output = new WaveOutEvent { DesiredLatency = 100, NumberOfBuffers = 3 };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null) done.TrySetException(e.Exception);
            else done.TrySetResult();
        };
        output.Init(new MeteredAudio(audio, Meter));
        var sync = new object();
        using var reg = ct.Register(() =>
        {
            lock (sync)
            {
                try { output.Stop(); } catch { /* device already closed */ }
                done.TrySetCanceled(ct);
            }
        });
        lock (sync)
        {
            ct.ThrowIfCancellationRequested();
            if (WindowPrivacy.Enabled) return;
            output.Play();
            PlaybackStarted?.Invoke();
        }
        await done.Task.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        if (speakGate.Wait(TimeSpan.FromSeconds(1)))
        {
            speakGate.Release();
            speakGate.Dispose();
        }
    }
}
