using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Dot.Capture;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Dot.Skydive;

internal sealed record ScreenTarget(string Label, string Role, Rectangle Bounds, string Source);

internal sealed record ScreenSnapshot(
    nint WindowHandle,
    string ProcessName,
    string WindowTitle,
    bool IsSensitive,
    Rectangle WindowBounds,
    IReadOnlyList<ScreenTarget> Controls,
    string OcrText,
    IReadOnlyList<ScreenTarget> OcrWords,
    DateTimeOffset CapturedAt = default);

/// <summary>Fast i3-compatible screen understanding via Windows UI Automation + Windows OCR bounding boxes.</summary>
internal static class UiInspector
{
    internal static bool IsFresh(ScreenSnapshot snap, TimeSpan? maxAge = null) =>
        snap.CapturedAt != default &&
        DateTimeOffset.UtcNow - snap.CapturedAt <= (maxAge ?? TimeSpan.FromMilliseconds(1500));

    internal static async Task<ScreenSnapshot> CaptureAsync(nint targetHwnd, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string procName = "";
        string title = "";
        Rectangle bounds = Rectangle.Empty;
        bool safeInitial = true;

        using (new ScreenPicker.PhysicalPixels())
        {
            if (targetHwnd == 0) targetHwnd = GetForegroundWindow();
            if (targetHwnd == 0)
                return new ScreenSnapshot(0, "", "", false, Rectangle.Empty, [], "", [], DateTimeOffset.UtcNow);

            GetWindowThreadProcessId(targetHwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId)
                return new ScreenSnapshot(targetHwnd, "Dot", "Dot", false, Rectangle.Empty, [], "", [], DateTimeOffset.UtcNow);

            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { /* process may have exited */ }

            title = ReadWindowTitle(targetHwnd);
            bounds = ReadWindowBounds(targetHwnd);

            if (!InputDriver.IsWindowSafe(procName, title, () => ScreenSafety.IsRegularBrowser(targetHwnd)))
                safeInitial = false;
            else if (bounds.Width > 0 && bounds.Height > 0)
            {
                try { ScreenSafety.EnsureAllowed(bounds); }
                catch (InvalidOperationException) { safeInitial = false; }
            }
        }

        if (!safeInitial)
            return new ScreenSnapshot(targetHwnd, procName, title, true, bounds, [], "", [], DateTimeOffset.UtcNow);

        // Run bounded UIA crawl on a short-lived background task so a hung app cannot freeze Dot.
        var uiaTask = Task.Run(() => CrawlControls(targetHwnd));
        var ocrTask = ReadWindowOcrAsync(bounds, ct);

        IReadOnlyList<ScreenTarget> controls = [];
        try
        {
            controls = await uiaTask.WaitAsync(TimeSpan.FromMilliseconds(900), ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { /* fallback cleanly to OCR if target UIA hangs */ }

        var (ocrText, ocrWords) = await ocrTask.ConfigureAwait(false);

        if (LocalOcr.Sensitive(ocrText))
            return new ScreenSnapshot(targetHwnd, procName, title, true, bounds, [], "", [], DateTimeOffset.UtcNow);

        return new ScreenSnapshot(targetHwnd, procName, title, false, bounds, controls, ocrText, ocrWords, DateTimeOffset.UtcNow);
    }

    // For a user's click/open command, require a unique location. Duplicate representations
    // of one control are common in UIA. OCR can contribute only exact, adjacent words.
    internal static ScreenTarget? FindActionTarget(ScreenSnapshot snap, string query, bool exactOnly = false)
    {
        if (snap.IsSensitive || string.IsNullOrWhiteSpace(query)) return null;
        string needle = query.Trim();
        var controls = snap.Controls.Where(t => t.Bounds.Width > 1 && t.Bounds.Height > 1).ToArray();
        var exact = controls.Where(t => t.Label.Trim().Equals(needle, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(t => t.Bounds).Take(2).ToArray();
        if (exact.Length > 0) return exact.Length == 1 ? exact[0] : null;

        var parts = needle.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ScreenTarget? match = null;
        for (int i = 0; i + parts.Length <= snap.OcrWords.Count; i++)
        {
            var bounds = Rectangle.Empty;
            for (int j = 0; j < parts.Length; j++)
            {
                var word = snap.OcrWords[i + j];
                var rect = word.Bounds;
                if (rect.Width <= 1 || rect.Height <= 1 || !parts[j].Equals(word.Label, StringComparison.OrdinalIgnoreCase) ||
                    j > 0 && (rect.Left < bounds.Right - 3 || rect.Left > bounds.Right + rect.Height * 2 ||
                              rect.Bottom <= bounds.Top || rect.Top >= bounds.Bottom)) break;
                bounds = j == 0 ? rect : Rectangle.Union(bounds, rect);
                if (j != parts.Length - 1) continue;
                if (match != null && match.Bounds != bounds) return null;
                match = new ScreenTarget(needle, "OCR", bounds, "OCR");
            }
        }
        if (match != null || exactOnly || needle.Length < 3) return match;
        var partial = controls.Where(t => t.Label.StartsWith(needle + " ", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(t => t.Bounds).Take(2).ToArray();
        return partial.Length == 1 ? partial[0] : null;
    }

    internal static ScreenTarget? FindTarget(ScreenSnapshot snap, string query)
    {
        if (snap.IsSensitive || string.IsNullOrWhiteSpace(query)) return null;
        string needle = query.Trim();

        static int Score(string candidate, string target)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return 0;
            string c = candidate.Trim();
            if (c.Equals(target, StringComparison.OrdinalIgnoreCase)) return 100;
            if (c.StartsWith(target + " ", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith(target, StringComparison.OrdinalIgnoreCase)) return 75;
            if (c.Contains(target, StringComparison.OrdinalIgnoreCase)) return 55;
            if (target.Contains(c, StringComparison.OrdinalIgnoreCase) && c.Length >= 3) return 35;
            return 0;
        }

        ScreenTarget? best = null;
        int bestScore = 0;

        foreach (var ctrl in snap.Controls)
        {
            if (ctrl.Bounds.Width <= 1 || ctrl.Bounds.Height <= 1) continue;
            int s = Score(ctrl.Label, needle);
            if (s > bestScore)
            {
                bestScore = s;
                best = ctrl;
            }
        }

        if (bestScore >= 75) return best;

        foreach (var word in snap.OcrWords)
        {
            if (word.Bounds.Width <= 1 || word.Bounds.Height <= 1) continue;
            int s = Score(word.Label, needle) - 5; // prefer UIA when scores tie
            if (s > bestScore)
            {
                bestScore = s;
                best = word;
            }
        }

        // Support multi-word OCR match or fuzzy token match across UIA controls.
        if (bestScore < 50 && needle.Contains(' ') && snap.OcrWords.Count > 1)
        {
            string[] tokens = needle.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i <= snap.OcrWords.Count - tokens.Length; i++)
            {
                bool matched = true;
                Rectangle merged = snap.OcrWords[i].Bounds;
                Rectangle prev = merged;
                for (int j = 0; j < tokens.Length; j++)
                {
                    var w = snap.OcrWords[i + j];
                    if (!w.Label.Contains(tokens[j], StringComparison.OrdinalIgnoreCase))
                    {
                        matched = false;
                        break;
                    }
                    if (j > 0)
                    {
                        int maxYDiff = Math.Max(prev.Height, w.Bounds.Height) + 6;
                        if (Math.Abs(w.Bounds.Y - prev.Y) > maxYDiff ||
                            w.Bounds.X < prev.X - 10 || w.Bounds.X > prev.Right + 120)
                        {
                            matched = false;
                            break;
                        }
                    }
                    prev = w.Bounds;
                    merged = Rectangle.Union(merged, w.Bounds);
                }
                if (matched) return new ScreenTarget(needle, "OCR", merged, "OCR");
            }
        }

        if (bestScore < 45)
        {
            foreach (var ctrl in snap.Controls)
            {
                if (ctrl.Bounds.Width <= 1 || ctrl.Bounds.Height <= 1) continue;
                int s = FuzzyTokenScore(ctrl.Label, needle);
                if (s > bestScore)
                {
                    bestScore = s;
                    best = ctrl;
                }
            }
        }

        // Same-line fuzzy OCR phrase fallback (e.g. contact names in WhatsApp Web)
        if (bestScore < 55 && snap.OcrWords.Count > 0)
        {
            int maxSpan = Math.Min(4, snap.OcrWords.Count);
            for (int i = 0; i < snap.OcrWords.Count; i++)
            {
                Rectangle merged = snap.OcrWords[i].Bounds;
                if (merged.Width <= 1 || merged.Height <= 1) continue;
                var phrase = new StringBuilder(snap.OcrWords[i].Label);
                int s0 = FuzzyTokenScore(phrase.ToString(), needle);
                if (s0 >= 55 && s0 > bestScore)
                {
                    bestScore = s0;
                    best = snap.OcrWords[i];
                }
                Rectangle prev = merged;
                for (int len = 1; len < maxSpan && i + len < snap.OcrWords.Count; len++)
                {
                    var w = snap.OcrWords[i + len];
                    if (w.Bounds.Width <= 1 || w.Bounds.Height <= 1) break;
                    int maxYDiff = Math.Max(prev.Height, w.Bounds.Height) + 6;
                    if (Math.Abs(w.Bounds.Y - prev.Y) > maxYDiff ||
                        w.Bounds.X < prev.X - 10 || w.Bounds.X > prev.Right + 120)
                        break;
                    phrase.Append(' ').Append(w.Label);
                    merged = Rectangle.Union(merged, w.Bounds);
                    prev = w.Bounds;
                    int sp = FuzzyTokenScore(phrase.ToString(), needle);
                    if (sp >= 55 && sp > bestScore)
                    {
                        bestScore = sp;
                        best = new ScreenTarget(phrase.ToString(), "OCR", merged, "OCR");
                    }
                }
            }
        }

        return bestScore >= 35 ? best : null;
    }

    internal static int FuzzyTokenScore(string candidateLabel, string query)
    {
        if (string.IsNullOrWhiteSpace(candidateLabel) || string.IsNullOrWhiteSpace(query)) return 0;
        var qTokens = Tokenize(query);
        var cTokens = Tokenize(candidateLabel);
        if (qTokens.Length == 0 || cTokens.Length == 0) return 0;

        int matched = 0;
        foreach (string qt in qTokens)
        {
            string qNorm = CollapseDoubles(qt);
            string qPhon = FoldPhonetics(qNorm);
            foreach (string ct in cTokens)
            {
                string cNorm = CollapseDoubles(ct);
                string cPhon = FoldPhonetics(cNorm);
                if (cNorm == qNorm || cNorm.Contains(qNorm, StringComparison.Ordinal) ||
                    (qPhon.Length >= 4 && (cPhon == qPhon ||
                        (qPhon.Length >= 6 && EditDistanceAtMost(qPhon, cPhon, qPhon.Length >= 7 ? 2 : 1)))) ||
                    (qNorm.Length >= 4 && EditDistanceAtMost(qNorm, cNorm, qNorm.Length >= 7 ? 2 : 1)))
                {
                    matched++;
                    break;
                }
            }
        }
        return matched == 0 ? 0 : (matched * 80) / qTokens.Length;
    }

    internal static string FoldPhonetics(string s) =>
        s.Replace("th", "t", StringComparison.Ordinal)
         .Replace("sh", "s", StringComparison.Ordinal)
         .Replace("dh", "d", StringComparison.Ordinal)
         .Replace("bh", "b", StringComparison.Ordinal)
         .Replace("kh", "k", StringComparison.Ordinal)
         .Replace("gh", "g", StringComparison.Ordinal)
         .Replace("ph", "f", StringComparison.Ordinal)
         .Replace("q", "k", StringComparison.Ordinal)
         .Replace("iy", "i", StringComparison.Ordinal)
         .Replace("eo", "io", StringComparison.Ordinal)
         .Replace("ya", "ia", StringComparison.Ordinal)
         .Replace("yo", "io", StringComparison.Ordinal);

    private static string[] Tokenize(string s) =>
        s.ToLowerInvariant().Split([' ', ',', '.', '-', '_', ':', '"', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    internal static string CollapseDoubles(string s)
    {
        if (s.Length <= 1) return s;
        var sb = new StringBuilder(s.Length);
        char prev = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != prev) sb.Append(c);
            prev = c;
        }
        return sb.ToString();
    }

    private static bool EditDistanceAtMost(string a, string b, int maxDist)
    {
        if (Math.Abs(a.Length - b.Length) > maxDist) return false;
        int[] prev = new int[b.Length + 1];
        int[] curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            int minRow = curr[0];
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (curr[j] < minRow) minRow = curr[j];
            }
            if (minRow > maxDist) return false;
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length] <= maxDist;
    }

    internal static bool VerifyTargetStillPresent(nint hwnd, ScreenTarget target, out Rectangle refreshedBounds)
    {
        refreshedBounds = target.Bounds;
        if (hwnd == 0) return false;
        if (target.Source != "UIA")
            return target.Bounds.Width > 1 && target.Bounds.Height > 1;
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return false;
            var cond = new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, target.Label),
                BuildInteractiveCondition());
            var matches = root.FindAll(TreeScope.Descendants, cond);
            foreach (AutomationElement el in matches)
            {
                try
                {
                    if (el.Current.IsOffscreen) continue;
                    var rect = el.Current.BoundingRectangle;
                    if (!rect.IsEmpty && rect.Width >= 4 && rect.Height >= 4 &&
                        Math.Abs(rect.X - target.Bounds.X) <= 24 && Math.Abs(rect.Y - target.Bounds.Y) <= 24)
                    {
                        refreshedBounds = new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                        return true;
                    }
                }
                catch { /* try next */ }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryInvokeControl(nint hwnd, ScreenTarget target)
    {
        if (hwnd == 0 || target.Source != "UIA") return false;
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return false;
            var cond = new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, target.Label),
                BuildInteractiveCondition());
            var matches = root.FindAll(TreeScope.Descendants, cond);
            foreach (AutomationElement el in matches)
            {
                try
                {
                    var rect = el.Current.BoundingRectangle;
                    if (!rect.IsEmpty && Math.Abs(rect.X - target.Bounds.X) <= 12 && Math.Abs(rect.Y - target.Bounds.Y) <= 12 &&
                        el.TryGetCurrentPattern(InvokePattern.Pattern, out object? pattern) && pattern is InvokePattern inv)
                    {
                        inv.Invoke();
                        return true;
                    }
                }
                catch { /* try next */ }
            }
        }
        catch { /* fallback to mouse click */ }
        return false;
    }

