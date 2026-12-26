using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dot.Assistant;
using NAudio.Wave;
using Whisper.net;

namespace Dot.Skydive;

internal sealed record WhisperModelOption(string FileName, string DisplayName, string DownloadText, string SizeText);

/// <summary>Local Whisper.net speech recognizer + NAudio VAD capture tuned for Core i3 CPUs.</summary>
internal sealed class WhisperSpeechEngine : IDisposable
{
    internal const string DefaultPrompt =
        "Dot, Chrome, Spotify, WhatsApp, song, pattu, play pannu, pattu podu, adutha pattu, niruthu, open pannu, close pannu, moodu, anuppu, volume kora, athigam pannu.";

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
    private readonly SemaphoreSlim modelGate = new(1, 1);
    private WhisperFactory? factory;
    private string? loadedPath;
    private bool disposed;

    internal WhisperSpeechEngine(string? modelPath = null)
    {
        explicitPath = modelPath ?? "";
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

    internal async Task<float[]> CaptureUtteranceAsync(Action? ready, Action<int>? level,
        TimeSpan initialSilenceTimeout, CancellationToken ct, int focusMode = 1)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ct.ThrowIfCancellationRequested();

        var frames = Channel.CreateBounded<byte[]>(32);
        using var mic = new WaveInEvent
        {
            WaveFormat = new WaveFormat(16_000, 16, 1),
            BufferMilliseconds = 40,
            NumberOfBuffers = 4
        };
        mic.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded <= 0) return;
            var copy = new byte[e.BytesRecorded];
            Buffer.BlockCopy(e.Buffer, 0, copy, 0, e.BytesRecorded);
            frames.Writer.TryWrite(copy);
        };
        mic.RecordingStopped += (_, e) => frames.Writer.TryComplete(e.Exception);

        var vad = new VadSegmenter(sampleRate: 16_000, preRollFrames: 12, endSilenceMs: 850, maxSeconds: 25, focusMode: focusMode);
        long startTick = Environment.TickCount64;
        long timeoutMs = (long)Math.Max(3000, initialSilenceTimeout.TotalMilliseconds);
        long nextLevelTick = 0;
        bool heardSpeech = false;

        try
        {
            mic.StartRecording();
            ready?.Invoke();

            await foreach (var raw in frames.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var samples = MemoryMarshal.Cast<byte, short>(raw.AsSpan());
                long now = Environment.TickCount64;
                if (now >= nextLevelTick)
                {
                    nextLevelTick = now + 70;
                    level?.Invoke(vad.ComputeFocusedLevelPercent(samples));
                }

                var state = vad.Accept(samples);
                if (state == VadState.Speaking) heardSpeech = true;
                if (state == VadState.Completed)
                    return vad.TakeFloat32();

                if (!heardSpeech && now - startTick > timeoutMs)
                    return [];
            }
            return heardSpeech ? vad.TakeFloat32() : [];
        }
        finally
        {
            frames.Writer.TryComplete();
            try { mic.StopRecording(); } catch { /* ignore stop errors during teardown */ }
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
    internal Task<string> TranscribeConversationAsync(float[] samples16k, ConversationLanguage language, CancellationToken ct) =>
        DecodeAsync(samples16k, ConversationPath(language), ConversationLanguageCode(language),
            language == ConversationLanguage.Tamil ? "தமிழில் இயல்பான உரையாடல்." : null, commandMode: false, ct);

    internal Task<string> TranscribeAsync(float[] samples16k, string? promptHint, CancellationToken ct)
    {
        string path = ModelPath;
        return DecodeAsync(samples16k, path, IsEnglishOnlyModel(path) ? "en" : "auto",
            string.IsNullOrWhiteSpace(promptHint) ? DefaultPrompt : promptHint, commandMode: true, ct);
    }

    private async Task<string> DecodeAsync(float[] samples16k, string path, string language,
        string? prompt, bool commandMode, CancellationToken ct)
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
            if (factory == null || !string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase))
            {
                factory?.Dispose();
                factory = WhisperFactory.FromPath(path);
                loadedPath = path;
            }

            int threads = Math.Clamp(Environment.ProcessorCount - 1, 2, 4);
            var builder = factory.CreateBuilder()
                .WithLanguage(language)
                .WithThreads(threads)
                .WithNoContext()
                .WithSingleSegment()
                .WithBeamSearchSamplingStrategy(b => b.WithBeamSize(2))
                .WithTemperature(0.0f)
                .WithProbabilities()
                .WithNoSpeechThreshold(0.50f)
                .WithLogProbThreshold(-0.90f);
            if (!string.IsNullOrEmpty(prompt)) builder.WithPrompt(prompt);

            await using var processor = builder.Build();
            var sb = new StringBuilder();
            await foreach (var seg in processor.ProcessAsync(samples16k, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(seg.Text)) continue;
                if (IsLikelyNoiseHallucination(seg.Text, seg.Probability, seg.NoSpeechProbability, commandMode)) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(seg.Text.Trim());
            }
            return CleanTranscript(sb.ToString());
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

    internal static string CleanTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string cleaned = Regex.Replace(raw, @"\[[^\]]+\]|\((?:music|silence|applause|laughter|noise)[^)]*\)", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned;
    }

    internal void UnloadModel()
    {
        if (!modelGate.Wait(0)) return;
        try
        {
            factory?.Dispose();
            factory = null;
            loadedPath = null;
        }
        finally
        {
            modelGate.Release();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (modelGate.Wait(TimeSpan.FromSeconds(2)))
        {
            try
            {
                factory?.Dispose();
                factory = null;
            }
            finally
            {
                modelGate.Release();
            }
        }
        modelGate.Dispose();
    }
}
