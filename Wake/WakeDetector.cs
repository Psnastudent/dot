using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Vosk;

namespace Dot.Wake;

// The decoder sees a tiny vocabulary. Similar-sounding phrases and Vosk's
// unknown token are explicit alternatives so other speech needn't become a wake.
internal sealed class WakeDetector : IDisposable
{
    internal const string ModelPath = @"D:\wt\Dot\models\vosk-model-small-en-us-0.15";
    internal const int Rate = 16_000, FrameMilliseconds = 80;
    readonly Model model;
    readonly VoskRecognizer recognizer;

    internal static void CheckModel()
    {
        // Native recognizers can fail hard on corrupt models. Check the extracted files
        // against the official 0.15 ZIP before handing them to the native runtime.
        string[] files = ["am/final.mdl", "conf/mfcc.conf", "conf/model.conf", "graph/disambig_tid.int",
            "graph/Gr.fst", "graph/HCLr.fst", "graph/phones/word_boundary.int", "ivector/final.dubm",
            "ivector/final.ie", "ivector/final.mat", "ivector/global_cmvn.stats", "ivector/online_cmvn.conf",
            "ivector/splice.conf"];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in files)
        {
            using var input = File.OpenRead(Path.Combine(ModelPath, file));
            hash.AppendData(SHA256.HashData(input));
        }
        if (Convert.ToHexString(hash.GetHashAndReset()) != "8F8C01B2BE364693178C3EA02E278640675CE823121F8E864B2052BC6814B6F1")
            throw new InvalidDataException("Damaged Vosk model.");
    }

    internal WakeDetector()
    {
        CheckModel();
        Vosk.Vosk.SetLogLevel(-1);
        model = new Model(ModelPath);
        try
        {
            if (model.FindWord("hey") < 0 || model.FindWord("dot") < 0)
                throw new InvalidDataException("Required words are missing from the model.");
            string[] alternatives = ["hey dot", "[unk]", "hey dog", "hey doc", "hey dad", "hey don", "hey god", "a lot", "they got"];
            var phrases = alternatives.Where(phrase => phrase.Split(' ').All(word => model.FindWord(word) >= 0));
            recognizer = new VoskRecognizer(model, Rate, JsonSerializer.Serialize(phrases));
            recognizer.SetWords(true);
        }
        catch { model.Dispose(); throw; }
    }

    internal bool Accept(byte[] frame, int count, int sensitivity)
    {
        if (count <= 0 || count > frame.Length || count % 2 != 0) return false;
        return recognizer.AcceptWaveform(frame, count) && Matches(recognizer.Result(), sensitivity);
    }

    // Only final results can wake Dot. Never log transcripts or feed them to chat.
    internal static bool Matches(string json, int sensitivity)
    {
        using var result = JsonDocument.Parse(json);
        var root = result.RootElement;
        if (!root.TryGetProperty("text", out var text) || text.GetString() != "hey dot" ||
            !root.TryGetProperty("result", out var words) || words.GetArrayLength() != 2) return false;
        var first = words[0];
        var second = words[1];
        double threshold = .95 - Math.Clamp(sensitivity, 0, 100) * .004;
        if (first.GetProperty("word").GetString() != "hey" || second.GetProperty("word").GetString() != "dot" ||
            first.GetProperty("conf").GetDouble() < threshold || second.GetProperty("conf").GetDouble() < threshold)
            return false;
        double gap = second.GetProperty("start").GetDouble() - first.GetProperty("end").GetDouble();
        double duration = second.GetProperty("end").GetDouble() - first.GetProperty("start").GetDouble();
        return gap <= .5 && duration is >= .21 and <= 1.9;
    }

    public void Dispose()
    {
        recognizer.Dispose();
        model.Dispose();
    }
}
