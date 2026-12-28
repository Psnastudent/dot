using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;
using Whisper.net;

namespace Dot.Skydive;

internal sealed record WhisperModelOption(string FileName, string DisplayName, string DownloadText, string SizeText);

/// <summary>Local Whisper.net speech recognizer + NAudio VAD capture tuned for Core i3 CPUs.</summary>
internal sealed class WhisperSpeechEngine : IDisposable
{
    internal const string DefaultPrompt =
        "Dot, Chrome, Spotify, WhatsApp, pattu podu, open pannu, close pannu, niruthu, scroll.";

    internal static readonly WhisperModelOption[] SupportedModels =
    [
        new("ggml-base.en-q5_1.bin", "Fast English + Tanglish (59 MB)", "Download (59 MB)", "~59 MB"),
        new("ggml-base-q5_1.bin", "Tamil + English Multilingual (57 MB)", "Download (57 MB)", "~57 MB"),
        new("ggml-small.en-q5_1.bin", "High Accuracy English (190 MB)", "Download (190 MB)", "~190 MB")
    ];

    internal static string BuildContextPrompt(IReadOnlyDictionary<string, string>? contacts, IEnumerable<string>? visibleLabels)
    {
        var sb = new StringBuilder(DefaultPrompt);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // User-taught names take priority even when the contact list is long.
        if (visibleLabels != null)
        {
            foreach (string raw in visibleLabels)
            {
                string clean = (raw ?? "").Trim();
                if (clean.StartsWith("Open ", StringComparison.OrdinalIgnoreCase) &&
                    clean.EndsWith(" profile", StringComparison.OrdinalIgnoreCase))
                    clean = clean[5..^8].Trim();
                if (!SkydiveSettings.IsName(clean) || !seen.Add(clean)) continue;
                if (sb.Length + clean.Length + 2 > 260) break;
                sb.Append(", ").Append(clean);
            }
        }

        if (contacts != null)
        {
            foreach (string key in contacts.Keys)
            {
                string clean = (key ?? "").Trim();
                if (!SkydiveSettings.IsName(clean) || !seen.Add(clean)) continue;
                if (sb.Length + clean.Length + 2 > 260) break;
                sb.Append(", ").Append(clean);
            }
        }
        return sb.ToString();
    }

    internal const string BaseEnQ5Url =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en-q5_1.bin";

    internal const long MinimumValidModelBytes = 25_000_000;

    private readonly string explicitPath;
    private readonly Func<string>? selectedModelName;
    internal delegate Task CaptureSource(string id, Action? ready, Func<short[], bool> process, CancellationToken ct, CancellationToken finish);
    private readonly CaptureSource captureSource = AudioInput.CaptureAsync;
    private readonly Func<float[], CancellationToken, Task<string>>? previewDecoder;
    private readonly SemaphoreSlim modelGate = new(1, 1);
    private WhisperFactory? factory;
    private string? loadedPath;
    private volatile bool disposed;

    internal WhisperSpeechEngine(string? modelPath = null, CaptureSource? capture = null,
        Func<float[], CancellationToken, Task<string>>? previewDecoder = null)
    {
        explicitPath = modelPath ?? "";
        if (capture != null) captureSource = capture;
        this.previewDecoder = previewDecoder;
    }

    internal WhisperSpeechEngine(Func<string> selectedModel)
    {
        explicitPath = "";
        selectedModelName = selectedModel;
    }

    internal string ModelPath => !string.IsNullOrEmpty(explicitPath)
        ? explicitPath
        : ResolveModelPath(selectedModelName?.Invoke() ?? SkydiveSettings.DefaultWhisperModel);

    internal bool IsModelReady => IsValidModelFile(ModelPath);

    internal static bool IsEnglishOnlyModel(string? modelNameOrPath)
    {
        string file = Path.GetFileName((modelNameOrPath ?? "").Trim());
        return file.Length == 0 || file.Contains(".en", StringComparison.OrdinalIgnoreCase);
    }

    internal static WhisperModelOption FindOption(string? modelName)
    {
        string file = Path.GetFileName((modelName ?? "").Trim());
        return SupportedModels.FirstOrDefault(m => m.FileName.Equals(file, StringComparison.OrdinalIgnoreCase))
            ?? SupportedModels[0];
    }

    internal static string ResolveModelDownloadUrl(string? modelNameOrPath)
    {
        var option = FindOption(modelNameOrPath);
        return "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + option.FileName;
    }

