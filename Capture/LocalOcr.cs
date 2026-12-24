using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Dot.Capture;

internal static class LocalOcr
{
    public static async Task<string> ReadAsync(byte[] png,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return "";
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var frame = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore);
            ct.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(frame);
            ct.ThrowIfCancellationRequested();
            return string.Join("\n",result.Lines.Select(line => line.Text)).Trim();
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return ""; }
    }

    internal static bool Sensitive(string text) => Regex.IsMatch(text,
        @"(?i)\b(?:banking|online bank|bank account|incognito|inprivate|private browsing|password manager|one.time password|enter (?:your )?(?:password|pin|otp)|credit card|debit card|card number|cvv|ifsc|upi pin|verification code)\b");
    internal static bool UseVision(string text,string question) =>
        text.Count(char.IsLetterOrDigit) < 6 ||
        Regex.IsMatch(question,@"(?i)\b(colou?r|diagram|graph|picture|photo|image of|layout|position|chart|icon|visually|appearance|looks? like|pointing|where (?:is|are)|where (?:to|should I) click)\b");

    internal static string Excerpt(string text)
    {
        if (text.Length <= 2600) return text;
        int error = Regex.Match(text,@"(?i)\b(?:failed|error|exception|warning|denied|fault|cannot|0x[0-9a-f]+)\b").Index;
        return text.Substring(Math.Clamp(error - 700,0,text.Length-2600),2600);
    }
}