    internal static string SummarizeForModel(ScreenSnapshot snap)
    {
        if (snap.IsSensitive) return "Screen access blocked on sensitive or private window.";
        if (snap.WindowHandle == 0 && snap.Controls.Count == 0 && string.IsNullOrEmpty(snap.OcrText))
            return "No active external window detected.";

        var sb = new StringBuilder();
        sb.Append($"Active app: {snap.ProcessName} | Title: {snap.WindowTitle}");
        if (snap.Controls.Count > 0)
        {
            sb.Append("\nVisible controls: ");
            var items = snap.Controls
                .Select(c => $"{c.Role}:{c.Label}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(22);
            sb.Append(string.Join(", ", items));
        }
        if (!string.IsNullOrWhiteSpace(snap.OcrText))
        {
            string excerpt = snap.OcrText.Length > 900 ? snap.OcrText[..900] + "…" : snap.OcrText;
            sb.Append("\nScreen text:\n").Append(excerpt);
        }
        string result = sb.ToString();
        return result.Length > 1800 ? result[..1800] : result;
    }

    private static Condition BuildInteractiveCondition() => new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox));

    private static IReadOnlyList<ScreenTarget> CrawlControls(nint hwnd)
    {
        var results = new List<ScreenTarget>(48);
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return results;

            var cache = new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);

            using (cache.Activate())
            {
                var found = root.FindAll(TreeScope.Descendants, BuildInteractiveCondition());
                foreach (AutomationElement child in found)
                {
                    try
                    {
                        if (child.Cached.IsOffscreen) continue;
                        var rect = child.Cached.BoundingRectangle;
                        string name = (child.Cached.Name ?? "").Trim();
                        if (!rect.IsEmpty && rect.Width >= 4 && rect.Height >= 4 && name.Length is > 0 and <= 120)
                        {
                            var bounds = new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                            string role = child.Cached.ControlType.ProgrammaticName.Replace("ControlType.", "");
                            results.Add(new ScreenTarget(name, role, bounds, "UIA"));
                            if (results.Count >= 120) break;
                        }
                    }
                    catch { /* transient UIA tree change */ }
                }
            }
        }
        catch { /* window closed or denied UIA */ }
        return results;
    }

    private static async Task<(string Text, IReadOnlyList<ScreenTarget> Words)> ReadWindowOcrAsync(Rectangle bounds, CancellationToken ct)
    {
        if (bounds.Width < 20 || bounds.Height < 20 || bounds.Width > 5000 || bounds.Height > 3000)
            return ("", []);

        try
        {
            byte[] png;
            using (new ScreenPicker.PhysicalPixels())
            {
                using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bitmap))
                    g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);

                // Re-verify after CopyFromScreen to close TOCTOU window changes.
                ScreenSafety.EnsureAllowed(bounds);

                using var ms = new MemoryStream();
                bitmap.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }

            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return ("", []);

            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(png.AsBuffer());
            ras.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ras);
            using var frame = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            ct.ThrowIfCancellationRequested();

            var ocr = await engine.RecognizeAsync(frame);
            var words = new List<ScreenTarget>();
            var lines = new List<string>();
            foreach (var line in ocr.Lines)
            {
                if (!string.IsNullOrWhiteSpace(line.Text)) lines.Add(line.Text.Trim());
                foreach (var w in line.Words)
                {
                    if (string.IsNullOrWhiteSpace(w.Text)) continue;
                    var r = w.BoundingRect;
                    words.Add(new ScreenTarget(w.Text.Trim(), "OCR",
                        new Rectangle(bounds.X + (int)r.X, bounds.Y + (int)r.Y, Math.Max(1, (int)r.Width), Math.Max(1, (int)r.Height)),
                        "OCR"));
                }
            }
            return (string.Join("\n", lines), words);
        }
        catch (OperationCanceledException) { throw; }
        catch { return ("", []); }
    }

    internal static string ReadWindowTitle(nint hwnd)
    {
        var sb = new StringBuilder(512);
        int len = GetWindowTextW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : "";
    }

    internal static Rectangle ReadWindowBounds(nint hwnd)
    {
        using var _ = new ScreenPicker.PhysicalPixels();
        if (DwmGetWindowAttribute(hwnd, 9, out NativeRect rect, 16) == 0 || GetWindowRect(hwnd, out rect))
            return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return Rectangle.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out NativeRect rect, int cbSize);
}
