using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Dot.Skydive;

/// <summary>One local Piper process per reply. No service, command shell or audio files.</summary>
internal static class PiperTamil
{
    internal const int SampleRate = 22050;
    private const string Model = "ta_IN-rasa_male-medium.onnx";
    private static readonly string Folder = FindFolder("tamil-voice");
    private static readonly string Engine = Path.Combine(Folder, "piper");

    internal static string FindFolder(string pack)
    {
        // Published alongside Dot, or installed once in the source tree for out/ and bin/.
        var local = Path.Combine(AppContext.BaseDirectory, "models", pack);
        if (Directory.Exists(local)) return local;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Dot.csproj")))
                return Path.Combine(dir.FullName, "models", pack);
        return local;
    }

    internal static bool IsInstalled =>
        File.Exists(Path.Combine(Engine, "piper.exe")) &&
        File.Exists(Path.Combine(Engine, "espeak-ng-data", "ta_dict")) &&
        File.Exists(Path.Combine(Folder, Model)) &&
        File.Exists(Path.Combine(Folder, Model + ".json"));

    // The optional voice pack lives in a writable directory. Only launch the pinned build.
    private static bool Matches(string name, string expected)
    {
        using var file = File.OpenRead(Path.Combine(Engine, name));
        return Convert.ToHexString(SHA256.HashData(file)) == expected;
    }

    private static bool ValidEngine() =>
        Matches("piper.exe", "96F3DA3811151580073E40BB4DD20EB0FB8115F5F5F76E2FB54282B3EDFA5C1F") &&
        Matches("espeak-ng.dll", "9588480F8197DF62FD8461A8431F8EAEC6E8E7749C5FFCBE7FEE656FE40A2189") &&
        Matches("piper_phonemize.dll", "4B5F344B2F31204A8A94A0BF485F93E4971671E81188A0D67F326E113BFB0B2E") &&
        Matches("onnxruntime.dll", "A630F67F4A82B6689E4178BF81D362D945522DD907B2A92CB43CEBF72C83A06F") &&
        Matches("onnxruntime_providers_shared.dll", "71705B9BD76BACED583EB37FE5EC2101946B4DE50F1E9BDB156109F7E8082980");

    internal static ProcessStartInfo StartInfo(int rate)
    {
        var start = new ProcessStartInfo(Path.Combine(Engine, "piper.exe"))
        {
            WorkingDirectory = Engine,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("--quiet");
        start.ArgumentList.Add("--model");
        start.ArgumentList.Add(Path.Combine("..", Model));
        start.ArgumentList.Add("--output-raw");
        start.ArgumentList.Add("--length-scale");
        double duration = 1.0 / Math.Clamp(1 + rate * 0.08, 0.6, 2.0);
        start.ArgumentList.Add(duration.ToString("0.###", CultureInfo.InvariantCulture));
        return start;
    }

    internal static async Task<MemoryStream?> SynthesizeAsync(string text, int rate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsInstalled || string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return await Task.Run(() => RenderAsync(text, rate, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception
                                     or UnauthorizedAccessException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null; // Optional engine unavailable. The reply still appears on screen.
        }
    }

    private static async Task<MemoryStream?> RenderAsync(string text, int rate, CancellationToken ct)
    {
        if (!ValidEngine()) return null;
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var process = Process.Start(StartInfo(rate));
        if (process == null) return null;
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        using var cancel = timeout.Token.Register(Stop);
        var pcm = new MemoryStream();
        bool complete = false;
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            process.StandardInput.WriteLine(text);
            process.StandardInput.Close();
            await process.StandardOutput.BaseStream.CopyToAsync(pcm, timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || pcm.Length < 2 || pcm.Length % 2 != 0) return null;
            pcm.Position = 0;
            complete = true;
            return pcm;
        }
        finally
        {
            if (!complete)
            {
                Stop();
                Array.Clear(pcm.GetBuffer());
                pcm.Dispose();
            }
        }
    }
}
