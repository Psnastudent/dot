using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;

namespace Dot.Skydive;

// Local KittenML 0.8 presets, using Nano INT8 on low-power PCs or Mini.
// Only the upstream model and preset embeddings are used. No server or Python runtime.
internal static class KittenVoice
{
    internal const int SampleRate = 24000;
    internal const string DefaultName = "Bella · KittenTTS";
    private static readonly Dictionary<string, string> Voices = new()
    {
        [DefaultName] = "expr-voice-2-f", ["Jasper · KittenTTS"] = "expr-voice-2-m",
        ["Luna · KittenTTS"] = "expr-voice-3-f", ["Bruno · KittenTTS"] = "expr-voice-3-m",
        ["Rosie · KittenTTS"] = "expr-voice-4-f", ["Hugo · KittenTTS"] = "expr-voice-4-m",
        ["Kiki · KittenTTS"] = "expr-voice-5-f", ["Leo · KittenTTS"] = "expr-voice-5-m"
    };
    internal static IEnumerable<string> Names => Voices.Keys;
    internal static bool Selected(string? name) => string.IsNullOrWhiteSpace(name) || Voices.ContainsKey(name);
    private static readonly string Folder = PiperTamil.FindFolder("kitten-voice");
    private static readonly string Engine = Directory.Exists(Path.Combine(Folder, "piper"))
        ? Path.Combine(Folder, "piper") : Path.Combine(PiperTamil.FindFolder("tamil-voice"), "piper");
    private static readonly string Library = Path.Combine(Folder, "onnxruntime.dll");
    private static readonly string Nano = Path.Combine(Folder, "nano", "kitten_tts_nano_v0_8.onnx");
    internal static readonly bool Compact = File.Exists(Nano) && File.Exists(Path.Combine(Folder, "nano", "voices.npz"));
    private static readonly string Model = Compact ? Nano : Path.Combine(Folder, "kitten_tts_mini_v0_8.onnx");
    private static readonly string Styles = Path.Combine(Path.GetDirectoryName(Model)!, "voices.npz");
    private static readonly string Espeak = Path.Combine(Engine, "espeak-ng.dll");
    internal static bool IsInstalled => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        File.Exists(Model) && File.Exists(Styles) && File.Exists(Library) && File.Exists(Espeak) &&
        File.Exists(Path.Combine(Engine, "espeak-ng-data", "en_dict"));

    // eSpeak's voice selection is global. Serialize synthesis, reuse a warm session
    // across sentences and release the model when the conversation goes quiet.
    private static readonly object Gate = new();
    private static InferenceSession? session;
    private static readonly Timer Release = new(ReleaseIdle);
    private static void ReleaseIdle(object? _)
    {
        lock (Gate)
        {
            long delay = IdleMs - (Environment.TickCount64 - lastUse);
            if (delay > 0) { Release.Change((int)delay, Timeout.Infinite); return; }
            session?.Dispose();
            session = null;
        }
    }
    private const int IdleMs = 45000;
    private static long lastUse;
    private static readonly Lazy<Phonemes> Native = new(LoadLibraries);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Initialize(int output, int buffer, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int options);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetVoice([MarshalAs(UnmanagedType.LPUTF8Str)] string language);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Phonemes(ref nint text, int encoding, int phonemeMode);

    private static void Verify(string path, string digest)
    {
        using var input = File.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(input)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The local KittenTTS pack failed verification.");
    }

