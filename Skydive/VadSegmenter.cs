using System;
using System.Collections.Generic;

namespace Dot.Skydive;

internal enum VadState
{
    Silent,
    Speaking,
    Completed
}

/// <summary>Voice-band filtered adaptive VAD with room noise calibration and noise gating for 16 kHz PCM16 audio.</summary>
internal sealed class VadSegmenter
{
    private readonly int sampleRate;
    private readonly int preRollLimit;
    private readonly int endSilenceSamples;
    private readonly int maxUtteranceSamples;

    private readonly double minVoiceRms;
    private readonly double snrMultiplier;
    private readonly int requiredOnsetFrames;
    private readonly int minActiveVoiceFrames;
    private readonly double minVoiceBandRatio;

    private readonly Queue<(short[] Samples, bool Active)> preRoll = new();
    private readonly List<short> captured = [];

    private Biquad hpFilter;
    private Biquad bpFilter;

    private int calibrationCount;
    private double calibrationSum;
    private double noiseFloor = 0.008;
    private int consecutiveSpeech;
    private int activeVoiceFrames;
    private double peakVoiceRms;
    private int silenceSamples;
    private bool speaking;

    internal VadSegmenter(
        int sampleRate = 16_000,
        int preRollFrames = 12,
        int endSilenceMs = 850,
        int maxSeconds = 25,
        int focusMode = 1)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        this.sampleRate = sampleRate;
        preRollLimit = Math.Max(1, preRollFrames);
        endSilenceSamples = sampleRate * Math.Clamp(endSilenceMs, 250, 3000) / 1000;
        maxUtteranceSamples = sampleRate * Math.Clamp(maxSeconds, 3, 60);

        int mode = Math.Clamp(focusMode, 0, 2);
        (minVoiceRms, snrMultiplier, requiredOnsetFrames, minActiveVoiceFrames, minVoiceBandRatio) = mode switch
        {
            0 => (0.016, 2.8, 2, 4, 0.28), // Quiet room / soft voice
            2 => (0.042, 4.2, 4, 6, 0.42), // Strict / noisy room or fan
            _ => (0.026, 3.5, 3, 5, 0.35)  // Focused default: rejects room hum and distant noise
        };

