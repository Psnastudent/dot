using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using Vosk;

namespace Dot.Wake;

internal static class LocalRecognition
{
    // The caller owns the mono PCM16 buffer. Never truncate a longer command into a shorter one.
    internal static (string Text, float Confidence) Decode(byte[] pcm, int sampleRate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The installed model supports downsampling, but not upsampling.
        if (sampleRate is < WakeDetector.Rate or > 48000 || pcm.Length == 0 ||
            pcm.Length % 2 != 0 || pcm.Length > sampleRate * 2 * 30) return ("", 0f);

        WakeDetector.CheckModel();
        ct.ThrowIfCancellationRequested();
        Vosk.Vosk.SetLogLevel(-1);
        using var model = new Model(WakeDetector.ModelPath);
        ct.ThrowIfCancellationRequested();
        using var recognizer = new VoskRecognizer(model, sampleRate);
        recognizer.SetWords(true);
        var segments = new List<string>();
        float confidence = 1f;

        void AppendFinal(string json)
        {
            using var result = JsonDocument.Parse(json);
            var root = result.RootElement;
            string? text = root.GetProperty("text").GetString()?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            segments.Add(text);
            // The weakest word limits confidence, even when most of a phrase was clear.
            if (!root.TryGetProperty("result", out var words) || words.GetArrayLength() == 0)
            {
                confidence = 0f;
                return;
            }
            foreach (var word in words.EnumerateArray())
                confidence = word.TryGetProperty("conf", out var score) && score.TryGetSingle(out float value)
                    && value is >= 0 and <= 1 ? Math.Min(confidence, value) : 0f;
        }

        var frame = new byte[sampleRate / 5 * 2]; // 200 ms per cancellation check.
        try
        {
            for (int offset = 0; offset < pcm.Length; offset += frame.Length)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(frame.Length, pcm.Length - offset);
                Buffer.BlockCopy(pcm, offset, frame, 0, count);
                if (recognizer.AcceptWaveform(frame, count)) AppendFinal(recognizer.Result());
            }
            ct.ThrowIfCancellationRequested();
            AppendFinal(recognizer.FinalResult());
            ct.ThrowIfCancellationRequested();
            return segments.Count == 0 ? ("", 0f) : (string.Join(' ', segments), confidence);
        }
        finally { Array.Clear(frame); }
    }
}