    private static Phonemes LoadLibraries()
    {
        Verify(Library, "DEC964AB1EE36CC9B0AE247D13B376627992FC57DEC0454354017AB8FD84F1EA");
        Verify(Espeak, "9588480F8197DF62FD8461A8431F8EAEC6E8E7749C5FFCBE7FEE656FE40A2189");
        nint ort = NativeLibrary.Load(Library);
        NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (name, _, _) =>
            name is "onnxruntime" or "onnxruntime.dll" ? ort : 0);
        nint lib = NativeLibrary.Load(Espeak);
        T Export<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
        if (Export<Initialize>("espeak_Initialize")(2, 0, Engine, 0x8000) <= 0 ||
            Export<SetVoice>("espeak_SetVoiceByName")("en-us") != 0)
            throw new InvalidOperationException("English pronunciation data is unavailable.");
        return Export<Phonemes>("espeak_TextToPhonemes");
    }

    private static InferenceSession CreateSession()
    {
        Verify(Model, Compact ? "f7b0afcbee92870b32b8e0276d855b954dc25470c9f051b376ac7eee537c76fc"
            : "0f5bbae4fc4800c98dbc544a87ecfa79510de2fb8222db30d12e5bfe9177df91");
        Verify(Styles, Compact ? "8aa7cee235abb0739cb51e6559685f65a4dacd95568833d05699b1633f519b3f"
            : "40ad2638952b77b7b2f30127e2608e169fc69dd256b53bd8aaa3409a33193c42");
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Min(2, Environment.ProcessorCount), InterOpNumThreads = 1,
            EnableCpuMemArena = false, EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return new InferenceSession(Model, options);
    }

    // The 0.8 checkpoint's fixed character vocabulary and boundary IDs.
    private const string Vocabulary = "$;:,.!?¡¿—…\"«»\"\" ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz" +
        "ɑɐɒæɓʙβɔɕçɗɖðʤəɘɚɛɜɝɞɟʄɡɠɢʛɦɧħɥʜɨɪʝɭɬɫɮʟɱɯɰŋɳɲɴøɵɸθœɶʘɹɺɾɻʀʁɽʂʃʈʧʉʊʋⱱʌɣɤʍχʎʏʑʐʒʔʡʕʢǀǁǂǃˈˌːˑʼʴʰʱʲʷˠˤ˞↓↑→↗↘'̩'ᵻ";

    private static long[] Encode(string text, Phonemes phonemize)
    {
        var ipa = new StringBuilder();
        foreach (string part in Regex.Split(text, @"((?<!\d)[.,:;!?…—]+|[.,:;!?…—]+(?!\d))"))
        {
            var word = part.Trim();
            if (word.Length == 0) continue;
            if (char.IsPunctuation(word[0]) && word.All(char.IsPunctuation)) { ipa.Append(' ').Append(word); continue; }
            nint ptr = Marshal.StringToCoTaskMemUTF8(word);
            try
            {
                nint cursor = ptr;
                while (cursor != 0)
                {
                    nint before = cursor;
                    var result = phonemize(ref cursor, 1, 2);
                    if (result == 0 || before == cursor) break;
                    ipa.Append(' ').Append(Marshal.PtrToStringUTF8(result));
                }
            }
            finally { Marshal.ZeroFreeCoTaskMemUTF8(ptr); }
        }
        var ids = new List<long> { 0 };
        foreach (Match token in Regex.Matches(ipa.ToString(), @"[\p{L}\p{N}_]+|[^\p{L}\p{N}_\s]"))
        {
            if (ids.Count != 1) ids.Add(Vocabulary.IndexOf(' '));
            foreach (char c in token.Value)
            {
                int index = Vocabulary.LastIndexOf(c);
                if (index >= 0) ids.Add(index);
            }
        }
        if (ids.Count is < 2 or > 500) throw new InvalidDataException("Unsupported speech segment.");
        ids.Add(10);
        ids.Add(0);
        return ids.ToArray();
    }

    private static float[] Style(string id, int length)
    {
        // The verified archive contains eight little-endian float32 NPY arrays, each 400 x 256.
        using var archive = ZipFile.OpenRead(Styles);
        var entry = archive.GetEntry(id + ".npy") ?? throw new InvalidDataException("Missing voice.");
        using var input = entry.Open();
        int header = checked((int)entry.Length - 400 * 256 * sizeof(float));
        if (header is < 10 or > 1024) throw new InvalidDataException("Invalid voice header.");
        input.ReadExactly(new byte[header + Math.Min(length, 399) * 256 * sizeof(float)]);
        var vector = new float[256];
        input.ReadExactly(MemoryMarshal.AsBytes(vector.AsSpan()));
        return vector;
    }

    internal static async Task<short[]?> SynthesizeAsync(string text, string? name, int rate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsInstalled || !Selected(name) || string.IsNullOrWhiteSpace(text) || text.Length > 220 ||
            SkydiveSpeaker.ContainsTamil(text)) return null;
        var id = Voices[string.IsNullOrWhiteSpace(name) ? DefaultName : name];
        return await Task.Run(() =>
        {
            lock (Gate)
            {
                ct.ThrowIfCancellationRequested();
                var ids = Encode(text, Native.Value);
                try
                {
                    session ??= CreateSession();
                    ct.ThrowIfCancellationRequested();
                    float[] vector = Style(id, text.Length);
                    // Bella draws out short lines more than the other Nano speakers.
                    float baseline = Compact ? id switch { "expr-voice-2-f" => .98f, "expr-voice-4-m" => .9f, _ => .8f } : 1f;
                    float[] speed = [baseline * Math.Clamp(1f + rate * .065f, .70f, 1.35f)];
                    using var tokens = OrtValue.CreateTensorValueFromMemory(ids, [1, ids.Length]);
                    using var style = OrtValue.CreateTensorValueFromMemory(vector, [1, 256]);
                    using var pace = OrtValue.CreateTensorValueFromMemory(speed, [1]);
                    using var run = new RunOptions();
                    using var stop = ct.Register(() => run.Terminate = true);
                    using var output = session.Run(run, new[] { "input_ids", "style", "speed" },
                        new[] { tokens, style, pace }, new[] { "waveform" });
                    ct.ThrowIfCancellationRequested();
                    var samples = output.First().GetTensorDataAsSpan<float>();
                    int length = samples.Length - 5000;
                    if (length < 240 || length > SampleRate * 60) throw new InvalidDataException("Invalid voice output.");
                    var pcm = new short[length];
                    for (int i = 0; i < length; i++) pcm[i] = (short)Math.Clamp(samples[i] * 32767, -32767, 32767);
                    return pcm;
                }
                catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                finally
                {
                    Array.Clear(ids);
                    lastUse = Environment.TickCount64;
                    Release.Change(IdleMs, Timeout.Infinite);
                }
            }
        }, ct).ConfigureAwait(false);
    }
}