        hpFilter = Biquad.HighPass(sampleRate, cutoffHz: 85.0, q: 0.7071);
        bpFilter = Biquad.BandPass(sampleRate, centerHz: 1100.0, q: 0.65);
    }

    internal static int ComputeLevelPercent(ReadOnlySpan<short> samples)
    {
        double rms = Rms(samples);
        return (int)Math.Clamp(rms * 500.0, 0, 100);
    }

    internal int ComputeFocusedLevelPercent(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return 0;
        var tempBp = Biquad.BandPass(sampleRate, 1100.0, 0.65);
        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double v = tempBp.Process(samples[i] / 32768.0);
            sum += v * v;
        }
        double voiceRms = Math.Sqrt(sum / samples.Length);
        double excess = Math.Max(0, voiceRms - noiseFloor * 1.4);
        return (int)Math.Clamp(excess * 700.0, 0, 100);
    }

    internal VadState Accept(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return speaking ? VadState.Speaking : VadState.Silent;

        var hpSamples = new short[samples.Length];
        double hpSum = 0;
        double voiceSum = 0;
        double rawSum = 0;

        for (int i = 0; i < samples.Length; i++)
        {
            double raw = samples[i] / 32768.0;
            rawSum += raw * raw;

            double hp = hpFilter.Process(raw);
            hpSum += hp * hp;
            hpSamples[i] = (short)Math.Clamp(hp * 32767.0, short.MinValue, short.MaxValue);

            double bp = bpFilter.Process(raw);
            voiceSum += bp * bp;
        }

        double rawRms = Math.Sqrt(rawSum / samples.Length);
        double voiceRms = Math.Sqrt(voiceSum / samples.Length);
        double bandRatio = voiceRms / Math.Max(rawRms, 1e-5);

        // Calibrate room baseline on the first 3 frames (~120 ms) before allowing onset.
        if (!speaking && calibrationCount < 3)
        {
            calibrationCount++;
            calibrationSum += voiceRms;
            noiseFloor = Math.Clamp(calibrationSum / calibrationCount, 0.004, 0.045);
            PushPreRoll(hpSamples, active: false);
            return VadState.Silent;
        }

        double onsetThreshold = Math.Max(minVoiceRms, noiseFloor * snrMultiplier);
        double holdThreshold = Math.Max(minVoiceRms * 0.70, noiseFloor * (snrMultiplier * 0.72));

        bool isVoiceOnset = voiceRms >= onsetThreshold && bandRatio >= minVoiceBandRatio;
        bool isVoiceHold = voiceRms >= holdThreshold && bandRatio >= minVoiceBandRatio * 0.80;

        if (!speaking)
        {
            if (isVoiceOnset)
            {
                consecutiveSpeech++;
                PushPreRoll(hpSamples, active: true);
                if (consecutiveSpeech >= requiredOnsetFrames)
                {
                    speaking = true;
                    silenceSamples = 0;
                    activeVoiceFrames = consecutiveSpeech;
                    peakVoiceRms = voiceRms;
                    foreach (var chunk in preRoll)
                        AppendFrame(chunk.Samples, keepFullVolume: true);
                    preRoll.Clear();
                    return VadState.Speaking;
                }
                return VadState.Silent;
            }

            consecutiveSpeech = 0;
            noiseFloor = Math.Clamp(noiseFloor * 0.90 + voiceRms * 0.10, 0.004, 0.045);
            PushPreRoll(hpSamples, active: false);
            return VadState.Silent;
        }

        if (isVoiceHold)
        {
            activeVoiceFrames++;
            if (voiceRms > peakVoiceRms) peakVoiceRms = voiceRms;
            silenceSamples = 0;
            AppendFrame(hpSamples, keepFullVolume: true);
        }
        else
        {
            silenceSamples += samples.Length;
            // Attenuate low-SNR ambient gaps between words before Whisper decoding.
            AppendFrame(hpSamples, keepFullVolume: silenceSamples <= sampleRate / 6);
        }

        if (captured.Count >= maxUtteranceSamples || silenceSamples >= endSilenceSamples)
        {
            if (activeVoiceFrames < minActiveVoiceFrames ||
                peakVoiceRms < Math.Max(minVoiceRms * 1.10, noiseFloor * snrMultiplier))
            {
                Reset();
                return VadState.Silent;
            }
            return VadState.Completed;
        }

        return VadState.Speaking;
    }

    internal float[] TakeFloat32()
    {
        if (captured.Count == 0) return [];
        var floats = new float[captured.Count];
        for (int i = 0; i < captured.Count; i++)
            floats[i] = captured[i] / 32768f;
        Reset();
        return floats;
    }

    internal byte[] TakePcm16Bytes()
    {
        if (captured.Count == 0) return [];
        var bytes = new byte[captured.Count * 2];
        for (int i = 0; i < captured.Count; i++)
        {
            short s = captured[i];
            bytes[i * 2] = (byte)(s & 0xFF);
            bytes[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        Reset();
        return bytes;
    }

    internal void Reset()
    {
        captured.Clear();
        preRoll.Clear();
        speaking = false;
        consecutiveSpeech = 0;
        activeVoiceFrames = 0;
        peakVoiceRms = 0;
        silenceSamples = 0;
    }

    private void AppendFrame(short[] hpSamples, bool keepFullVolume)
    {
        if (keepFullVolume)
        {
            captured.AddRange(hpSamples);
            return;
        }
        for (int i = 0; i < hpSamples.Length; i++)
            captured.Add((short)(hpSamples[i] * 0.12));
    }

    private void PushPreRoll(short[] hpSamples, bool active)
    {
        preRoll.Enqueue((hpSamples, active));
        while (preRoll.Count > preRollLimit) preRoll.Dequeue();
    }

    private static double Rms(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double normalized = samples[i] / 32768.0;
            sum += normalized * normalized;
        }
        return Math.Sqrt(sum / samples.Length);
    }

    private struct Biquad
    {
        private readonly double b0, b1, b2, a1, a2;
        private double z1, z2;

        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
        {
            this.b0 = b0 / a0;
            this.b1 = b1 / a0;
            this.b2 = b2 / a0;
            this.a1 = a1 / a0;
            this.a2 = a2 / a0;
        }

        internal static Biquad HighPass(int sampleRate, double cutoffHz, double q)
        {
            double w0 = 2.0 * Math.PI * cutoffHz / sampleRate;
            double cosW0 = Math.Cos(w0);
            double alpha = Math.Sin(w0) / (2.0 * q);
            return new Biquad(
                (1.0 + cosW0) / 2.0,
                -(1.0 + cosW0),
                (1.0 + cosW0) / 2.0,
                1.0 + alpha,
                -2.0 * cosW0,
                1.0 - alpha);
        }

        internal static Biquad BandPass(int sampleRate, double centerHz, double q)
        {
            double w0 = 2.0 * Math.PI * centerHz / sampleRate;
            double cosW0 = Math.Cos(w0);
            double alpha = Math.Sin(w0) / (2.0 * q);
            return new Biquad(
                alpha,
                0.0,
                -alpha,
                1.0 + alpha,
                -2.0 * cosW0,
                1.0 - alpha);
        }

        internal double Process(double input)
        {
            double output = b0 * input + z1;
            z1 = b1 * input - a1 * output + z2;
            z2 = b2 * input - a2 * output;
            return output;
        }
    }
}
