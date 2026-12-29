using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using Dot.Capture;
using Point = System.Drawing.Point;

namespace Dot.Skydive;

/// <summary>Draws structured figures on Microsoft Paint's canvas using UIA bounds detection and safe pointer strokes.</summary>
internal static class PaintDrawer
{
    private static readonly string[] KnownShapes =
    [
        "house", "star", "circle", "oval", "square", "rectangle", "triangle", "heart", "smiley", "tree", "sun"
    ];

    private static readonly string[] KnownColors =
    [
        "Dark red", "Blue-gray", "Light yellow", "Black", "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Brown", "Gray"
    ];

    internal static bool IsKnownShape(string subject) => NormalizeShape(subject) != null;

    internal static string? NormalizeShape(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = Regex.Replace(raw.Trim().ToLowerInvariant(), @"\s+", " ");
        foreach (string color in KnownColors)
            s = Regex.Replace(s, $@"\b{Regex.Escape(color.ToLowerInvariant())}\b", "", RegexOptions.CultureInvariant).Trim();
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s switch
        {
            "house" or "home" or "hut" or "cottage" or "building" or "veedu" or "வீடு" or "வீட்டை" => "house",
            "star" or "natchathiram" or "நட்சத்திரம்" => "star",
            "circle" or "oval" or "ring" or "round" or "vattam" or "வட்டம்" => "circle",
            "square" or "box" or "sathuram" or "சதுரம்" => "square",
            "rectangle" or "sevvagam" or "செவ்வகம்" => "rectangle",
            "triangle" or "mukkonam" or "முக்கோணம்" => "triangle",
            "heart" or "love" => "heart",
            "smiley" or "smile" or "happy face" or "face" or "emoji" => "smiley",
            "tree" or "maram" or "மரம்" => "tree",
            "sun" or "suriyan" or "சூரியன்" => "sun",
            _ => KnownShapes.FirstOrDefault(k => s.Contains(k, StringComparison.Ordinal))
        };
    }

