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

// An observation lasts only for the current action. Keep monitor identity out
// of prompts and logs. A matching rectangle can belong to a different display
// after docking, a resolution change, or a per-monitor scale adjustment.
internal sealed record TargetDisplay(nint Monitor, string Device, Rectangle Bounds, uint DpiX, uint DpiY);

internal sealed record ScreenTarget(string Label, string Role, Rectangle Bounds, string Source,
    string RuntimeId = "", bool UnsafeMetadata = false)
{
    internal TargetDisplay? Display { get; init; }
}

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
    internal static bool IsFresh(ScreenSnapshot snap, TimeSpan? maxAge = null)
    {
        var age = DateTimeOffset.UtcNow - snap.CapturedAt;
        return age >= TimeSpan.Zero && age <= (maxAge ?? TimeSpan.FromMilliseconds(1500));
    }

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

    // Discovery only. OCR can suggest a label for the user, but is never executable.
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

    internal static string[] FindSimilarControls(ScreenSnapshot snap, string query, int max = 4)
    {
        if (snap.IsSensitive || string.IsNullOrWhiteSpace(query) || max <= 0) return [];
        string needle = query.Trim();
        var scored = new List<(string Label, int Score)>();
        foreach (var ctrl in snap.Controls.Concat(snap.OcrWords))
        {
            if (ctrl.Bounds.Width <= 1 || ctrl.Bounds.Height <= 1 || string.IsNullOrWhiteSpace(ctrl.Label)) continue;
            string label = ctrl.Label.Trim();
            int s = 0;
            if (label.Equals(needle, StringComparison.OrdinalIgnoreCase)) s = 100;
            else if (label.StartsWith(needle, StringComparison.OrdinalIgnoreCase)) s = 75;
            else if (label.Contains(needle, StringComparison.OrdinalIgnoreCase)) s = 55;
            else s = FuzzyTokenScore(label, needle);
            if (s >= 35) scored.Add((label, s));
        }
        return scored
            .OrderByDescending(x => x.Score)
            .Select(x => x.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToArray();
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

    internal static bool VerifiedControl(ScreenTarget expected, ScreenTarget observed, string processName) =>
        expected.Source == "UIA" && expected == observed && !observed.UnsafeMetadata &&
        !string.IsNullOrWhiteSpace(observed.RuntimeId) &&
        observed.Bounds.Width >= 4 && observed.Bounds.Height >= 4 &&
        observed.Role is "Button" or "MenuItem" or "TabItem" or "ListItem" or "Hyperlink" or "Edit" &&
        ActionPolicy.IsKnownNavigation(observed.Label, processName);

    internal static bool VerifyTargetStillPresent(nint hwnd, ScreenTarget target, out Rectangle refreshedBounds)
    {
        bool verified = ResolveControl(hwnd, target) != null;
        refreshedBounds = verified ? target.Bounds : Rectangle.Empty;
        return verified;
    }

    internal static bool VerifySafeUiResultPresent(nint hwnd, ScreenTarget target)
    {
        if (hwnd == 0 || target.Source != "UIA" || target.UnsafeMetadata || target.Display == null ||
            string.IsNullOrWhiteSpace(target.RuntimeId) || ActionPolicy.IsDangerousControlLabel(target.Label) ||
            !InputDriver.SameWindow(hwnd, GetForegroundWindow()))
            return false;
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var box = target.Bounds;
            var center = new Point(checked(box.Left + box.Width / 2), checked(box.Top + box.Height / 2));
            if (GetAncestor(WindowFromPoint(center), 2) != hwnd) return false;
            var hit = AutomationElement.FromPoint(new System.Windows.Point(center.X, center.Y));
            for (int depth = 0; hit != null && depth < 3; depth++)
            {
                if (DescribeControl(hit, cached: false) is { } current &&
                    current.RuntimeId == target.RuntimeId &&
                    current.Label == target.Label &&
                    current.Display == target.Display &&
                    !current.UnsafeMetadata)
                    return true;
                hit = TreeWalker.ControlViewWalker.GetParent(hit);
            }
        }
        catch { }
        return false;
    }

    // Use the actual hit point for straddling windows. Cache the expensive
    // per-monitor queries only during one bounded crawl, never during dispatch.
    internal static TargetDisplay? DisplayFor(Rectangle bounds, Dictionary<nint, TargetDisplay>? displays = null)
    {
        var center = new Point(checked(bounds.X + bounds.Width / 2), checked(bounds.Y + bounds.Height / 2));
        nint monitor = MonitorFromPoint(center, 0 /* MONITOR_DEFAULTTONULL */);
        if (monitor == 0) return null;
        if (displays != null && displays.TryGetValue(monitor, out var cached)) return cached;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info) || string.IsNullOrEmpty(info.Device) ||
            GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint x, out uint y) != 0 || x == 0 || y == 0)
            return null;
        var r = info.Monitor;
        var area = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        if (!area.Contains(center)) return null;
        var display = new TargetDisplay(monitor, info.Device, area, x, y);
        if (displays != null) displays[monitor] = display;
        return display;
    }

    internal static bool SameDisplay(ScreenTarget target)
    {
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            return target.Display != null && target.Display == DisplayFor(target.Bounds);
        }
        catch { return false; }
    }

    // Hit-test in physical screen pixels, including negative coordinates. A
    // matching name somewhere else in the tree is insufficient when a button
    // has moved, changed meaning, become covered or switched monitors.
    private static AutomationElement? ResolveControl(nint hwnd, ScreenTarget target)
    {
        if (hwnd == 0 || target.Source != "UIA" || target.UnsafeMetadata || target.Display == null ||
            string.IsNullOrWhiteSpace(target.RuntimeId) || !InputDriver.SameWindow(hwnd, GetForegroundWindow()))
            return null;
        try
        {
            using var _ = new ScreenPicker.PhysicalPixels();
            var box = target.Bounds;
            var center = new Point(checked(box.Left + box.Width / 2), checked(box.Top + box.Height / 2));
            if (GetAncestor(WindowFromPoint(center), 2 /* GA_ROOT */) != hwnd ||
                GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == 0 || pid == Environment.ProcessId)
                return null;
            using var process = Process.GetProcessById((int)pid);
            var hit = AutomationElement.FromPoint(new System.Windows.Point(center.X, center.Y));
            // A text child is permitted only if it repeats the exact button label.
            if (hit?.Current.ControlType == ControlType.Text && hit.Current.Name == target.Label)
                hit = TreeWalker.ControlViewWalker.GetParent(hit);
            if (hit == null || DescribeControl(hit, cached: false) is not { } current ||
                !VerifiedControl(target, current, process.ProcessName) ||
                GetAncestor(WindowFromPoint(center), 2) != hwnd || GetForegroundWindow() != hwnd) return null;
            return hit;
        }
        catch { return null; } // Missing UIA metadata, inaccessible or replaced window.
    }

    internal static bool TryInvokeControl(nint hwnd, ScreenTarget target, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var hit = ResolveControl(hwnd, target);
        if (hit == null || !hit.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern) ||
            pattern is not InvokePattern invoke) return false;
        InputDriver.EnsureSafeTarget(hwnd);
        if (ResolveControl(hwnd, target) == null)
            throw new InvalidOperationException("The control changed. Check the window and try again.");
        ct.ThrowIfCancellationRequested();
        // Invocation failures are ambiguous. Never retry a possibly completed operation with a mouse click.
        invoke.Invoke();
        return true;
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
                .DistinctBy(c => (c.Role, c.Label.ToLowerInvariant()))
                .Take(22)
                .Select((c, i) => $"[e{i + 1}] {c.Role}:{c.Label}");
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

    private static ScreenTarget? DescribeControl(AutomationElement element, bool cached,
        Dictionary<nint, TargetDisplay>? displays = null)
    {
        var info = cached ? element.Cached : element.Current;
        if (info.IsOffscreen || info.IsPassword) return null;
        var rect = info.BoundingRectangle;
        string name = (info.Name ?? "").Trim();
        if (rect.IsEmpty || rect.Width < 4 || rect.Height < 4 || name.Length is 0 or > 120) return null;
        var bounds = new Rectangle((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
        string role = info.ControlType.ProgrammaticName.Replace("ControlType.", "");
        bool blocked = !info.IsEnabled || ActionPolicy.UnsafeDescriptor(info.AutomationId) ||
            ActionPolicy.UnsafeDescriptor(info.HelpText);
        // Keep only an ephemeral identity and a safety flag. Text from help and
        // automation IDs must not be added to logs, prompts or transcripts.
        return new ScreenTarget(name, role, bounds, "UIA", string.Join(".", element.GetRuntimeId()), blocked)
        {
            Display = DisplayFor(bounds, displays)
        };
    }

    internal static IReadOnlyList<ScreenTarget> CrawlControls(nint hwnd)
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
            cache.Add(AutomationElement.IsPasswordProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.HelpTextProperty);

            var displays = new Dictionary<nint, TargetDisplay>();
            void ReadTree()
            {
                using (cache.Activate())
                {
                    var found = root.FindAll(TreeScope.Descendants, BuildInteractiveCondition());
                    foreach (AutomationElement child in found)
                    {
                        try
                        {
                            if (DescribeControl(child, cached: true, displays) is not { } target) continue;
                            results.Add(target);
                            if (results.Count >= 120) break;
                        }
                        catch { /* transient UIA tree change */ }
                    }
                }
            }

            ReadTree();
            if (results.Count == 0 && IsChromiumHost(hwnd))
            {
                // Bounded BUADive-style top-level Chromium UIA wake (40ms timeout), intentionally NOT waking RenderWidget web contents.
                WakeOuterChromiumHost(hwnd);
                ReadTree();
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int kind, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point pt);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    private static bool IsChromiumHost(nint hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 &&
            sb.ToString().Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase);
    }

    private static void WakeOuterChromiumHost(nint hwnd)
    {
        const uint wmGetObject = 0x003D;
        const uint smtoAbortIfHung = 0x0002;
        const nint objIdClient = -4;
        SendMessageTimeoutW(hwnd, wmGetObject, 0, objIdClient, smtoAbortIfHung, 40, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, StringBuilder name, int maxCount);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out NativeRect rect, int cbSize);
}
