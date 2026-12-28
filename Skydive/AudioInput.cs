using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NAudio;
using NAudio.Dsp;
using NAudio.Wave;

namespace Dot.Skydive;

internal sealed record MicrophoneOption(string Id, string Name, int DeviceNumber)
{
    public override string ToString() => Name;
}

internal sealed class MicrophoneUnavailableException(string reason, Exception? cause = null)
    : InvalidOperationException(reason, cause);

internal static class AudioInput
{
    // Wave Mapper (-1) follows Windows' default input. No audio device opens
    // during enumeration. Match saved devices by their capabilities, not index.
    internal static IReadOnlyList<MicrophoneOption> Enumerate()
    {
        var devices = new List<MicrophoneOption> { new("", "Windows default", -1) };
        int count = WaveInEvent.DeviceCount;
        for (int i = 0; i < count; i++)
        {
            try
            {
                var caps = WaveInEvent.GetCapabilities(i);
                string key = $"{caps.ProductGuid:N}/{caps.NameGuid:N}/{caps.ProductName}";
                devices.Add(new(key, caps.ProductName, i));
            }
            catch (MmException) { /* Hot-unplugged between the count and query. */ }
        }
        return devices;
    }

    internal static int Resolve(IReadOnlyList<MicrophoneOption> devices, string id)
    {
        var selected = devices.Where(m => m.Id == id).ToArray();
        if (selected.Length != 1)
            throw new MicrophoneUnavailableException("The chosen microphone is disconnected or ambiguous. Select another input or use Windows default.");
        return selected[0].DeviceNumber;
    }

    private static readonly (int Rate, int Channels)[] Formats =
        [(16000, 1), (48000, 1), (48000, 2), (44100, 1), (44100, 2)];

    // Run on a worker. Opening or releasing a WinMM device can block briefly.
    internal static async Task CaptureAsync(string microphoneId, Action? ready,
        Func<short[], bool> frame, CancellationToken ct, CancellationToken finish)
    {
        ct.ThrowIfCancellationRequested();
        if (finish.IsCancellationRequested) return;
        foreach (var format in Formats)
        {
            // WinMM indexes can change between format attempts after a USB
            // disconnect. Never use a stale index for a specifically chosen mic.
            int device = Resolve(Enumerate(), microphoneId);
            bool opened = false;
            int overflow = 0;
            var frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { SingleReader = true });
            using var mic = new WaveInEvent
            {
                DeviceNumber = device, BufferMilliseconds = 40, NumberOfBuffers = 4,
                WaveFormat = new WaveFormat(format.Rate, 16, format.Channels)
            };
            mic.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0 || ct.IsCancellationRequested) return;
                byte[] copy = e.Buffer.AsSpan(0, e.BytesRecorded).ToArray();
                if (!frames.Writer.TryWrite(copy))
                {
                    Array.Clear(copy);
                    // Never execute a partly dropped instruction.
                    if (!finish.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref overflow, 1);
                        frames.Writer.TryComplete(new MicrophoneUnavailableException("Audio input fell behind. Please retry in a shorter phrase."));
                    }
                }
            };
            mic.RecordingStopped += (_, e) => frames.Writer.TryComplete(e.Exception);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (finish.IsCancellationRequested) return;
                mic.StartRecording();
                opened = true;
                if (microphoneId.Length != 0 && Resolve(Enumerate(), microphoneId) != device)
                    throw new MicrophoneUnavailableException("The microphone changed while opening. Select an input and retry.");
                ready?.Invoke();
                using var finished = finish.Register(() => frames.Writer.TryComplete());
                var converter = new AudioConverter(format.Rate, format.Channels);
                await foreach (byte[] bytes in frames.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    short[]? samples = null;
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Volatile.Read(ref overflow) != 0)
                            throw new MicrophoneUnavailableException("The microphone buffer filled up. Please repeat your last phrase.");
                        samples = converter.Convert(MemoryMarshal.Cast<byte, short>(bytes));
                        if (samples.Length > 0 && frame(samples))
                        {
                            if (Volatile.Read(ref overflow) != 0)
                                throw new MicrophoneUnavailableException("Audio input fell behind. Please repeat the whole request.");
                            return;
                        }
                    }
                    finally
                    {
                        Array.Clear(bytes);
                        if (samples != null) Array.Clear(samples);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (!finish.IsCancellationRequested)
                    throw new MicrophoneUnavailableException("The microphone stopped. Check its connection and try again.");
                return;
            }
            catch (MmException ex) when (!opened && ex.Result == MmResult.WaveBadFormat)
            {
                // Retry the same device at another native rate.
            }
            catch (MmException ex)
            {
                throw new MicrophoneUnavailableException("Check the selected microphone and Windows microphone permissions.", ex);
            }
            finally
            {
                frames.Writer.TryComplete();
                if (opened)
                    try { mic.StopRecording(); } catch (MmException) { /* Disconnected. */ }
                while (frames.Reader.TryRead(out var pending)) Array.Clear(pending);
            }
        }
        throw new MicrophoneUnavailableException("The selected microphone doesn't support a compatible recording format.");
    }
}

/// <summary>Downmix PCM16 and keep the anti-alias filter and sample clock across WinMM buffers.</summary>
internal sealed class AudioConverter
{
    private readonly WdlResampler? resampler;
    private readonly int channels;
    private readonly int rate;
    private float[] output = [];

    internal AudioConverter(int rate, int channels)
    {
        this.channels = channels;
        this.rate = rate;
        if (rate == 16000 && channels == 1) return;
        resampler = new WdlResampler();
        resampler.SetMode(true, 2, false);
        resampler.SetFeedMode(true);
        resampler.SetRates(rate, 16000);
    }

    internal short[] Convert(ReadOnlySpan<short> input)
    {
        if (resampler == null) return input.ToArray();
        int samples = input.Length / channels;
        int write = resampler.ResamplePrepare(samples, 1, out var buffer, out int offset);
        for (int i = 0; i < write; i++)
        {
            int sample = input[i * channels];
            if (channels == 2) sample = (sample + input[i * channels + 1]) / 2;
            buffer[offset + i] = sample / 32768f;
        }
        int size = (int)Math.Ceiling(samples * 16000.0 / rate) + 32;
        if (output.Length < size) output = new float[size];
        int count = resampler.ResampleOut(output, 0, write, size, 1);
        var pcm = new short[count];
        for (int i = 0; i < count; i++)
            pcm[i] = (short)Math.Clamp(output[i] * 32768f, short.MinValue, short.MaxValue);
        return pcm;
    }
}

/// <summary>Conservative headphone-mode echo gate. This is not full speakerphone AEC.</summary>
internal sealed class PlaybackGate
{
    private readonly int[] recent = new int[6];
    private int index;
    private double leakage = 0.28;

    internal bool Allow(int microphone, int output)
    {
        // Cover 240 ms of output buffering and acoustic tail. Learn quiet leakage
        // only while the near-end voice is below the interruption threshold.
        recent[index] = Math.Clamp(output, 0, 100);
        index = (index + 1) % recent.Length;
        int peak = recent.Max();
        if (peak < 4) return true;
        if (microphone > Math.Max(21, peak * leakage * 1.8 + 8)) return true;
        leakage = Math.Clamp(0.9 * leakage + 0.1 * microphone / peak, 0.12, 0.44);
        return false;
    }
}
