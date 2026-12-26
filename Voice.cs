using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using Dot.Skydive;

namespace Dot;

internal sealed class Voice : IDisposable
{
    private const string OutputError = "Check your Windows playback device and installed text-to-speech voices.";
    private readonly Action<SpeechRecognitionEngine> connectInput;
    private readonly Action<SpeechSynthesizer> connectOutput;
    private SpeechSynthesizer? speaker;
    private readonly SkydiveSpeaker tamil = new();
    private Prompt? playing;
    private readonly SemaphoreSlim microphone = new(1, 1);
    private CancellationTokenSource? listening;
    private bool disposed;

    public Voice() : this(engine => engine.SetInputToDefaultAudioDevice(),
        synth => synth.SetOutputToDefaultAudioDevice()) { }

    internal Voice(Action<SpeechRecognitionEngine> input, Action<SpeechSynthesizer> output)
    {
        connectInput = input;
        connectOutput = output;
    }

    public event Action<string>? PlaybackFailed;
    internal event Action? PlaybackEnded;
    internal bool Speaking => Volatile.Read(ref playing) != null || tamil.IsSpeaking;

    internal async Task WaitForWakeAsync(Func<int> sensitivity, Action ready, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await microphone.WaitAsync(ct);
        try
        {
            await Task.Run(async () =>
            {
                using var detector = new Wake.WakeDetector();
                ct.ThrowIfCancellationRequested();
                using var mic = new NAudio.Wave.WaveInEvent
                {
                    WaveFormat = new NAudio.Wave.WaveFormat(Wake.WakeDetector.Rate, 16, 1),
                    BufferMilliseconds = Wake.WakeDetector.FrameMilliseconds, NumberOfBuffers = 4
                };
                var frames = System.Threading.Channels.Channel.CreateBounded<byte[]>(8);
                mic.DataAvailable += (_,e) =>
                {
                    byte[] frame = e.Buffer[..e.BytesRecorded];
                    if (!frames.Writer.TryWrite(frame)) Array.Clear(frame);
                    Array.Clear(e.Buffer,0,e.BytesRecorded);
                };
                mic.RecordingStopped += (_,e) => frames.Writer.TryComplete(e.Exception);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    mic.StartRecording();
                    ready();
                    await foreach (var frame in frames.Reader.ReadAllAsync(ct))
                    {
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            if (detector.Accept(frame,frame.Length,sensitivity())) return;
                        }
                        finally { Array.Clear(frame); }
                    }
                    throw new InvalidOperationException("Microphone disconnected.");
                }
                finally
                {
                    frames.Writer.TryComplete();
                    mic.StopRecording();
                    while (frames.Reader.TryRead(out var pending)) Array.Clear(pending);
                }
            },ct);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Hey Dot paused. Check the microphone, Windows permissions and the Vosk model on D:.",ex);
        }
        finally { microphone.Release(); }
    }

    public async Task<VoiceInput> DictateAsync(Action ready, CancellationToken ct,
        Action<int>? level = null, Action? checking = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        if (listening != null) throw new InvalidOperationException("Dot is already listening.");
        Stop();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
        listening = session;
        try
        {
            // Loading the installed speech package can take time. Keep the dispatcher free.
            await microphone.WaitAsync(session.Token);
            try { return await Task.Run(() => ListenAsync(ready, session.Token, level, checking), session.Token); }
            finally { microphone.Release(); }
        }
        finally { listening = null; }
    }

    private async Task<VoiceInput> ListenAsync(Action ready, CancellationToken ct, Action<int>? level, Action? checking)
    {
        string hint = "Install a Windows speech recognition language pack in Settings, then try again.";
        int peak = -1;
        try
        {
            var recognizer = SpeechRecognitionEngine.InstalledRecognizers()
                .OrderByDescending(r => r.Culture.TwoLetterISOLanguageName == "en")
                .ThenByDescending(r => r.Culture.Equals(CultureInfo.CurrentUICulture))
                .First();
            using var engine = new SpeechRecognitionEngine(recognizer);
            engine.LoadGrammar(new DictationGrammar());
            if (recognizer.Culture.TwoLetterISOLanguageName == "en")
                engine.LoadGrammar(VoiceApps.Grammar(recognizer.Culture));
            engine.InitialSilenceTimeout = TimeSpan.FromSeconds(8);
            engine.BabbleTimeout = TimeSpan.FromSeconds(8);
            engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(1200);
            engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(1600);
            engine.MaxAlternates = 4;
            long nextLevel = 0;
            engine.AudioLevelUpdated += (_, e) =>
            {
                peak = Math.Max(peak, e.AudioLevel);
                long now = Environment.TickCount64;
                if (now < nextLevel || ct.IsCancellationRequested) return;
                nextLevel = now + 75;
                level?.Invoke(e.AudioLevel);
            };
            RecognitionResult? rejected = null;
            engine.SpeechRecognitionRejected += (_, e) => rejected = e.Result;
            var done = new TaskCompletionSource<RecognizeCompletedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            engine.RecognizeCompleted += (_, e) => done.TrySetResult(e);

            hint = "Check your default microphone and allow desktop apps to use it in Windows privacy settings.";
            ct.ThrowIfCancellationRequested();
            connectInput(engine);
            ct.ThrowIfCancellationRequested();
            engine.RecognizeAsync(RecognizeMode.Single);
            ready();
            RecognizeCompletedEventArgs result;
            try
            {
                result = await done.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                engine.RecognizeAsyncCancel();
                throw;
            }
            ct.ThrowIfCancellationRequested();
            if (result.Error != null) throw result.Error;
            var best = result.Result;
            engine.SetInputToNull();
            hint = "Speech processing stopped. Try the microphone test in Settings.";
            var other = SecondReading(best ?? rejected, checking, ct);
            ct.ThrowIfCancellationRequested();
            return VoiceInput.Resolve(best?.Text ?? "", best?.Confidence ?? 0, other.Text, other.Confidence,
                best?.Alternates.Select(a => a.Text).ToArray());
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (TimeoutException ex)
        {
            throw new TimeoutException(peak is >= 0 and < 3 ? "The microphone signal was very low. Check your Windows input device and volume."
                : "I couldn’t make out the words. Check the microphone level and try again.", ex);
        }
        catch (Exception ex) { throw new InvalidOperationException(hint, ex); }
    }

    // Use the same utterance Windows captured. No second microphone, file or network request.
    static (string Text, float Confidence) SecondReading(RecognitionResult? result, Action? checking, CancellationToken ct)
    {
        try
        {
            var audio = result?.Audio;
            if (audio == null || audio.Format.EncodingFormat != EncodingFormat.Pcm ||
                audio.Format.ChannelCount != 1 || audio.Format.BitsPerSample != 16 ||
                audio.Duration > TimeSpan.FromSeconds(30)) return ("", 0);
            ct.ThrowIfCancellationRequested();
            checking?.Invoke();
            using var data = new MemoryStream();
            try
            {
                audio.WriteToAudioStream(data);
                var pcm = data.ToArray();
                try { return Wake.LocalRecognition.Decode(pcm, audio.Format.SamplesPerSecond, ct); }
                finally { Array.Clear(pcm); }
            }
            finally { Array.Clear(data.GetBuffer()); }
        }
        catch (OperationCanceledException) { throw; }
        // Windows speech must still work if the optional model is missing or unavailable.
        catch (Exception) { return ("", 0); }
    }

    public void Speak(string text)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Stop();
        if (string.IsNullOrWhiteSpace(text)) return;
        if (SkydiveSpeaker.ContainsTamil(text))
        {
            _ = SpeakTamilAsync(text);
            return;
        }
        try
        {
            if (speaker == null)
            {
                speaker = new SpeechSynthesizer();
                connectOutput(speaker);
                speaker.SpeakCompleted += (_, e) =>
                {
                    if (Interlocked.CompareExchange(ref playing, null, e.Prompt) == e.Prompt && !disposed)
                        PlaybackEnded?.Invoke();
                    if (!disposed && !e.Cancelled && e.Error != null) PlaybackFailed?.Invoke(OutputError);
                };
            }
            var prompt = new Prompt(text);
            Volatile.Write(ref playing, prompt);
            speaker.SpeakAsync(prompt);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref playing, null);
            speaker?.Dispose();
            speaker = null;
            throw new InvalidOperationException(OutputError, ex);
        }
    }

    private async Task SpeakTamilAsync(string text)
    {
        try { await tamil.SpeakAsync(text, null, 0, CancellationToken.None); }
        catch (Exception) { if (!disposed) PlaybackFailed?.Invoke("Check the offline Tamil voice and Windows playback device."); }
        finally { if (!disposed) PlaybackEnded?.Invoke(); }
    }

    public void Stop()
    {
        tamil.Stop();
        speaker?.SpeakAsyncCancelAll();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        listening?.Cancel();
        Stop();
        tamil.Dispose();
        speaker?.Dispose();
        speaker = null;
    }
}
