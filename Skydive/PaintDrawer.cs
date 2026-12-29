using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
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
        "house", "star", "circle", "oval", "square", "rectangle", "triangle", "heart", "smiley", "tree", "sun",
        "elephant", "flower", "car", "fish", "cat", "bird", "boat", "rocket", "mountain", "apple", "butterfly", "scenery"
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
            "elephant" or "yannai" or "yanai" or "யானை" => "elephant",
            "flower" or "rose" or "lotus" or "poo" or "பூ" => "flower",
            "car" or "bus" or "truck" or "vehicle" => "car",
            "fish" or "meen" or "மீன்" => "fish",
            "cat" or "kitty" or "poonai" or "பூனை" => "cat",
            "bird" or "paravai" or "பறவை" => "bird",
            "boat" or "ship" or "padagu" or "படகு" => "boat",
            "rocket" or "spaceship" => "rocket",
            "mountain" or "mountains" or "hill" or "hills" or "malai" or "மலை" => "mountain",
            "apple" or "fruit" => "apple",
            "butterfly" or "vannathupoochi" or "வண்ணத்துப்பூச்சி" => "butterfly",
            "scenery" or "scenary" or "natural scenery" or "natural scenary" or "nature"
                or "nature scene" or "natural scene" or "landscape" or "mountain scenery"
                or "village scenery" or "iyarkai" or "இயற்கை" => "scenery",
            _ when s.Contains("scener", StringComparison.Ordinal) || s.Contains("scenar", StringComparison.Ordinal)
                   || s.Contains("landscape", StringComparison.Ordinal) => "scenery",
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

        Point[] Ellipse(double cx, double cy, double rx, double ry, int segments = 32)
        {
            var pts = new Point[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                double a = (2.0 * Math.PI * i) / segments;
                pts[i] = Map(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a));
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
            "oval" =>
            [
                Ellipse(0.5, 0.5, 0.38, 0.24)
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
            "elephant" =>
            [
                Ellipse(0.46, 0.52, 0.26, 0.18, 28),
                Circle(0.71, 0.43, 0.115, 22),
                Ellipse(0.64, 0.44, 0.075, 0.105, 18),
                Poly((0.81, 0.44), (0.88, 0.54), (0.89, 0.68), (0.84, 0.74), (0.79, 0.71), (0.82, 0.64), (0.80, 0.53)),
                Poly((0.77, 0.52), (0.86, 0.54), (0.89, 0.50)),
                Poly((0.26, 0.63), (0.26, 0.86), (0.33, 0.86), (0.33, 0.67)),
                Poly((0.37, 0.66), (0.37, 0.86), (0.44, 0.86), (0.44, 0.68)),
                Poly((0.52, 0.67), (0.52, 0.86), (0.59, 0.86), (0.59, 0.65)),
                Poly((0.63, 0.63), (0.63, 0.86), (0.70, 0.86), (0.70, 0.55)),
                Poly((0.20, 0.49), (0.14, 0.63), (0.12, 0.68)),
                Circle(0.75, 0.39, 0.018, 10)
            ],
            "flower" => BuildFlower(Map, Circle),
            "car" =>
            [
                Poly((0.14, 0.66), (0.14, 0.50), (0.30, 0.48), (0.39, 0.31), (0.66, 0.31), (0.76, 0.48), (0.88, 0.51), (0.88, 0.66), (0.14, 0.66)),
                Poly((0.33, 0.47), (0.41, 0.35), (0.64, 0.35), (0.72, 0.47), (0.33, 0.47)),
                Poly((0.52, 0.35), (0.52, 0.47)),
                Circle(0.31, 0.69, 0.08, 20),
                Circle(0.71, 0.69, 0.08, 20)
            ],
            "fish" =>
            [
                Ellipse(0.46, 0.50, 0.25, 0.14, 28),
                Poly((0.69, 0.50), (0.86, 0.35), (0.86, 0.65), (0.69, 0.50)),
                Poly((0.40, 0.37), (0.48, 0.26), (0.55, 0.37)),
                Circle(0.28, 0.47, 0.025, 12),
                Arc(0.26, 0.52, 0.06, 0.1 * Math.PI, 0.7 * Math.PI, 10)
            ],
            "cat" =>
            [
                Circle(0.50, 0.36, 0.14, 24),
                Poly((0.38, 0.27), (0.37, 0.14), (0.46, 0.23)),
                Poly((0.62, 0.27), (0.63, 0.14), (0.54, 0.23)),
                Ellipse(0.50, 0.65, 0.16, 0.19, 24),
                Poly((0.65, 0.74), (0.79, 0.66), (0.83, 0.50), (0.79, 0.42)),
                Circle(0.45, 0.34, 0.02, 10),
                Circle(0.55, 0.34, 0.02, 10),
                Poly((0.48, 0.39), (0.52, 0.39), (0.50, 0.42), (0.48, 0.39))
            ],
            "bird" =>
            [
                Ellipse(0.47, 0.56, 0.20, 0.13, 24),
                Circle(0.66, 0.41, 0.09, 20),
                Poly((0.75, 0.40), (0.84, 0.43), (0.75, 0.45)),
                Poly((0.28, 0.55), (0.14, 0.46), (0.18, 0.60), (0.28, 0.55)),
                Arc(0.48, 0.50, 0.14, 0.9 * Math.PI, 1.9 * Math.PI, 14),
                Poly((0.45, 0.69), (0.45, 0.84)),
                Poly((0.53, 0.69), (0.53, 0.84)),
                Circle(0.68, 0.39, 0.018, 8)
            ],
            "boat" =>
            [
                Poly((0.18, 0.60), (0.82, 0.60), (0.71, 0.78), (0.29, 0.78), (0.18, 0.60)),
                Poly((0.50, 0.60), (0.50, 0.20)),
                Poly((0.50, 0.22), (0.75, 0.54), (0.50, 0.54)),
                Poly((0.50, 0.28), (0.31, 0.54), (0.50, 0.54)),
                Poly((0.12, 0.82), (0.30, 0.79), (0.50, 0.83), (0.70, 0.79), (0.88, 0.82))
            ],
            "rocket" =>
            [
                Poly((0.50, 0.12), (0.61, 0.32), (0.61, 0.70), (0.39, 0.70), (0.39, 0.32), (0.50, 0.12)),
                Poly((0.39, 0.58), (0.26, 0.76), (0.39, 0.70)),
                Poly((0.61, 0.58), (0.74, 0.76), (0.61, 0.70)),
                Circle(0.50, 0.42, 0.06, 16),
                Poly((0.43, 0.70), (0.50, 0.88), (0.57, 0.70))
            ],
            "mountain" =>
            [
                Poly((0.12, 0.82), (0.38, 0.28), (0.64, 0.82), (0.12, 0.82)),
                Poly((0.46, 0.82), (0.68, 0.38), (0.88, 0.82), (0.46, 0.82)),
                Poly((0.31, 0.42), (0.38, 0.46), (0.45, 0.42)),
                Circle(0.80, 0.22, 0.08, 18)
            ],
            "apple" =>
            [
                BuildApple(Map),
                Poly((0.50, 0.28), (0.52, 0.16)),
                Ellipse(0.59, 0.20, 0.07, 0.035, 14)
            ],
            "butterfly" =>
            [
                Ellipse(0.50, 0.52, 0.04, 0.24, 18),
                Ellipse(0.32, 0.40, 0.16, 0.13, 20),
                Ellipse(0.68, 0.40, 0.16, 0.13, 20),
                Ellipse(0.35, 0.62, 0.13, 0.11, 18),
                Ellipse(0.65, 0.62, 0.13, 0.11, 18),
                Poly((0.48, 0.29), (0.40, 0.17)),
                Poly((0.52, 0.29), (0.60, 0.17))
            ],
            "scenery" => BuildScenery(Map, Arc),
            _ => [Poly((0.25, 0.25), (0.75, 0.25), (0.75, 0.75), (0.25, 0.75), (0.25, 0.25))]
        };
    }

    private static Point[][] BuildScenery(
        Func<double, double, Point> map,
        Func<double, double, double, double, double, int, Point[]> arc)
    {
        return
        [
            // Layered horizon frame baseline
            [map(0.06, 0.58), map(0.94, 0.58)],
            // Rising sun nestled between the mountain peaks + 5 gentle rays
            arc(0.50, 0.45, 0.09, Math.PI, 2.0 * Math.PI, 18),
            [map(0.50, 0.33), map(0.50, 0.26)],
            [map(0.41, 0.37), map(0.36, 0.32)],
            [map(0.59, 0.37), map(0.64, 0.32)],
            [map(0.38, 0.43), map(0.32, 0.41)],
            [map(0.62, 0.43), map(0.68, 0.41)],
            // Left and right mountain peaks + ridge
            [map(0.06, 0.58), map(0.28, 0.24), map(0.50, 0.58)],
            [map(0.38, 0.58), map(0.66, 0.20), map(0.94, 0.58)],
            // Snow-cap zigzags
            [map(0.22, 0.33), map(0.26, 0.36), map(0.30, 0.33), map(0.34, 0.36)],
            [map(0.58, 0.31), map(0.63, 0.34), map(0.68, 0.30), map(0.73, 0.33)],
            // Winding river from the valley toward foreground
            [map(0.45, 0.58), map(0.36, 0.68), map(0.44, 0.78), map(0.30, 0.90)],
            [map(0.53, 0.58), map(0.47, 0.69), map(0.58, 0.79), map(0.48, 0.90)],
            // Foreground hill on the right
            [map(0.60, 0.90), map(0.72, 0.76), map(0.86, 0.73), map(0.94, 0.77)],
            // Tree on right bank (trunk + canopy)
            [map(0.79, 0.75), map(0.79, 0.56)],
            [map(0.82, 0.75), map(0.82, 0.56)],
            arc(0.805, 0.50, 0.085, 0.0, 2.0 * Math.PI, 20),
            // Two birds flying in sky
            [map(0.14, 0.19), map(0.18, 0.16), map(0.21, 0.20), map(0.24, 0.16), map(0.28, 0.19)],
            [map(0.33, 0.14), map(0.36, 0.12), map(0.38, 0.15), map(0.40, 0.12), map(0.43, 0.14)]
        ];
    }

    private static Point[] BuildApple(Func<double, double, Point> map)
    {
        const int n = 36;
        var pts = new Point[n + 1];
        for (int i = 0; i <= n; i++)
        {
            double a = 2.0 * Math.PI * i / n;
            double r = 0.24 + 0.05 * Math.Cos(2 * a) + 0.04 * Math.Sin(a);
            pts[i] = map(0.5 + r * Math.Cos(a), 0.55 + r * Math.Sin(a));
        }
        return pts;
    }

    private static Point[][] BuildFlower(Func<double, double, Point> map, Func<double, double, double, int, Point[]> circle)
    {
        var list = new List<Point[]>(9)
        {
            new[] { map(0.50, 0.48), map(0.50, 0.88) },
            new[] { map(0.50, 0.72), map(0.36, 0.64), map(0.46, 0.67) },
            new[] { map(0.50, 0.75), map(0.64, 0.67), map(0.54, 0.70) },
            circle(0.50, 0.36, 0.07, 18)
        };
        for (int i = 0; i < 6; i++)
        {
            double a = i * Math.PI / 3.0;
            list.Add(circle(0.50 + 0.13 * Math.Cos(a), 0.36 + 0.13 * Math.Sin(a), 0.07, 16));
        }
        return [.. list];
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

    internal static async Task<string> DrawInPaintAsync(
        string rawSubject,
        string requestedColor,
        Action? stepAsidePanel,
        CancellationToken ct,
        nint resumedWindow = 0,
        Func<string, Rectangle, CancellationToken, Task<IReadOnlyList<Point[]>?>>? customStrokePlanner = null)
    {
        ct.ThrowIfCancellationRequested();
        var (subject, inlineColor) = ParseSubjectAndColor(rawSubject);
        string color = !string.IsNullOrWhiteSpace(requestedColor) ? requestedColor : inlineColor;
        bool known = IsKnownShape(subject);
        if (!known && (customStrokePlanner == null || string.IsNullOrWhiteSpace(subject)))
            throw new InvalidOperationException("Paint is open. Try 'draw a house', 'draw an elephant', 'draw a star', 'draw a circle', 'draw a car', or 'draw a flower'.");

        nint hwnd = AppCatalog.FindMatchingWindows("Paint").FirstOrDefault(w => resumedWindow == 0 || w.Handle == resumedWindow)?.Handle ?? 0;
        if (hwnd == 0)
            throw new WindowNotFoundException("Paint");

        stepAsidePanel?.Invoke();
        await Task.Delay(110, ct).ConfigureAwait(false);
        AppCatalog.FocusWindowHandle(hwnd);
        InputDriver.FocusAndVerifyExternalWindow(hwnd);

        var (canvasBounds, needsBrushSwitch) = await Task.Run(() => LocatePaintCanvasAndTool(hwnd), ct).ConfigureAwait(false);
        if (canvasBounds.Width < 120 || canvasBounds.Height < 100)
            throw new InvalidOperationException("Paint opened, but I couldn't locate the drawing canvas area.");

        IReadOnlyList<Point[]>? strokes = known
            ? BuildCanvasStrokes(subject, canvasBounds)
            : await customStrokePlanner!(subject, canvasBounds, ct).ConfigureAwait(false);
        if (strokes == null || strokes.Count == 0)
            throw new InvalidOperationException($"Paint is open, but I didn't recognize \"{subject}\". Try 'draw a house', 'draw an elephant', 'draw a flower', 'draw a car', 'draw a star', or 'draw a tree'.");

        if (needsBrushSwitch)
            TrySelectPaintTool(hwnd, "PencilTool", "Pencil", ct);

        if (!string.IsNullOrWhiteSpace(color))
            TrySelectPaintTool(hwnd, "", color, ct);

        await Task.Run(() =>
        {
            foreach (var stroke in strokes)
            {
                ct.ThrowIfCancellationRequested();
                InputDriver.DragStroke(hwnd, canvasBounds, stroke, ct);
            }
        }, ct).ConfigureAwait(false);

        string drawnLabel = subject == "scenery" ? "natural scenery" : $"a {subject}";
        return $"Drew {drawnLabel} in Paint.";
    }

    internal static IReadOnlyList<Point[]>? ParseNormalizedStrokeJson(string rawJson, Rectangle safeCanvasBounds)
    {
        if (string.IsNullOrWhiteSpace(rawJson) || safeCanvasBounds.Width < 40 || safeCanvasBounds.Height < 40) return null;
        string clean = rawJson.Trim();
        if (clean.StartsWith("```", StringComparison.Ordinal))
            clean = Regex.Replace(clean, @"^`{3}(?:json)?\s*|\s*`{3}$", "", RegexOptions.IgnoreCase).Trim();
        int brace = clean.IndexOf('{');
        int end = clean.LastIndexOf('}');
        if (brace < 0 || end <= brace) return null;
        clean = clean[brace..(end + 1)];

        try
        {
            using var doc = JsonDocument.Parse(clean);
            if (!doc.RootElement.TryGetProperty("strokes", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;
            int w = safeCanvasBounds.Width;
            int h = safeCanvasBounds.Height;
            int side = Math.Min(w, h);
            int originX = safeCanvasBounds.X + (w - side) / 2;
            int originY = safeCanvasBounds.Y + (h - side) / 2;
            var strokes = new List<Point[]>(14);
            foreach (var strokeEl in arr.EnumerateArray())
            {
                if (strokes.Count >= 14 || strokeEl.ValueKind != JsonValueKind.Array) continue;
                var pts = new List<Point>(40);
                foreach (var ptEl in strokeEl.EnumerateArray())
                {
                    if (pts.Count >= 40 || ptEl.ValueKind != JsonValueKind.Array || ptEl.GetArrayLength() < 2) continue;
                    if (!ptEl[0].TryGetDouble(out double nx) || !ptEl[1].TryGetDouble(out double ny)) continue;
                    if (!double.IsFinite(nx) || !double.IsFinite(ny)) continue;
                    nx = Math.Clamp(nx, 0.05, 0.95);
                    ny = Math.Clamp(ny, 0.05, 0.95);
                    pts.Add(new Point(
                        Math.Clamp(originX + (int)Math.Round(nx * side), safeCanvasBounds.Left, safeCanvasBounds.Right - 1),
                        Math.Clamp(originY + (int)Math.Round(ny * side), safeCanvasBounds.Top, safeCanvasBounds.Bottom - 1)));
                }
                if (pts.Count >= 2) strokes.Add([.. pts]);
            }
            return strokes.Count > 0 ? strokes : null;
        }
        catch (JsonException) { return null; }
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
