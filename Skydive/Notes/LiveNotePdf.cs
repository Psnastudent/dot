using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Dot.Skydive;

// GDI/Uniscribe lays out and shapes Tamil and mixed scripts without pulling WPF MIL/WIC
// into WinRT PDF sessions. Store each rendered A4 page as a grayscale FlateDecode image.
internal static class LiveNotePdf
{
    internal static void Write(Stream output, string text) => Render(output, text ?? "");

    private static void Render(Stream output, string text)
    {
        const int pixels = 1191, rows = 1683, margin = 82;
        int contentWidth = pixels - margin * 2;
        int maxY = rows - margin;

        using var font = CreateFont();
        var pages = LayoutPages(text, font, contentWidth, maxY - margin);

        void Emit(string s) => output.Write(Encoding.ASCII.GetBytes(s));
        var offsets = new List<long>();
        void Object() { offsets.Add(output.Position); Emit($"{offsets.Count} 0 obj\n"); }
        Emit("%PDF-1.4\n");
        Object();
        Emit("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Object();
        Emit($"<< /Type /Pages /Count {pages.Count} /Kids [");
        for (int i = 0; i < pages.Count; i++) Emit($"{3 + i * 3} 0 R ");
        Emit("] >>\nendobj\n");

        var bgra = new byte[pixels * 4];
        var gray = new byte[pixels * rows];
        using var bmp = new Bitmap(pixels, rows, PixelFormat.Format32bppArgb);
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left;

        for (int i = 0; i < pages.Count; i++)
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                int y = margin;
                foreach (var line in pages[i])
                {
                    if (line.Text.Length > 0)
                    {
                        TextRenderer.DrawText(g, line.Text, font, new Point(margin, y), Color.Black, flags);
                    }
                    y += line.Height;
                }
            }

            var locked = bmp.LockBits(new Rectangle(0, 0, pixels, rows), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int r = 0; r < rows; r++)
                {
                    Marshal.Copy(locked.Scan0 + r * locked.Stride, bgra, 0, pixels * 4);
                    int rowOffset = r * pixels;
                    for (int c = 0; c < pixels; c++)
                        gray[rowOffset + c] = bgra[c * 4 + 1];
                }
            }
            finally { bmp.UnlockBits(locked); }

            using var compressed = new MemoryStream();
            using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true)) z.Write(gray);

            int contentId = 4 + i * 3;
            Object();
            Emit("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] " +
                 $"/Resources << /XObject << /Im {contentId + 1} 0 R >> >> /Contents {contentId} 0 R >>\nendobj\n");
            const string draw = "q 595 0 0 842 0 0 cm /Im Do Q\n";
            Object();
            Emit($"<< /Length {draw.Length} >>\nstream\n{draw}endstream\nendobj\n");
            Object();
            Emit($"<< /Type /XObject /Subtype /Image /Width {pixels} /Height {rows} /ColorSpace /DeviceGray " +
                 $"/BitsPerComponent 8 /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n");
            compressed.WriteTo(output);
            Emit("\nendstream\nendobj\n");
        }

        long xref = output.Position;
        Emit($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long position in offsets) Emit($"{position:D10} 00000 n \n");
        Emit($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }

    private static Font CreateFont()
    {
        foreach (string family in new[] { "Nirmala UI", "Segoe UI" })
        {
            try { return new Font(family, 24f, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException) { }
        }
        return new Font(FontFamily.GenericSansSerif, 24f, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private readonly record struct PageLine(string Text, int Height);

    private static List<List<PageLine>> LayoutPages(string raw, Font font, int maxWidth, int maxHeight)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left;
        var proposed = new Size(int.MaxValue, int.MaxValue);
        int baseHeight = Math.Max(28, TextRenderer.MeasureText("Ay", font, proposed, flags).Height + 6);
        int blankHeight = Math.Max(14, baseHeight / 2);

        var lines = new List<PageLine>();
        string normalized = raw.ReplaceLineEndings("\n");
        foreach (string paragraph in normalized.Split('\n'))
        {
            if (string.IsNullOrEmpty(paragraph))
            {
                lines.Add(new("", blankHeight));
                continue;
            }
            var current = new StringBuilder();
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = current.Length == 0 ? word : $"{current} {word}";
                if (current.Length > 0 && TextRenderer.MeasureText(candidate, font, proposed, flags).Width > maxWidth)
                {
                    lines.Add(new(current.ToString(), baseHeight));
                    current.Clear();
                    candidate = word;
                }
                if (TextRenderer.MeasureText(candidate, font, proposed, flags).Width <= maxWidth)
                {
                    current.Clear();
                    current.Append(candidate);
                }
                else
                {
                    foreach (char ch in word)
                    {
                        string next = current.ToString() + ch;
                        if (current.Length > 0 && TextRenderer.MeasureText(next, font, proposed, flags).Width > maxWidth)
                        {
                            lines.Add(new(current.ToString(), baseHeight));
                            current.Clear();
                        }
                        current.Append(ch);
                    }
                }
            }
            if (current.Length > 0) lines.Add(new(current.ToString(), baseHeight));
        }

        var pages = new List<List<PageLine>> { new() };
        int usedHeight = 0;
        foreach (var line in lines)
        {
            if (pages[^1].Count > 0 && usedHeight + line.Height > maxHeight)
            {
                pages.Add([]);
                usedHeight = 0;
            }
            pages[^1].Add(line);
            usedHeight += line.Height;
        }
        return pages;
    }
}
