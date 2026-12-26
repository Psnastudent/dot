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
        text = Regex.Replace(text, @"https?://\S+", "the link", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\[([^\]]+)\]\((?:[^)]+)\)", "$1", RegexOptions.CultureInvariant);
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

    internal async Task SpeakAsync(string rawText, string? voiceName, int rate, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string clean = CleanForSpeech(rawText);
        if (clean.Length == 0) return;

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

            if (customBackend != null)
            {
                await customBackend(clean, voiceName, rate, session.Token).ConfigureAwait(false);
            }
            else
            {
                await SpeakNativeAsync(clean, voiceName, rate, session.Token).ConfigureAwait(false);
            }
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

    private static async Task SpeakNativeAsync(string text, string? voiceName, int rate, CancellationToken ct)
    {
        bool tamil = ContainsTamil(text);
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
            await PlayAsync(reader, ct).ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            if (tamil) return; // Text only if there is no working local Tamil voice.
            // Fallback to SAPI5 if WinRT OneCore audio fails on this session.
        }

        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var sapi = new SapiSynth();
            sapi.SetOutputToDefaultAudioDevice();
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
            var prompt = sapi.SpeakAsync(text);
            while (!prompt.IsCompleted)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(30);
            }
        }, ct).ConfigureAwait(false);
    }

    private static async Task PlayAsync(IWaveProvider audio, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (WindowPrivacy.Enabled) return;
        using var output = new WaveOutEvent();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null) done.TrySetException(e.Exception);
            else done.TrySetResult();
        };
        output.Init(audio);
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