    internal static bool IsValidModelFile(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length >= MinimumValidModelBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static string ResolveModelPath(string modelName)
    {
        string safeName = Path.GetFileName(string.IsNullOrWhiteSpace(modelName)
            ? SkydiveSettings.DefaultWhisperModel
            : modelName.Trim());

        string localModels = Path.Combine(AppContext.BaseDirectory, "models", safeName);
        if (IsValidModelFile(localModels)) return localModels;

        string repoModels = Path.Combine(@"D:\wt\Dot\models", safeName);
        if (IsValidModelFile(repoModels)) return repoModels;

        return Directory.Exists(@"D:\wt\Dot") ? repoModels : localModels;
    }

    internal static async Task EnsureModelDownloadedAsync(string? targetPath = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string dest = string.IsNullOrWhiteSpace(targetPath)
            ? ResolveModelPath(SkydiveSettings.DefaultWhisperModel)
            : targetPath;
        if (IsValidModelFile(dest))
        {
            progress?.Report(1.0);
            return;
        }

        string url = ResolveModelDownloadUrl(dest);
        string dir = Path.GetDirectoryName(Path.GetFullPath(dest))!;
        Directory.CreateDirectory(dir);
        string tmp = dest + ".downloading";
        if (File.Exists(tmp)) File.Delete(tmp);

        try
        {
            using var http = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseCookies = false
            }) { Timeout = TimeSpan.FromMinutes(10) };

            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? total = response.Content.Headers.ContentLength;

            await using (var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long written = 0;
                while (true)
                {
                    int read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read == 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    written += read;
                    if (total is > 0) progress?.Report(Math.Clamp((double)written / total.Value, 0, 0.99));
                }
            }

            if (!IsValidModelFile(tmp))
                throw new InvalidOperationException("Downloaded Whisper model was incomplete.");

            File.Move(tmp, dest, overwrite: true);
            progress?.Report(1.0);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    internal static IReadOnlyList<MicrophoneOption> Microphones() => AudioInput.Enumerate();

    internal Task<float[]> CaptureUtteranceAsync(Action? ready, Action<int>? level,
        TimeSpan initialSilenceTimeout, CancellationToken ct, int focusMode = 1,
        string microphoneId = "", ConversationLanguage? language = null, Action<string>? preview = null,
        Action<int>? endpointMs = null, Action? interrupt = null, Func<int>? outputLevel = null) =>
        Task.Run(() => CaptureAsync(ready, level, initialSilenceTimeout, ct, focusMode, microphoneId,
            language, preview, endpointMs, interrupt, outputLevel, null, default), ct);

    internal Task CaptureNotesAsync(Action ready, Action<int> level, Action<string>? preview,
        Action<string> final, Action<int> endpointMs, Action<int> recognitionMs, string microphoneId,
        ConversationLanguage language, int focusMode, CancellationToken ct, CancellationToken finish = default) =>
        Task.Run(async () =>
        {
            if (!ConversationReady(language))
                throw new InvalidOperationException("Download the selected multilingual voice model in Skydive before taking live notes.");
            await using var notes = new AudioNotes((audio, token) => TranscribeConversationAsync(audio, language, token, notes: true),
                final, recognitionMs, ct);
            try
            {
                await CaptureAsync(ready, level, TimeSpan.Zero, ct, focusMode, microphoneId, language, preview,
                    endpointMs, null, null, notes, finish).ConfigureAwait(false);
            }
            finally
            {
                // Flush accepted phrases on Stop, overload and device loss. Mute
                // and lock revoke the recording token and must never publish more.
                if (!ct.IsCancellationRequested) await notes.FinishAsync().ConfigureAwait(false);
            }
        }, ct);

    private readonly SemaphoreSlim micGate = new(1, 1);

    private async Task<float[]> CaptureAsync(Action? ready, Action<int>? level, TimeSpan timeout,
        CancellationToken ct, int focusMode, string microphoneId, ConversationLanguage? language,
        Action<string>? preview, Action<int>? endpointMs, Action? interrupt, Func<int>? outputLevel,
        AudioNotes? notes, CancellationToken finish)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await micGate.WaitAsync(ct).ConfigureAwait(false);
        var vad = new VadSegmenter(focusMode: focusMode, adaptive: true, preRollFrames: language != null ? 20 : 16,
            maxSeconds: notes == null ? 25 : 16);
        try
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            Task<string> DecodePreview(float[] audio, CancellationToken token)
            {
                string path = language is { } lang ? ConversationPath(lang) : ModelPath;
                string code = language is { } pref ? ConversationLanguageCode(pref) : IsEnglishOnlyModel(path) ? "en" : "auto";
                return DecodeAsync(audio, path, code, null, false, token, partial: true);
            }
            await using var interim = preview == null ? null : new AudioPreview(previewDecoder ?? DecodePreview, preview, ct);
            var echo = interrupt == null ? null : new PlaybackGate();
            long start = Environment.TickCount64, nextMeter = 0;
            long initialSamples = 0;
            bool silenceTimeout = false;
            float[] utterance = [];
            bool ProcessFrame(short[] samples)
            {
                ct.ThrowIfCancellationRequested();
                notes?.Check();
                long now = Environment.TickCount64;
                int volume = vad.ComputeFocusedLevelPercent(samples);
                if (now >= nextMeter)
                {
                    level?.Invoke(volume);
                    nextMeter = now + 70;
                }
                if (interrupt != null && !echo!.Allow(volume, outputLevel?.Invoke() ?? 0))
                    Array.Clear(samples);
                var state = vad.Accept(samples);
                if (state == VadState.Silent)
                {
                    if (notes != null) return false;
                    initialSamples += samples.Length;
                    silenceTimeout = !vad.HasPendingOnset &&
                        Math.Max(now - start, initialSamples / 16) >= Math.Max(timeout.TotalMilliseconds, 3000);
                    return silenceTimeout;
                }
                if (interrupt != null)
                {
                    interrupt();
                    interrupt = null;
                }
                if (state == VadState.Speaking)
                {
                    if (notes?.IsBusy != true) interim?.Update(vad);
                    return false;
                }
                interim?.Cancel();
                if (state == VadState.Truncated && notes == null)
                    throw new IncompleteUtteranceException("That phrase ran past the recording limit. Please repeat it in shorter steps.");
                if (state == VadState.Completed) endpointMs?.Invoke(vad.SilenceMs);
                if (notes == null)
                {
                    utterance = vad.TakeFloat32();
                    return true;
                }

                // Carry a short overlap only across a forced duration cut. Natural
                // pauses may contain intentional repetitions, which must survive.
                bool cut = state == VadState.Truncated && vad.SilenceMs < 200;
                notes.Post(vad.TakeFloat32(), cut);
                return false;
            }

            try
            {
                await captureSource(microphoneId, ready, ProcessFrame, ct, finish).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                Array.Clear(utterance);
                throw;
            }
            if (notes == null && !silenceTimeout && utterance.Length == 0)
                throw new IncompleteUtteranceException("Recording ended before the end of your phrase. Please repeat the whole request.");
            if (notes != null && vad.HasVoice)
            {
                interim?.Cancel();
                notes.Post(vad.TakeFloat32(), false);
            }
            return utterance;
        }
        finally
        {
            vad.Reset();
            micGate.Release();
        }
    }

    internal static string ConversationModel(ConversationLanguage language, string selected) =>
        language == ConversationLanguage.English ? selected : "ggml-base-q5_1.bin";

    internal static string ConversationLanguageCode(ConversationLanguage language) => language switch
    {
        ConversationLanguage.Tamil => "ta",
        ConversationLanguage.English => "en",
        _ => "auto"
    };

    private string ConversationPath(ConversationLanguage language) =>
        explicitPath.Length > 0 ? explicitPath :
        ResolveModelPath(ConversationModel(language, selectedModelName?.Invoke() ?? SkydiveSettings.DefaultWhisperModel));

    internal bool ConversationReady(ConversationLanguage language) =>
        IsValidModelFile(ConversationPath(language)) &&
        (language == ConversationLanguage.English || !IsEnglishOnlyModel(ConversationPath(language)));

    // The same factory is reused for subsequent turns. Conversation never receives
    // the contacts, app names or command vocabulary used by the automation recognizer.
    internal Task<string> TranscribeConversationAsync(float[] samples16k, ConversationLanguage language, CancellationToken ct, bool notes = false) =>
        DecodeAsync(samples16k, ConversationPath(language), ConversationLanguageCode(language),
            language switch
            {
                ConversationLanguage.Tamil => "தமிழில் இயல்பான உரையாடல்.",
                ConversationLanguage.Tanglish => "தமிழ் மற்றும் English.",
                _ => null
            }, commandMode: false, ct, notes: notes);

    internal Task<string> TranscribeAsync(float[] samples16k, string? promptHint, CancellationToken ct)
    {
        string path = ModelPath;
        return DecodeAsync(samples16k, path, IsEnglishOnlyModel(path) ? "en" : "auto",
            string.IsNullOrWhiteSpace(promptHint) ? DefaultPrompt : promptHint, commandMode: true, ct);
    }

    private async Task<string> DecodeAsync(float[] samples16k, string path, string language,
        string? prompt, bool commandMode, CancellationToken ct, bool partial = false, bool notes = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();
        if (samples16k.Length < 1600) return "";

        if (!IsValidModelFile(path))
        {
            var option = FindOption(path);
            throw new InvalidOperationException(
                $"Skydive Whisper model is not downloaded yet. Click Download Voice Model in Skydive ({option.SizeText}).");
        }

        await modelGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (factory == null || !string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase))
            {
                ClearFactory();
                factory = WhisperFactory.FromPath(path);
                loadedPath = path;
            }

            int threads = Math.Clamp(Environment.ProcessorCount - 1, 2, 4);
            var builder = factory.CreateBuilder()
                .WithLanguage(language)
                .WithThreads(threads)
                .WithNoContext()
                .WithTemperature(0.0f)
                .WithProbabilities()
                .WithNoSpeechThreshold(0.50f)
                .WithLogProbThreshold(-0.90f);
            if (partial)
            {
                builder.WithGreedySamplingStrategy(g => g.WithBestOf(1)).WithTemperatureInc(0)
                    .WithSingleSegment().WithMaxTokensPerSegment(96).WithAudioContextSize(512);
            }
            else
            {
                builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(2));
                if (commandMode || samples16k.Length <= 4 * 16000) builder.WithSingleSegment();
                // Limit only short utterances on the quantized multilingual base
                // model. Preserve beam search, all samples and full context for
                // long dictation, arbitrary custom models and command recognition.
                if (!commandMode && samples16k.Length <= 4 * 16000 &&
                    Path.GetFileName(path).Equals("ggml-base-q5_1.bin", StringComparison.OrdinalIgnoreCase))
                    builder.WithAudioContextSize(768);
            }
            if (!string.IsNullOrEmpty(prompt)) builder.WithPrompt(prompt);

            await using var processor = builder.Build();
            var transcript = new FinalTranscript(allowFragments: partial || notes);
            await foreach (var seg in processor.ProcessAsync(samples16k, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                transcript.Add(seg.Text, seg.Probability, seg.NoSpeechProbability, commandMode);
            }
            ct.ThrowIfCancellationRequested();
            return transcript.Finish();
        }
        finally
        {
            modelGate.Release();
        }
    }

    internal static bool IsLikelyNoiseHallucination(string rawText, float probability, float noSpeechProbability, bool commandMode = false)
    {
        string text = CleanTranscript(rawText);
        if (text.Length == 0) return true;
        if (noSpeechProbability > 0.65f || probability < 0.25f) return true;
        if (commandMode && ContainsUnsupportedScript(text)) return true;

        string lower = text.TrimEnd('.', '!', '?', ',').Trim().ToLowerInvariant();
        if (lower is "thank you" or "thanks for watching" or "thank you for watching"
            or "you" or "bye" or "bye bye" or "mbc" or "subtitles by")
        {
            return probability < 0.65f || noSpeechProbability > 0.35f;
        }
        return false;
    }

    private static bool ContainsUnsupportedScript(string text)
    {
        foreach (char c in text)
        {
            // Hangul / CJK / Kana / Cyrillic / Arabic hallucinations from short noisy Tanglish clips
            if ((c >= '\u1100' && c <= '\u11FF') ||
                (c >= '\u3040' && c <= '\u30FF') ||
                (c >= '\u4E00' && c <= '\u9FFF') ||
                (c >= '\uAC00' && c <= '\uD7AF') ||
                (c >= '\u0400' && c <= '\u04FF') ||
                (c >= '\u0600' && c <= '\u06FF'))
                return true;
        }
        return false;
    }

    private static readonly Regex Annotation = new(@"\[[^\]]+\]|\((?:music|silence|applause|laughter|noise)[^)]*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool ContainsAnnotation(string raw) => Annotation.IsMatch(raw);

    internal static string CleanTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string cleaned = Annotation.Replace(raw, "");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned;
    }

    private void ClearFactory()
    {
        factory?.Dispose();
        factory = null;
        loadedPath = null;
    }

    internal void UnloadModel() => _ = ReleaseFactoryAsync();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // A native decode can still be unwinding. Never block WPF or dispose
        // a semaphore underneath its finally/release path.
        _ = ReleaseFactoryAsync();
    }

    private async Task ReleaseFactoryAsync()
    {
        await modelGate.WaitAsync().ConfigureAwait(false);
        try { ClearFactory(); }
        finally { modelGate.Release(); }
    }
}
