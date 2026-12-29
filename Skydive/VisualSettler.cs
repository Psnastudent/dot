using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dot.Capture;

namespace Dot.Skydive;

internal sealed record VisualSample(byte[] Luma, byte[] Edges, int Width, int Height);

internal readonly record struct VisualFrameDelta(
    double GlobalMad,
    double EdgeMad,
    int ChangedTiles,
    ulong DirtyMask,
    bool IsVisualChange,
    bool IsSettled);

internal enum StepVerificationStatus { Verified, Settled, Uncertain, Blocked }

internal sealed record StepVerificationResult(StepVerificationStatus Status, string Evidence);

/// <summary>
/// Lightweight 96x54 luma + Sobel edge + 8x6 tile watcher, clock-filtering UIA diff comparator,
/// and privacy-safe execution trace store modeled cleanly after BUADive's settle & verification loop.
/// </summary>
internal static class VisualSettler
{
    internal const int SampleW = 96;
    internal const int SampleH = 54;
    internal const int TileCols = 8;
    internal const int TileRows = 6;

    internal static VisualSample? CaptureVisualSample(Rectangle bounds)
    {
        if (bounds.Width < 24 || bounds.Height < 24 || bounds.Width > 5000 || bounds.Height > 3000)
            return null;
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            ScreenSafety.EnsureAllowed(bounds);
            using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(full))
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);

            // Re-verify post-copy before computing luminance/edges.
            ScreenSafety.EnsureAllowed(bounds);
            using var thumb = new Bitmap(SampleW, SampleH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(full, 0, 0, SampleW, SampleH);
            }

            var luma = new byte[SampleW * SampleH];
            for (int y = 0; y < SampleH; y++)
            {
                for (int x = 0; x < SampleW; x++)
                {
                    var px = thumb.GetPixel(x, y);
                    luma[y * SampleW + x] = (byte)((px.R * 77 + px.G * 150 + px.B * 29) >> 8);
                }
            }
            var edges = ComputeEdges(luma, SampleW, SampleH);
            return new VisualSample(luma, edges, SampleW, SampleH);
        }
        catch
        {
            return null;
        }
    }

    internal static byte[]? CaptureLumaGrid(Rectangle bounds) => CaptureVisualSample(bounds)?.Luma;

    internal static byte[] ComputeEdges(byte[] luma, int width, int height)
    {
        var edges = new byte[luma.Length];
        if (width < 3 || height < 3 || luma.Length != width * height) return edges;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int x = 1; x < width - 1; x++)
            {
                int gx = Math.Abs(luma[row + x + 1] - luma[row + x - 1]);
                int gy = Math.Abs(luma[(y + 1) * width + x] - luma[(y - 1) * width + x]);
                edges[row + x] = (byte)Math.Min(255, gx + gy);
            }
        }
        return edges;
    }

    internal static VisualFrameDelta Compare(VisualSample? before, VisualSample? after)
    {
        if (before == null || after == null || before.Width != after.Width || before.Height != after.Height ||
            before.Luma.Length == 0 || before.Luma.Length != after.Luma.Length)
            return new VisualFrameDelta(0, 0, 0, 0, false, false);

        int w = before.Width;
        int h = before.Height;
        long sumLuma = 0;
        long sumEdge = 0;
        ulong dirtyMask = 0;
        int changedTiles = 0;

        int tileW = Math.Max(1, w / TileCols);
        int tileH = Math.Max(1, h / TileRows);

        for (int tr = 0; tr < TileRows; tr++)
        {
            int y0 = tr * tileH;
            int y1 = tr == TileRows - 1 ? h : y0 + tileH;
            for (int tc = 0; tc < TileCols; tc++)
            {
                int x0 = tc * tileW;
                int x1 = tc == TileCols - 1 ? w : x0 + tileW;
                long tileDiff = 0;
                int tilePixels = 0;
                for (int y = y0; y < y1; y++)
                {
                    int row = y * w;
                    for (int x = x0; x < x1; x++)
                    {
                        int dl = Math.Abs(before.Luma[row + x] - after.Luma[row + x]);
                        int de = Math.Abs(before.Edges[row + x] - after.Edges[row + x]);
                        sumLuma += dl;
                        sumEdge += de;
                        tileDiff += dl;
                        tilePixels++;
                    }
                }
                double tileMad = tilePixels > 0 ? (double)tileDiff / tilePixels : 0;
                if (tileMad >= 9.0)
                {
                    dirtyMask |= 1UL << (tr * TileCols + tc);
                    changedTiles++;
                }
            }
        }

        double globalMad = (double)sumLuma / before.Luma.Length;
        double edgeMad = (double)sumEdge / before.Luma.Length;
        bool visualChange = changedTiles >= 2 || globalMad >= 3.2 || edgeMad >= 4.0;
        bool settled = changedTiles <= 1 && globalMad < 2.2 && edgeMad < 2.8;
        return new VisualFrameDelta(globalMad, edgeMad, changedTiles, dirtyMask, visualChange, settled);
    }

    internal static double GridChangeRatio(byte[]? before, byte[]? after)
    {
        if (before == null || after == null || before.Length != after.Length || before.Length == 0)
            return 1.0;
        int changed = 0;
        for (int i = 0; i < before.Length; i++)
        {
            if (Math.Abs(before[i] - after[i]) > 14) changed++;
        }
        return (double)changed / before.Length;
    }

    internal static async Task<IReadOnlyList<AppWindow>> WaitForWindowAsync(
        string appQuery,
        TimeSpan timeout,
        CancellationToken ct)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        IReadOnlyList<AppWindow> latest = [];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            latest = AppCatalog.FindMatchingWindows(appQuery);
            if (latest.Count > 0 && Environment.TickCount64 + 100 < deadline)
            {
                var bounds = UiInspector.ReadWindowBounds(latest[0].Handle);
                if (bounds.Width > 120 && bounds.Height > 120)
                {
                    var f1 = CaptureVisualSample(bounds);
                    await Task.Delay(110, ct).ConfigureAwait(false);
                    var f2 = CaptureVisualSample(bounds);
                    if (f1 == null || f2 == null || Compare(f1, f2).IsSettled)
                        return AppCatalog.FindMatchingWindows(appQuery);
                }
                else
                {
                    return latest;
                }
            }
            if (Environment.TickCount64 >= deadline) return latest;
            await Task.Delay(140, ct).ConfigureAwait(false);
        }
    }

    internal static async Task<VisualFrameDelta> WaitForWindowSettledAsync(
        Rectangle bounds,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (bounds.Width < 40 || bounds.Height < 40) return default;
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        var prev = CaptureVisualSample(bounds);
        if (prev == null) return default;
        VisualFrameDelta last = default;
        while (Environment.TickCount64 < deadline)
        {
            await Task.Delay(105, ct).ConfigureAwait(false);
            var curr = CaptureVisualSample(bounds);
            if (curr == null) break;
            last = Compare(prev, curr);
            if (last.IsSettled) return last;
            prev = curr;
        }
        return last;
    }

    /// <summary>Ignores pure ticking clock/timer strings like 12:34 or 04:19 / 12:00 when comparing UI snapshots.</summary>
    internal static bool IsClockLikeText(string? s)
    {
        string t = (s ?? "").Trim();
        if (t.Length is 0 or > 24) return false;
        string stripped = t.ToLowerInvariant().Replace("am", "").Replace("pm", "").Replace('/', ' ').Replace('-', ' ');
        var parts = stripped.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        bool sawColon = false;
        foreach (string part in parts)
        {
            if (!part.Contains(':')) return false;
            sawColon = true;
            var segs = part.Split(':');
            if (segs.Length is < 2 or > 3) return false;
            foreach (string seg in segs)
            {
                if (seg.Length is 0 or > 2 || !seg.All(char.IsAsciiDigit)) return false;
            }
        }
        return sawColon;
    }

    internal static bool HasMeaningfulUiChange(ScreenSnapshot? prev, ScreenSnapshot? curr)
    {
        if (prev == null || curr == null) return false;
        if (prev.IsSensitive || curr.IsSensitive) return false;
        if (prev.WindowHandle != curr.WindowHandle || !string.Equals(prev.WindowTitle, curr.WindowTitle, StringComparison.Ordinal))
            return true;

        static string[] Signatures(ScreenSnapshot snap) => snap.Controls
            .Where(c => !c.UnsafeMetadata && !IsClockLikeText(c.Label))
            .Select(c => $"{c.Role}|{c.Label.Trim()}")
            .Take(64)
            .ToArray();

        if (!Signatures(prev).SequenceEqual(Signatures(curr)))
            return true;

        string CleanOcr(string ocr) => string.Join('\n',
            (ocr ?? "").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l) && !IsClockLikeText(l)));
        return !string.Equals(CleanOcr(prev.OcrText), CleanOcr(curr.OcrText), StringComparison.Ordinal);
    }

    internal static StepVerificationResult VerifyStepOutcome(
        SkydiveAction step,
        ScreenSnapshot? before,
        ScreenSnapshot? after,
        VisualFrameDelta visualDelta)
    {
        if (after is { IsSensitive: true })
            return new(StepVerificationStatus.Blocked, "sensitive window became active");
        if (HasMeaningfulUiChange(before, after))
            return new(StepVerificationStatus.Verified, "UI or OCR state updated");
        if (visualDelta.IsVisualChange)
            return new(StepVerificationStatus.Verified, $"visual frame changed ({visualDelta.ChangedTiles} tiles)");
        if (step.Intent is SkydiveIntent.Scroll or SkydiveIntent.TypeText or SkydiveIntent.ClickTarget or SkydiveIntent.KeyAction)
            return new(StepVerificationStatus.Settled, "screen settled cleanly");
        return new(StepVerificationStatus.Verified, "completed");
    }

    internal static async Task<ScreenTarget?> WaitForControlAsync(
        nint hwnd,
        string query,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(query)) return null;
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var snap = await UiInspector.CaptureAsync(hwnd, ct).ConfigureAwait(false);
            if (snap.IsSensitive) return null;
            var hit = UiInspector.FindActionTarget(snap, query) ?? UiInspector.FindTarget(snap, query);
            if (hit != null) return hit;
            if (Environment.TickCount64 >= deadline) return null;
            await Task.Delay(140, ct).ConfigureAwait(false);
        }
    }
}