    internal static (string Subject, string Color) ParseSubjectAndColor(string raw)
    {
        string text = (raw ?? "").Trim();
        string chosenColor = "";
        foreach (string color in KnownColors)
        {
            if (Regex.IsMatch(text, $@"\b{Regex.Escape(color)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                chosenColor = color;
                break;
            }
        }
        string cleanSubject = NormalizeShape(text) ?? Regex.Replace(text.ToLowerInvariant(), @"\s+", " ").Trim();
        return (cleanSubject, chosenColor);
    }

    internal static IReadOnlyList<Point[]> BuildCanvasStrokes(string subject, Rectangle safeCanvasBounds)
    {
        string shape = NormalizeShape(subject) ?? throw new InvalidOperationException(
            $"Paint is open. Try saying 'draw a house', 'draw a star', 'draw a circle', 'draw a square', 'draw a triangle', 'draw a tree', 'draw a heart', or 'draw a smiley'.");

        int w = Math.Max(40, safeCanvasBounds.Width);
        int h = Math.Max(40, safeCanvasBounds.Height);
        int side = Math.Min(w, h);
        int originX = safeCanvasBounds.X + (w - side) / 2;
        int originY = safeCanvasBounds.Y + (h - side) / 2;

        Point Map(double nx, double ny) => new(
            Math.Clamp(originX + (int)Math.Round(nx * side), safeCanvasBounds.Left, safeCanvasBounds.Right - 1),
            Math.Clamp(originY + (int)Math.Round(ny * side), safeCanvasBounds.Top, safeCanvasBounds.Bottom - 1));

        Point[] Poly(params (double X, double Y)[] pts) => pts.Select(p => Map(p.X, p.Y)).ToArray();

        Point[] Circle(double cx, double cy, double r, int segments = 32)
        {
            var pts = new Point[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                double a = (2.0 * Math.PI * i) / segments;
                pts[i] = Map(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
            }
            return pts;
        }

        Point[] Arc(double cx, double cy, double r, double startRad, double endRad, int segments = 16)
        {
            var pts = new Point[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                double a = startRad + (endRad - startRad) * i / segments;
                pts[i] = Map(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
            }
            return pts;
        }

        return shape switch
        {
            "house" =>
            [
                // Outer house walls
                Poly((0.24, 0.45), (0.24, 0.88), (0.76, 0.88), (0.76, 0.45), (0.24, 0.45)),
                // Pitched roof with slight eaves overhang
                Poly((0.17, 0.46), (0.50, 0.14), (0.83, 0.46), (0.17, 0.46)),
                // Chimney
                Poly((0.64, 0.27), (0.64, 0.15), (0.72, 0.15), (0.72, 0.35)),
                // Front door
                Poly((0.43, 0.88), (0.43, 0.64), (0.57, 0.64), (0.57, 0.88)),
                // Left window frame & panes
                Poly((0.28, 0.54), (0.38, 0.54), (0.38, 0.67), (0.28, 0.67), (0.28, 0.54)),
                Poly((0.33, 0.54), (0.33, 0.67)),
                Poly((0.28, 0.605), (0.38, 0.605)),
                // Right window frame & panes
                Poly((0.62, 0.54), (0.72, 0.54), (0.72, 0.67), (0.62, 0.67), (0.62, 0.54)),
                Poly((0.67, 0.54), (0.67, 0.67)),
                Poly((0.62, 0.605), (0.72, 0.605)),
                // Ground baseline
                Poly((0.12, 0.88), (0.88, 0.88))
            ],
            "star" =>
            [
                BuildStar(Map)
            ],
            "circle" =>
            [
                Circle(0.5, 0.5, 0.34)
            ],
            "square" =>
            [
                Poly((0.22, 0.22), (0.78, 0.22), (0.78, 0.78), (0.22, 0.78), (0.22, 0.22))
            ],
            "rectangle" =>
            [
                Poly((0.15, 0.28), (0.85, 0.28), (0.85, 0.72), (0.15, 0.72), (0.15, 0.28))
            ],
            "triangle" =>
            [
                Poly((0.50, 0.16), (0.84, 0.82), (0.16, 0.82), (0.50, 0.16))
            ],
            "heart" =>
            [
                BuildHeart(Map)
            ],
            "smiley" =>
            [
                Circle(0.50, 0.50, 0.35),
                Circle(0.37, 0.40, 0.04, 12),
                Circle(0.63, 0.40, 0.04, 12),
                Arc(0.50, 0.48, 0.20, 0.2 * Math.PI, 0.8 * Math.PI, 16)
            ],
            "tree" =>
            [
                Poly((0.44, 0.88), (0.44, 0.56), (0.56, 0.56), (0.56, 0.88), (0.44, 0.88)),
                Circle(0.50, 0.38, 0.22, 28),
                Circle(0.36, 0.45, 0.14, 20),
                Circle(0.64, 0.45, 0.14, 20)
            ],
            "sun" => BuildSun(Map, Circle),
            _ => [Poly((0.25, 0.25), (0.75, 0.25), (0.75, 0.75), (0.25, 0.75), (0.25, 0.25))]
        };
    }

    private static Point[] BuildStar(Func<double, double, Point> map)
    {
        var pts = new Point[11];
        for (int i = 0; i <= 10; i++)
        {
            double angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
            double radius = (i % 2 == 0) ? 0.36 : 0.15;
            pts[i] = map(0.5 + radius * Math.Cos(angle), 0.52 + radius * Math.Sin(angle));
        }
        return pts;
    }

    private static Point[] BuildHeart(Func<double, double, Point> map)
    {
        const int n = 36;
        var pts = new Point[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double t = 2.0 * Math.PI * i / n;
            double x = 16.0 * Math.Pow(Math.Sin(t), 3);
            double y = -(13.0 * Math.Cos(t) - 5.0 * Math.Cos(2 * t) - 2.0 * Math.Cos(3 * t) - Math.Cos(4 * t));
            pts[i] = map(0.5 + x / 44.0, 0.46 + y / 44.0);
        }
        return pts;
    }

    private static Point[][] BuildSun(Func<double, double, Point> map, Func<double, double, double, int, Point[]> circle)
    {
        var list = new List<Point[]>(9) { circle(0.5, 0.5, 0.19, 28) };
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4.0;
            list.Add([
                map(0.5 + 0.25 * Math.Cos(a), 0.5 + 0.25 * Math.Sin(a)),
                map(0.5 + 0.38 * Math.Cos(a), 0.5 + 0.38 * Math.Sin(a))
            ]);
        }
        return [.. list];
    }

    internal static async Task<string> DrawInPaintAsync(string rawSubject, string requestedColor, Action? stepAsidePanel, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (subject, inlineColor) = ParseSubjectAndColor(rawSubject);
        string color = !string.IsNullOrWhiteSpace(requestedColor) ? requestedColor : inlineColor;
        if (!IsKnownShape(subject))
            throw new InvalidOperationException("Paint is open. Try 'draw a house', 'draw a star', 'draw a circle', 'draw a triangle', 'draw a tree', 'draw a heart', or 'draw a smiley'.");

        nint hwnd = AppCatalog.FindMatchingWindows("Paint").FirstOrDefault()?.Handle ?? 0;
        if (hwnd == 0)
            throw new WindowNotFoundException("Paint");

        stepAsidePanel?.Invoke();
        await Task.Delay(110, ct).ConfigureAwait(false);
        AppCatalog.FocusWindowHandle(hwnd);
        InputDriver.FocusAndVerifyExternalWindow(hwnd);

        var (canvasBounds, needsBrushSwitch) = await Task.Run(() => LocatePaintCanvasAndTool(hwnd), ct).ConfigureAwait(false);
        if (canvasBounds.Width < 120 || canvasBounds.Height < 100)
            throw new InvalidOperationException("Paint opened, but I couldn't locate the drawing canvas area.");

        if (needsBrushSwitch)
            TrySelectPaintTool(hwnd, "PencilTool", "Pencil", ct);

        if (!string.IsNullOrWhiteSpace(color))
            TrySelectPaintTool(hwnd, "", color, ct);

        var strokes = BuildCanvasStrokes(subject, canvasBounds);
        await Task.Run(() =>
        {
            foreach (var stroke in strokes)
            {
                ct.ThrowIfCancellationRequested();
                InputDriver.DragStroke(hwnd, canvasBounds, stroke, ct);
            }
        }, ct).ConfigureAwait(false);

        return $"Drew a {subject} in Paint.";
    }

    private static (Rectangle SafeCanvasBounds, bool NeedsBrushSwitch) LocatePaintCanvasAndTool(nint hwnd)
    {
        using var _ = new ScreenPicker.PhysicalPixels();
        Rectangle winBounds = UiInspector.ReadWindowBounds(hwnd);
        Rectangle rawCanvas = Rectangle.Empty;
        bool needsSwitch = false;

        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root != null)
            {
                var canvasEl = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "image"));
                if (canvasEl != null)
                {
                    Rect r = canvasEl.Current.BoundingRectangle;
                    if (!r.IsEmpty && r.Width >= 140 && r.Height >= 100)
                    {
                        rawCanvas = new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y),
                            (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                        string modeName = canvasEl.Current.Name ?? "";
                        if (!modeName.Contains("Pencil", StringComparison.OrdinalIgnoreCase) &&
                            !modeName.Contains("Brush", StringComparison.OrdinalIgnoreCase))
                            needsSwitch = true;
                    }
                }

                if (rawCanvas.IsEmpty)
                {
                    var viewerEl = root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty, "scrollViewer"));
                    if (viewerEl != null)
                    {
                        Rect r = viewerEl.Current.BoundingRectangle;
                        if (!r.IsEmpty && r.Width >= 180 && r.Height >= 140)
                        {
                            rawCanvas = new Rectangle((int)Math.Round(r.X) + 32, (int)Math.Round(r.Y) + 24,
                                (int)Math.Round(r.Width) - 64, (int)Math.Round(r.Height) - 48);
                        }
                    }
                }
            }
        }
        catch { /* fall back to window client area below ribbon */ }

        if (rawCanvas.IsEmpty && winBounds.Width >= 320 && winBounds.Height >= 340)
        {
            rawCanvas = new Rectangle(
                winBounds.X + 72,
                winBounds.Y + 210,
                winBounds.Width - 144,
                winBounds.Height - 270);
        }

        if (rawCanvas.IsEmpty) return (Rectangle.Empty, needsSwitch);

        var workArea = ScreenPicker.MonitorWorkAreaForPoint(
            rawCanvas.X + rawCanvas.Width / 2,
            rawCanvas.Y + rawCanvas.Height / 2);
        if (workArea.Width >= 200 && workArea.Height >= 200)
            rawCanvas = Rectangle.Intersect(rawCanvas, workArea);

        int insetX = Math.Clamp(rawCanvas.Width / 10, 20, 56);
        int insetY = Math.Clamp(rawCanvas.Height / 10, 20, 56);
        var padded = new Rectangle(
            rawCanvas.X + insetX,
            rawCanvas.Y + insetY,
            Math.Max(0, rawCanvas.Width - 2 * insetX),
            Math.Max(0, rawCanvas.Height - 2 * insetY));
        return (padded, needsSwitch);
    }

    private static void TrySelectPaintTool(nint hwnd, string automationId, string name, CancellationToken ct)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return;
            AutomationElement? el = !string.IsNullOrWhiteSpace(automationId)
                ? root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, automationId))
                : null;
            if (el == null && !string.IsNullOrWhiteSpace(name))
            {
                el = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
            }
            if (el == null || el.Current.IsOffscreen || !el.Current.IsEnabled) return;
            Rect r = el.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width < 4 || r.Height < 4) return;
            int cx = (int)Math.Round(r.X + r.Width / 2.0);
            int cy = (int)Math.Round(r.Y + r.Height / 2.0);
            InputDriver.ClickAt(cx, cy, hwnd, false, false, null, ct);
            Thread.Sleep(60);
        }
        catch { /* tool selection is best-effort; canvas strokes continue with active tool */ }
    }
}