internal sealed record SkydiveTraceEntry(
    DateTimeOffset Timestamp,
    string Step,
    long DurationMs,
    string Outcome,
    string Display = "");

/// <summary>Bounded in-memory execution trace (redacted: step intents, timings and display names only; never screen/message content).</summary>
internal sealed class SkydiveTraceStore
{
    private readonly object gate = new();
    private readonly Queue<SkydiveTraceEntry> entries = new();
    private const int Capacity = 40;

    internal void Record(string step, long durationMs, string outcome, string display = "")
    {
        string cleanOutcome = outcome.Length > 140 ? outcome[..140] + "…" : outcome;
        lock (gate)
        {
            if (entries.Count >= Capacity) entries.Dequeue();
            entries.Enqueue(new SkydiveTraceEntry(DateTimeOffset.Now, step, Math.Max(0, durationMs), cleanOutcome, display));
        }
    }

    internal SkydiveTraceEntry[] Snapshot()
    {
        lock (gate) return entries.ToArray();
    }

    internal void Clear()
    {
        lock (gate) entries.Clear();
    }

    internal string FormatMarkdown()
    {
        var list = Snapshot();
        if (list.Length == 0) return "No Skydive trace steps recorded yet.";
        return string.Join("\n", list.Select(e =>
        {
            string disp = string.IsNullOrEmpty(e.Display) ? "" : $" [{e.Display}]";
            return $"- `{e.Timestamp:HH:mm:ss}` **{e.Step}**{disp} ({e.DurationMs} ms) → {e.Outcome}";
        }));
    }
}
