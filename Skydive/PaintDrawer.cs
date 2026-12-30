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

/// <summary>A single real stroke drawn live in Microsoft Paint with a specific MS Paint tool and swatch color.</summary>
internal sealed record ColoredStroke(string Color, bool UseBrush, Point[] Points);

/// <summary>
/// Draws detailed, multi-color, hatched hand-drawn sketches directly inside Microsoft Paint
/// using real Paint Brush/Pencil tools, cached UIA color swatch clicks, and safe bounded pointer drags.
/// </summary>
internal static class PaintDrawer
{
    private static readonly string[] KnownShapes =
    [
        "house", "star", "circle", "oval", "square", "rectangle", "triangle", "heart", "smiley", "tree", "sun",
        "elephant", "flower", "car", "fish", "cat", "bird", "boat", "rocket", "mountain", "apple", "butterfly", "scenery"
    ];

    private static readonly string[] KnownColors =
    [
        "Dark red", "Blue-gray", "Light gray", "Light yellow", "Light turquoise",
        "Black", "Gray", "Red", "Orange", "Gold", "Yellow", "Green", "Turquoise", "Indigo", "Purple", "Brown"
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

    internal static IReadOnlyList<Point[]> BuildCanvasStrokes(string subject, Rectangle safeCanvasBounds) =>
        BuildColoredStrokes(subject, safeCanvasBounds).Select(s => s.Points).ToArray();

    internal static IReadOnlyList<ColoredStroke> BuildColoredStrokes(
        string subject,
        Rectangle safeCanvasBounds,
        string requestedColor = "")
    {
        string shape = NormalizeShape(subject) ?? throw new InvalidOperationException(
            "Paint is open. Try 'draw natural scenery', 'draw an elephant', 'draw a house', 'draw a car', 'draw a flower', or 'draw a tree'.");

        bool wideScene = shape is "scenery" or "mountain" or "house" or "car" or "boat";
        int w = Math.Max(40, safeCanvasBounds.Width);
        int h = Math.Max(40, safeCanvasBounds.Height);
        double boxW = wideScene ? w : Math.Min(w, h);
        double boxH = wideScene ? h : Math.Min(w, h);
        double ox = safeCanvasBounds.X + (w - boxW) / 2.0;
        double oy = safeCanvasBounds.Y + (h - boxH) / 2.0;

        Point Map(double nx, double ny) => new(
            Math.Clamp((int)Math.Round(ox + nx * boxW), safeCanvasBounds.Left, safeCanvasBounds.Right - 1),
            Math.Clamp((int)Math.Round(oy + ny * boxH), safeCanvasBounds.Top, safeCanvasBounds.Bottom - 1));

        Point[] Poly(params (double X, double Y)[] pts) => pts.Select(p => Map(p.X, p.Y)).ToArray();

        Point[] Bezier(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, int steps = 16)
        {
            var pts = new Point[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps, u = 1.0 - t;
                double x = u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3;
                double y = u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3;
                pts[i] = Map(x, y);
            }
            return pts;
        }

        Point[] Arc(double cx, double cy, double rx, double ry, double startDeg, double endDeg, int steps = 20)
        {
            var pts = new Point[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double a = (startDeg + (endDeg - startDeg) * i / steps) * Math.PI / 180.0;
                pts[i] = Map(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a));
            }
            return pts;
        }

        Point[] Ellipse(double cx, double cy, double rx, double ry, int steps = 28) =>
            Arc(cx, cy, rx, ry, 0, 360, steps);

        var strokes = new List<ColoredStroke>(96);
        string overrideCol = string.IsNullOrWhiteSpace(requestedColor) ? "" : requestedColor;
        void Add(string color, bool brush, params Point[] pts)
        {
            if (pts.Length >= 2) strokes.Add(new ColoredStroke(color, brush, pts));
        }
        void AddMain(string defaultColor, bool brush, params Point[] pts) =>
            Add(overrideCol.Length > 0 ? overrideCol : defaultColor, brush, pts);

        void HatchLine(string color, double x0, double y0, double x1, double y1, int count, double dx, double dy)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count == 1 ? 0.5 : (double)i / (count - 1);
                double sx = x0 + (x1 - x0) * t;
                double sy = y0 + (y1 - y0) * t;
                Add(color, false, Map(sx, sy), Map(sx + dx, sy + dy));
            }
        }

        void DrawSketchCloud(double cx, double cy, double cw, double ch)
        {
            // Connected billowing top arc sequence + gentle closed underside curve
            Add("Blue-gray", false,
                [
                    .. Arc(cx - cw * 0.30, cy + ch * 0.04, cw * 0.16, ch * 0.30, 170, 285, 7),
                    .. Arc(cx - cw * 0.02, cy - ch * 0.08, cw * 0.22, ch * 0.42, 195, 345, 9),
                    .. Arc(cx + cw * 0.28, cy + ch * 0.04, cw * 0.17, ch * 0.29, 245, 370, 7)
                ]);
            Add("Gray", false, Bezier(cx - cw * 0.46, cy + ch * 0.10, cx - cw * 0.16, cy + ch * 0.20, cx + cw * 0.16, cy + ch * 0.20, cx + cw * 0.45, cy + ch * 0.09, 10));
        }

        void DrawSketchPine(double x, double baseY, double height, string foliageCol)
        {
            Add("Brown", true, Map(x, baseY), Map(x, baseY - height * 0.18));
            for (int tier = 0; tier < 3; tier++)
            {
                double topY = baseY - height * (0.48 + tier * 0.20);
                double botY = baseY - height * (0.16 + tier * 0.20);
                double hw = height * (0.17 - tier * 0.04);
                Add(foliageCol, tier == 0, Poly(
                    (x, topY),
                    (x - hw, botY),
                    (x, botY - height * 0.045),
                    (x + hw, botY),
                    (x, topY)));
            }
        }

        void DrawSketchHeroTree(double x, double baseY, double height, bool withRoots = true)
        {
            // Curved tapered trunk sides + roots
            Add("Brown", true, Bezier(x - height * 0.075, baseY, x - height * 0.032, baseY - height * 0.16, x - height * 0.026, baseY - height * 0.34, x - height * 0.018, baseY - height * 0.50, 12));
            Add("Brown", true, Bezier(x + height * 0.085, baseY, x + height * 0.036, baseY - height * 0.16, x + height * 0.028, baseY - height * 0.34, x + height * 0.022, baseY - height * 0.50, 12));
            if (withRoots)
            {
                Add("Brown", false, Bezier(x - height * 0.075, baseY, x - height * 0.12, baseY + height * 0.018, x - height * 0.15, baseY + height * 0.028, x - height * 0.17, baseY + height * 0.032, 6));
                Add("Brown", false, Bezier(x + height * 0.085, baseY, x + height * 0.13, baseY + height * 0.018, x + height * 0.16, baseY + height * 0.028, x + height * 0.18, baseY + height * 0.032, 6));
            }
            // Branching limbs reaching into crown
            Add("Brown", true, Bezier(x - height * 0.010, baseY - height * 0.36, x - height * 0.06, baseY - height * 0.44, x - height * 0.10, baseY - height * 0.49, x - height * 0.13, baseY - height * 0.54, 7));
            Add("Brown", true, Bezier(x + height * 0.012, baseY - height * 0.38, x + height * 0.06, baseY - height * 0.46, x + height * 0.10, baseY - height * 0.51, x + height * 0.14, baseY - height * 0.56, 7));
            // Subtle vertical bark grain lines strictly inside trunk
            Add("Gray", false, Bezier(x - height * 0.012, baseY - height * 0.06, x - height * 0.008, baseY - height * 0.20, x - height * 0.004, baseY - height * 0.32, x - height * 0.004, baseY - height * 0.43, 6));
            Add("Gray", false, Bezier(x + height * 0.024, baseY - height * 0.06, x + height * 0.018, baseY - height * 0.22, x + height * 0.014, baseY - height * 0.34, x + height * 0.012, baseY - height * 0.44, 6));

            // Single continuous scalloped outer foliage crown (no floating detached arcs!)
            double cy = baseY - height * 0.65;
            Point[] crown =
            [
                .. Arc(x - height * 0.11, cy + height * 0.11, height * 0.11, height * 0.085, 85, 225, 8),
                .. Arc(x - height * 0.16, cy - height * 0.01, height * 0.10, height * 0.095, 130, 265, 8),
                .. Arc(x - height * 0.07, cy - height * 0.11, height * 0.11, height * 0.095, 165, 295, 8),
                .. Arc(x + height * 0.05, cy - height * 0.12, height * 0.12, height * 0.100, 195, 345, 9),
                .. Arc(x + height * 0.16, cy - height * 0.01, height * 0.10, height * 0.095, 275, 415, 8),
                .. Arc(x + height * 0.11, cy + height * 0.11, height * 0.11, height * 0.085, 315, 460, 8),
                .. Arc(x + height * 0.00, cy + height * 0.14, height * 0.12, height * 0.065, 15, 165, 7)
            ];
            Add("Green", true, crown);
            // Soft inner scalloped leaf cluster curls inside canopy
            Add("Green", false, Arc(x - height * 0.09, cy - height * 0.01, height * 0.065, height * 0.045, 15, 165, 7));
            Add("Green", false, Arc(x + height * 0.08, cy - height * 0.02, height * 0.065, height * 0.045, 15, 165, 7));
            Add("Green", false, Arc(x - height * 0.01, cy + height * 0.05, height * 0.075, height * 0.045, 15, 165, 7));
            Add("Turquoise", false, Arc(x + height * 0.02, cy - height * 0.07, height * 0.065, height * 0.038, 195, 345, 7));
        }

        switch (shape)
        {
            case "scenery":
            {
                // Layer 1: Clouds & gliding birds
                DrawSketchCloud(0.18, 0.18, 0.18, 0.09);
                DrawSketchCloud(0.76, 0.16, 0.21, 0.10);
                DrawSketchCloud(0.55, 0.25, 0.13, 0.065);
                Add("Black", false, Poly((0.28, 0.24), (0.30, 0.22), (0.32, 0.245), (0.34, 0.22), (0.36, 0.24)));
                Add("Black", false, Poly((0.37, 0.20), (0.388, 0.185), (0.402, 0.205), (0.418, 0.185), (0.434, 0.20)));
                Add("Black", false, Poly((0.63, 0.22), (0.648, 0.205), (0.662, 0.225), (0.678, 0.205), (0.695, 0.22)));

                // Layer 2: Rising sun between peaks + alternating sunbeams
                Add("Orange", true, Arc(0.49, 0.45, 0.055, 0.088, 180, 360, 18));
                Add("Yellow", false, Arc(0.49, 0.45, 0.064, 0.100, 185, 355, 16));
                for (int i = 0; i < 7; i++)
                {
                    double a = (198 + i * 24) * Math.PI / 180.0;
                    double r0 = 0.075, r1 = i % 2 == 0 ? 0.125 : 0.102;
                    Add("Gold", false, Map(0.49 + r0 * Math.Cos(a), 0.45 + r0 * 1.45 * Math.Sin(a)),
                        Map(0.49 + r1 * Math.Cos(a), 0.45 + r1 * 1.45 * Math.Sin(a)));
                }

                // Layer 3: Distant ridge + twin sharp alpine peaks meeting cleanly at valley notch (no X overlap!)
                Add("Blue-gray", false, Poly((0.02, 0.56), (0.14, 0.43), (0.28, 0.50), (0.42, 0.37), (0.56, 0.48), (0.71, 0.39), (0.86, 0.48), (0.98, 0.42)));
                // Left peak
                Add("Brown", true, Poly((0.02, 0.59), (0.15, 0.39), (0.26, 0.22), (0.37, 0.37), (0.48, 0.56)));
                Add("Black", false, Poly((0.26, 0.22), (0.24, 0.36), (0.29, 0.44), (0.27, 0.57)));
                Add("Gray", false, Poly((0.18, 0.34), (0.22, 0.37), (0.25, 0.33), (0.29, 0.38), (0.34, 0.33)));
                HatchLine("Gray", 0.30, 0.30, 0.45, 0.53, 8, -0.022, 0.036);
                // Right peak (starts right at the valley saddle)
                Add("Brown", true, Poly((0.46, 0.57), (0.58, 0.36), (0.70, 0.19), (0.83, 0.38), (0.98, 0.59)));
                Add("Black", false, Poly((0.70, 0.19), (0.67, 0.34), (0.73, 0.43), (0.70, 0.58)));
                Add("Gray", false, Poly((0.61, 0.31), (0.65, 0.35), (0.69, 0.30), (0.73, 0.35), (0.78, 0.31)));
                HatchLine("Gray", 0.74, 0.27, 0.92, 0.54, 9, -0.022, 0.038);

                // Layer 4: Rolling hills + ridge pines resting right on the hill line
                Add("Green", true, Bezier(0.02, 0.61, 0.20, 0.55, 0.34, 0.60, 0.46, 0.59, 14));
                Add("Green", true, Bezier(0.52, 0.59, 0.68, 0.56, 0.82, 0.55, 0.98, 0.60, 14));
                foreach (double px in new[] { 0.07, 0.13, 0.19, 0.25, 0.33, 0.61, 0.67, 0.89, 0.94 })
                    DrawSketchPine(px, 0.575, 0.105, "Green");

                // Layer 5: Winding reflective river + ripples + riverbank stones
                Add("Turquoise", true, Bezier(0.46, 0.59, 0.42, 0.67, 0.30, 0.76, 0.20, 0.94, 18));
                Add("Turquoise", true, Bezier(0.52, 0.59, 0.57, 0.69, 0.49, 0.79, 0.58, 0.94, 18));
                // Inner water current curves & ripples
                Add("Indigo", false, Bezier(0.48, 0.62, 0.44, 0.71, 0.35, 0.80, 0.30, 0.92, 12));
                Add("Indigo", false, Bezier(0.51, 0.64, 0.52, 0.74, 0.46, 0.83, 0.49, 0.92, 12));
                for (int i = 0; i < 10; i++)
                {
                    double t = i / 9.0;
                    double ry = 0.62 + t * 0.30;
                    double cx = 0.49 - t * 0.10 + Math.Sin(t * 7) * 0.02;
                    double rw = 0.018 + t * 0.050;
                    Add(i < 4 ? "Gold" : "Light turquoise", false, Map(cx - rw, ry), Map(cx + rw, ry));
                }
                // Riverbank stones with shadow hatching
                foreach (var (rx, ry, rw, rh) in new[] { (0.25, 0.86, 0.042, 0.026), (0.30, 0.90, 0.026, 0.017), (0.57, 0.85, 0.048, 0.028), (0.63, 0.89, 0.028, 0.018) })
                {
                    Add("Gray", true, Ellipse(rx, ry, rw, rh, 14));
                    HatchLine("Black", rx - rw * 0.6, ry + rh * 0.1, rx + rw * 0.5, ry + rh * 0.25, 4, 0.004, rh * 0.55);
                }

                // Layer 6: Hero foreground leafy tree, left pine, meadow tufts & wildflowers
                DrawSketchHeroTree(0.80, 0.82, 0.48);
                DrawSketchPine(0.11, 0.83, 0.30, "Green");
                // Foreground grass tufts & wildflowers
                foreach (var (gx, gy) in new[] { (0.06, 0.76), (0.16, 0.74), (0.23, 0.70), (0.19, 0.88), (0.66, 0.74), (0.72, 0.87), (0.87, 0.88), (0.93, 0.78) })
                {
                    Add("Green", false, Map(gx - 0.008, gy - 0.028), Map(gx, gy), Map(gx + 0.006, gy - 0.036));
                    Add("Green", false, Map(gx, gy), Map(gx + 0.014, gy - 0.024));
                }
                foreach (var (fx, fy, fc) in new[] { (0.16, 0.72, "Red"), (0.22, 0.84, "Yellow"), (0.68, 0.79, "Red"), (0.74, 0.84, "Yellow"), (0.90, 0.83, "Red") })
                {
                    Add("Green", false, Map(fx, fy + 0.03), Map(fx, fy));
                    Add(fc, false, Ellipse(fx, fy - 0.005, 0.008, 0.012, 8));
                }
                break;
            }

            case "elephant":
            {
                // Ground horizon segments stopping cleanly outside the legs + cast shadow hatching
                Add("Green", false, Bezier(0.05, 0.83, 0.16, 0.81, 0.26, 0.81, 0.34, 0.82, 8));
                Add("Green", false, Bezier(0.77, 0.82, 0.84, 0.82, 0.90, 0.83, 0.95, 0.84, 8));
                HatchLine("Gray", 0.28, 0.88, 0.74, 0.88, 12, -0.022, 0.022);
                foreach (double gx in new[] { 0.14, 0.22, 0.80, 0.88 })
                    Add("Green", false, Map(gx - 0.01, 0.81), Map(gx, 0.85), Map(gx + 0.012, 0.80));

                // Smooth arched back, rump & chest silhouette
                AddMain("Gray", true, Bezier(0.32, 0.41, 0.45, 0.29, 0.68, 0.30, 0.79, 0.41, 16));
                AddMain("Gray", true, Bezier(0.79, 0.41, 0.84, 0.48, 0.84, 0.60, 0.79, 0.64, 12));
                AddMain("Gray", true, Bezier(0.50, 0.64, 0.56, 0.66, 0.61, 0.65, 0.66, 0.63, 8));

                // Far legs with diagonal shadow hatch (no horizontal ladder lines!)
                Add("Black", true, Bezier(0.36, 0.56, 0.35, 0.68, 0.35, 0.78, 0.35, 0.85, 8));
                Add("Black", true, Poly((0.35, 0.85), (0.40, 0.85)));
                HatchLine("Black", 0.36, 0.60, 0.36, 0.81, 6, 0.032, 0.028);
                Add("Black", true, Bezier(0.62, 0.56, 0.61, 0.68, 0.61, 0.78, 0.61, 0.85, 8));
                Add("Black", true, Poly((0.61, 0.85), (0.66, 0.85)));
                HatchLine("Black", 0.62, 0.60, 0.62, 0.81, 6, 0.032, 0.028);
                // Near front leg + knee wrinkles + toenails
                AddMain("Gray", true, Bezier(0.41, 0.54, 0.40, 0.66, 0.39, 0.77, 0.40, 0.86, 10));
                AddMain("Gray", true, Bezier(0.51, 0.56, 0.50, 0.67, 0.50, 0.78, 0.50, 0.86, 10));
                AddMain("Gray", true, Poly((0.40, 0.86), (0.50, 0.86)));
                Add("Black", false, Arc(0.45, 0.70, 0.036, 0.015, 18, 165, 8));
                Add("Light yellow", false, Arc(0.425, 0.852, 0.011, 0.009, 180, 360, 6));
                Add("Light yellow", false, Arc(0.455, 0.854, 0.011, 0.009, 180, 360, 6));
                Add("Light yellow", false, Arc(0.482, 0.852, 0.010, 0.009, 180, 360, 6));
                // Near rear leg + knee wrinkles + toenails
                AddMain("Gray", true, Bezier(0.67, 0.54, 0.66, 0.66, 0.66, 0.78, 0.67, 0.86, 10));
                AddMain("Gray", true, Bezier(0.77, 0.53, 0.77, 0.66, 0.76, 0.78, 0.76, 0.86, 10));
                AddMain("Gray", true, Poly((0.67, 0.86), (0.76, 0.86)));
                Add("Black", false, Arc(0.715, 0.71, 0.036, 0.015, 18, 165, 8));
                Add("Light yellow", false, Arc(0.692, 0.852, 0.011, 0.009, 180, 360, 6));
                Add("Light yellow", false, Arc(0.722, 0.854, 0.011, 0.009, 180, 360, 6));
                Add("Light yellow", false, Arc(0.748, 0.852, 0.010, 0.009, 180, 360, 6));

                // Body shadow cross-hatching along lower flank
                HatchLine("Black", 0.44, 0.59, 0.67, 0.58, 9, -0.012, 0.048);

                // Tufted swinging tail
                AddMain("Gray", true, Bezier(0.81, 0.46, 0.88, 0.52, 0.89, 0.64, 0.85, 0.72, 10));
                Add("Black", false, Poly((0.85, 0.72), (0.83, 0.77)));
                Add("Black", false, Poly((0.85, 0.72), (0.86, 0.78)));

                // Domed head & brow ridge
                AddMain("Gray", true, Bezier(0.18, 0.42, 0.16, 0.25, 0.34, 0.21, 0.42, 0.30, 14));
                Add("Black", false, Arc(0.25, 0.35, 0.035, 0.016, 195, 340, 8));
                // Almond eye with pupil dot
                Add("Black", false, Ellipse(0.255, 0.375, 0.016, 0.012, 12));
                Add("Black", true, Ellipse(0.252, 0.375, 0.007, 0.007, 8));

                // Large scalloped ear with inner radiating folds
                AddMain("Gray", true, Bezier(0.32, 0.28, 0.49, 0.18, 0.55, 0.42, 0.44, 0.56, 16));
                AddMain("Gray", true, Bezier(0.44, 0.56, 0.36, 0.59, 0.31, 0.48, 0.32, 0.35, 10));
                Add("Black", false, Bezier(0.37, 0.33, 0.44, 0.31, 0.47, 0.41, 0.42, 0.49, 8));
                HatchLine("Black", 0.38, 0.38, 0.41, 0.48, 4, 0.035, -0.008);

                // Sweeping S-curved trunk with 8 transverse skin wrinkle arcs
                AddMain("Gray", true, Bezier(0.19, 0.39, 0.08, 0.46, 0.07, 0.69, 0.19, 0.77, 16));
                AddMain("Gray", true, Bezier(0.19, 0.77, 0.24, 0.79, 0.25, 0.72, 0.20, 0.70, 8));
                AddMain("Gray", true, Bezier(0.20, 0.70, 0.16, 0.62, 0.20, 0.52, 0.28, 0.47, 12));
                for (int i = 0; i < 8; i++)
                {
                    double ty = 0.44 + i * 0.032;
                    Add("Black", false, Arc(0.155 + (i > 4 ? 0.01 : 0), ty, 0.034 - i * 0.001, 0.011, 20, 160, 7));
                }

                // Graceful double-outlined curved ivory tusk
                Add("Gold", true, Bezier(0.23, 0.49, 0.14, 0.54, 0.09, 0.57, 0.05, 0.50, 10));
                Add("Gold", false, Bezier(0.05, 0.50, 0.10, 0.60, 0.17, 0.60, 0.26, 0.51, 10));
                break;
            }

            case "house":
            {
                // Sky sun + clouds + background hill
                Add("Orange", true, Ellipse(0.15, 0.17, 0.05, 0.078, 18));
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    Add("Gold", false, Map(0.15 + 0.068 * Math.Cos(a), 0.17 + 0.105 * Math.Sin(a)),
                        Map(0.15 + 0.098 * Math.Cos(a), 0.17 + 0.152 * Math.Sin(a)));
                }
                // Background hill segments ending cleanly at the house walls
                DrawSketchCloud(0.76, 0.17, 0.18, 0.085);
                Add("Green", false, Bezier(0.02, 0.66, 0.10, 0.63, 0.18, 0.62, 0.24, 0.62, 8));
                Add("Green", false, Bezier(0.78, 0.62, 0.86, 0.62, 0.92, 0.64, 0.98, 0.65, 8));

                // Chimney resting cleanly on the roof slope with brick rows & smoke
                Add("Dark red", true, Poly((0.55, 0.215), (0.55, 0.145), (0.62, 0.145), (0.62, 0.210)));
                Add("Dark red", true, Poly((0.54, 0.145), (0.63, 0.145), (0.63, 0.168), (0.54, 0.168), (0.54, 0.145)));
                HatchLine("Black", 0.55, 0.175, 0.55, 0.205, 3, 0.07, 0);
                Add("Gray", false, Bezier(0.585, 0.135, 0.54, 0.085, 0.64, 0.075, 0.62, 0.025, 12));
                Add("Gray", false, Bezier(0.605, 0.125, 0.67, 0.095, 0.68, 0.055, 0.74, 0.035, 10));

                // Shingled pitched roof (front slope + side slope)
                AddMain("Dark red", true, Poly((0.20, 0.49), (0.43, 0.22), (0.66, 0.49), (0.20, 0.49)));
                AddMain("Dark red", true, Poly((0.43, 0.22), (0.68, 0.20), (0.81, 0.46), (0.66, 0.49)));
                for (int row = 1; row <= 4; row++)
                {
                    double t = row / 5.0;
                    double lx = 0.43 - 0.23 * t, rx = 0.43 + 0.23 * t, y = 0.22 + 0.27 * t;
                    Add("Black", false, Map(lx, y), Map(rx, y));
                }

                // 3/4 perspective walls with side wall shadow hatching
                Add("Brown", true, Poly((0.24, 0.49), (0.24, 0.84), (0.63, 0.84), (0.63, 0.49)));
                Add("Brown", true, Poly((0.63, 0.84), (0.78, 0.79), (0.78, 0.46), (0.63, 0.49)));
                HatchLine("Gray", 0.65, 0.51, 0.76, 0.48, 7, 0, 0.29);

                // Paneled wooden door, knob, awning & curved stone path
                Add("Brown", true, Poly((0.40, 0.84), (0.40, 0.61), (0.49, 0.61), (0.49, 0.84)));
                Add("Black", false, Poly((0.412, 0.63), (0.478, 0.63), (0.478, 0.71), (0.412, 0.71), (0.412, 0.63)));
                Add("Black", false, Poly((0.412, 0.73), (0.478, 0.73), (0.478, 0.82), (0.412, 0.82), (0.412, 0.73)));
                Add("Gold", true, Ellipse(0.475, 0.725, 0.008, 0.011, 8));
                Add("Gray", false, Bezier(0.40, 0.84, 0.36, 0.89, 0.31, 0.92, 0.26, 0.95, 10));
                Add("Gray", false, Bezier(0.49, 0.84, 0.54, 0.89, 0.57, 0.92, 0.62, 0.95, 10));
                HatchLine("Gray", 0.39, 0.86, 0.31, 0.93, 4, 0.16, 0);

                // Multi-pane windows with glass glare lines
                foreach (var (wx, wy, ww, wh) in new[] { (0.28, 0.57, 0.09, 0.12), (0.52, 0.57, 0.08, 0.11), (0.67, 0.55, 0.07, 0.11) })
                {
                    Add("Indigo", true, Poly((wx, wy), (wx + ww, wy), (wx + ww, wy + wh), (wx, wy + wh), (wx, wy)));
                    Add("Black", false, Map(wx + ww / 2, wy), Map(wx + ww / 2, wy + wh));
                    Add("Black", false, Map(wx, wy + wh / 2), Map(wx + ww, wy + wh / 2));
                    Add("Light turquoise", false, Map(wx + ww * 0.14, wy + wh * 0.40), Map(wx + ww * 0.40, wy + wh * 0.12));
                }

                // Garden tree, bushes & picket fence
                DrawSketchHeroTree(0.13, 0.80, 0.38);
                for (int i = 0; i < 6; i++)
                {
                    double fx = 0.80 + i * 0.028;
                    Add("Gray", false, Poly((fx, 0.82), (fx, 0.72), (fx + 0.01, 0.70), (fx + 0.02, 0.72), (fx + 0.02, 0.82)));
                }
                Add("Gray", false, Map(0.79, 0.75), Map(0.96, 0.75));
                Add("Green", true, Arc(0.28, 0.83, 0.04, 0.04, 180, 360, 8));
                Add("Green", true, Arc(0.32, 0.83, 0.045, 0.05, 190, 355, 8));
                Add("Green", true, Arc(0.55, 0.83, 0.045, 0.05, 180, 360, 8));
                Add("Green", true, Arc(0.60, 0.83, 0.04, 0.04, 190, 355, 8));
                break;
            }

            case "car":
            {
                // Sunset horizon + distant hills stopping cleanly outside car body
                Add("Orange", true, Arc(0.80, 0.48, 0.070, 0.105, 180, 325, 14));
                Add("Blue-gray", false, Poly((0.02, 0.56), (0.14, 0.45), (0.28, 0.50)));
                Add("Blue-gray", false, Poly((0.72, 0.47), (0.84, 0.43), (0.98, 0.56)));
                Add("Gray", false, Map(0.02, 0.78), Map(0.98, 0.78));
                for (double rx = 0.06; rx < 0.94; rx += 0.14)
                    Add("Gold", false, Map(rx, 0.86), Map(rx + 0.07, 0.86));

                // Sleek coupe body contour
                AddMain("Red", true, Bezier(0.12, 0.69, 0.11, 0.55, 0.16, 0.49, 0.29, 0.48, 12));
                AddMain("Red", true, Bezier(0.29, 0.48, 0.36, 0.26, 0.62, 0.25, 0.71, 0.47, 16));
                AddMain("Red", true, Bezier(0.71, 0.47, 0.84, 0.48, 0.90, 0.54, 0.89, 0.69, 12));
                AddMain("Red", true, Map(0.12, 0.69), Map(0.21, 0.69));
                AddMain("Red", true, Map(0.37, 0.69), Map(0.64, 0.69));
                AddMain("Red", true, Map(0.80, 0.69), Map(0.89, 0.69));
                // Character shoulder crease
                AddMain("Dark red", false, Bezier(0.17, 0.56, 0.38, 0.53, 0.66, 0.53, 0.86, 0.56, 12));

                // Greenhouse windows tucked snugly INSIDE the curved roofline + B-pillar + glare lines
                Add("Indigo", true, Poly((0.34, 0.48), (0.41, 0.365), (0.58, 0.36), (0.66, 0.48), (0.34, 0.48)));
                Add("Black", false, Map(0.50, 0.362), Map(0.49, 0.48));
                Add("Light turquoise", false, Map(0.39, 0.46), Map(0.44, 0.385));
                Add("Light turquoise", false, Map(0.42, 0.46), Map(0.465, 0.395));

                // Door seam, handle, mirror, headlight & taillight (stopping cleanly above wheel well!)
                Add("Black", false, Map(0.49, 0.48), Map(0.49, 0.67));
                Add("Black", false, Map(0.34, 0.48), Map(0.34, 0.56));
                Add("Gray", false, Poly((0.52, 0.52), (0.56, 0.52)));
                Add("Black", true, Ellipse(0.32, 0.475, 0.015, 0.015, 8));
                Add("Yellow", true, Ellipse(0.15, 0.55, 0.028, 0.024, 10));
                Add("Dark red", true, Ellipse(0.86, 0.545, 0.026, 0.024, 10));

                // Wheel arches + detailed multi-spoke alloy wheels
                foreach (double wx in new[] { 0.29, 0.72 })
                {
                    Add("Black", true, Arc(wx, 0.68, 0.095, 0.145, 180, 360, 14));
                    Add("Black", true, Ellipse(wx, 0.68, 0.080, 0.125, 22));
                    Add("Gray", true, Ellipse(wx, 0.68, 0.050, 0.078, 16));
                    for (int sp = 0; sp < 6; sp++)
                    {
                        double a = sp * Math.PI / 3;
                        Add("Gray", false, Map(wx, 0.68), Map(wx + 0.048 * Math.Cos(a), 0.68 + 0.075 * Math.Sin(a)));
                    }
                    Add("Black", false, Ellipse(wx, 0.68, 0.014, 0.022, 8));
                }
                break;
            }

            case "flower":
            {
                // Curved stem + veined serrated leaves
                Add("Green", true, Bezier(0.50, 0.48, 0.47, 0.68, 0.53, 0.80, 0.50, 0.94, 14));
                Add("Green", true, Bezier(0.49, 0.72, 0.36, 0.61, 0.25, 0.62, 0.21, 0.66, 10));
                Add("Green", true, Bezier(0.21, 0.66, 0.30, 0.74, 0.42, 0.75, 0.49, 0.72, 10));
                Add("Green", false, Map(0.49, 0.72), Map(0.24, 0.66));
                Add("Green", true, Bezier(0.51, 0.77, 0.64, 0.67, 0.75, 0.68, 0.79, 0.72, 10));
                Add("Green", true, Bezier(0.79, 0.72, 0.70, 0.80, 0.58, 0.80, 0.51, 0.77, 10));
                Add("Green", false, Map(0.51, 0.77), Map(0.76, 0.72));

                // 8 sculpted radiating Bézier petals starting cleanly from center disc edge
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    double nx = -Math.Sin(a), ny = Math.Cos(a);
                    double b0x = 0.50 + 0.095 * Math.Cos(a), b0y = 0.36 + 0.095 * Math.Sin(a);
                    double tipX = 0.50 + 0.285 * Math.Cos(a), tipY = 0.36 + 0.285 * Math.Sin(a);
                    double m1x = 0.50 + 0.20 * Math.Cos(a) + 0.072 * nx, m1y = 0.36 + 0.20 * Math.Sin(a) + 0.072 * ny;
                    double m2x = 0.50 + 0.20 * Math.Cos(a) - 0.072 * nx, m2y = 0.36 + 0.20 * Math.Sin(a) - 0.072 * ny;
                    AddMain("Red", true, [
                        .. Bezier(b0x + 0.025 * nx, b0y + 0.025 * ny, m1x, m1y, tipX + 0.045 * nx, tipY + 0.045 * ny, tipX, tipY, 8),
                        .. Bezier(tipX, tipY, tipX - 0.045 * nx, tipY - 0.045 * ny, m2x, m2y, b0x - 0.025 * nx, b0y - 0.025 * ny, 8)
                    ]);
                    Add("Orange", false, Map(0.50 + 0.115 * Math.Cos(a), 0.36 + 0.115 * Math.Sin(a)),
                        Map(0.50 + 0.235 * Math.Cos(a), 0.36 + 0.235 * Math.Sin(a)));
                }
                // Shaded center disc + spiral stippled seeds
                Add("Gold", true, Ellipse(0.50, 0.36, 0.095, 0.095, 22));
                for (int i = 0; i < 14; i++)
                {
                    double a = i * 2.39996, d = Math.Sqrt(i / 14.0) * 0.072;
                    Add("Brown", false, Ellipse(0.50 + Math.Cos(a) * d, 0.36 + Math.Sin(a) * d, 0.008, 0.008, 6));
                }
                break;
            }

            case "tree":
                Add("Green", false, Bezier(0.05, 0.86, 0.30, 0.82, 0.70, 0.82, 0.95, 0.86, 12));
                DrawSketchHeroTree(0.50, 0.86, 0.76);
                HatchLine("Gray", 0.25, 0.88, 0.76, 0.88, 12, -0.02, 0.025);
                break;

            case "butterfly":
            {
                Add("Black", true, Ellipse(0.50, 0.52, 0.036, 0.24, 16));
                Add("Black", false, Bezier(0.49, 0.29, 0.45, 0.18, 0.38, 0.13, 0.34, 0.12, 8));
                Add("Black", false, Bezier(0.51, 0.29, 0.55, 0.18, 0.62, 0.13, 0.66, 0.12, 8));
                for (int side = -1; side <= 1; side += 2)
                {
                    double bx = 0.50 + side * 0.032;
                    AddMain("Orange", true, [
                        .. Bezier(bx, 0.44, 0.50 + side * 0.18, 0.14, 0.50 + side * 0.42, 0.20, 0.50 + side * 0.36, 0.47, 14),
                        .. Bezier(0.50 + side * 0.36, 0.47, 0.50 + side * 0.24, 0.54, 0.50 + side * 0.11, 0.52, bx, 0.49, 10)
                    ]);
                    AddMain("Orange", true, [
                        .. Bezier(bx, 0.52, 0.50 + side * 0.26, 0.50, 0.50 + side * 0.32, 0.82, 0.50 + side * 0.09, 0.80, 13),
                        .. Bezier(0.50 + side * 0.09, 0.80, 0.50 + side * 0.04, 0.72, bx, 0.62, bx, 0.52, 8)
                    ]);
                    // Wing vein ribs
                    Add("Black", false, Map(bx, 0.46), Map(0.50 + side * 0.30, 0.30));
                    Add("Black", false, Map(bx, 0.47), Map(0.50 + side * 0.33, 0.41));
                    Add("Black", false, Map(bx, 0.56), Map(0.50 + side * 0.22, 0.70));
                    Add("Yellow", false, Ellipse(0.50 + side * 0.25, 0.35, 0.026, 0.026, 8));
                    Add("Yellow", false, Ellipse(0.50 + side * 0.17, 0.67, 0.022, 0.022, 8));
                }
                break;
            }

            case "mountain":
                DrawSketchCloud(0.22, 0.18, 0.18, 0.08);
                DrawSketchCloud(0.78, 0.20, 0.16, 0.075);
                Add("Orange", true, Arc(0.50, 0.40, 0.055, 0.085, 180, 360, 14));
                Add("Brown", true, Poly((0.02, 0.58), (0.25, 0.22), (0.48, 0.58)));
                Add("Brown", true, Poly((0.28, 0.58), (0.56, 0.15), (0.85, 0.58)));
                Add("Gray", false, Poly((0.46, 0.31), (0.52, 0.35), (0.56, 0.30), (0.61, 0.35), (0.67, 0.31)));
                HatchLine("Black", 0.57, 0.22, 0.80, 0.54, 13, -0.032, 0.045);
                Add("Turquoise", true, Map(0.02, 0.59), Map(0.98, 0.59));
                HatchLine("Indigo", 0.14, 0.65, 0.86, 0.90, 11, 0.09, 0);
                break;

            case "cat":
                AddMain("Orange", true, Bezier(0.22, 0.50, 0.22, 0.22, 0.78, 0.22, 0.78, 0.50, 18));
                AddMain("Orange", true, Bezier(0.78, 0.50, 0.78, 0.82, 0.22, 0.82, 0.22, 0.50, 18));
                AddMain("Orange", true, Poly((0.28, 0.34), (0.24, 0.12), (0.42, 0.24)));
                AddMain("Orange", true, Poly((0.72, 0.34), (0.76, 0.12), (0.58, 0.24)));
                Add("Red", false, Poly((0.30, 0.31), (0.27, 0.18), (0.39, 0.25)));
                Add("Red", false, Poly((0.70, 0.31), (0.73, 0.18), (0.61, 0.25)));
                HatchLine("Brown", 0.45, 0.27, 0.55, 0.27, 3, 0, 0.065);
                Add("Green", true, Ellipse(0.39, 0.46, 0.055, 0.048, 12));
                Add("Green", true, Ellipse(0.61, 0.46, 0.055, 0.048, 12));
                Add("Black", true, Ellipse(0.39, 0.46, 0.018, 0.036, 8));
                Add("Black", true, Ellipse(0.61, 0.46, 0.018, 0.036, 8));
                Add("Red", true, Poly((0.46, 0.56), (0.54, 0.56), (0.50, 0.61), (0.46, 0.56)));
                Add("Black", false, Arc(0.45, 0.62, 0.05, 0.04, 15, 165, 8));
                Add("Black", false, Arc(0.55, 0.62, 0.05, 0.04, 15, 165, 8));
                for (int i = -1; i <= 1; i++)
                {
                    Add("Black", false, Map(0.36, 0.58 + i * 0.025), Map(0.14, 0.55 + i * 0.06));
                    Add("Black", false, Map(0.64, 0.58 + i * 0.025), Map(0.86, 0.55 + i * 0.06));
                }
                break;

            case "fish":
                AddMain("Orange", true, Bezier(0.16, 0.50, 0.30, 0.22, 0.62, 0.24, 0.74, 0.50, 14));
                AddMain("Orange", true, Bezier(0.16, 0.50, 0.30, 0.78, 0.62, 0.76, 0.74, 0.50, 14));
                AddMain("Orange", true, Poly((0.72, 0.50), (0.90, 0.30), (0.85, 0.50), (0.90, 0.70), (0.72, 0.50)));
                Add("Gold", true, Poly((0.38, 0.32), (0.50, 0.16), (0.60, 0.34)));
                HatchLine("Turquoise", 0.36, 0.34, 0.36, 0.66, 3, 0.18, 0);
                Add("Black", true, Ellipse(0.28, 0.45, 0.032, 0.032, 10));
                Add("Turquoise", false, Ellipse(0.10, 0.32, 0.028, 0.028, 10));
                Add("Turquoise", false, Ellipse(0.08, 0.22, 0.018, 0.018, 8));
                break;

            case "bird":
                Add("Brown", true, Bezier(0.08, 0.72, 0.36, 0.66, 0.66, 0.72, 0.92, 0.62, 14));
                AddMain("Indigo", true, Ellipse(0.50, 0.50, 0.19, 0.13, 18));
                AddMain("Indigo", true, Ellipse(0.32, 0.34, 0.10, 0.10, 14));
                Add("Turquoise", true, Arc(0.54, 0.48, 0.14, 0.09, 10, 175, 10));
                HatchLine("Black", 0.46, 0.48, 0.62, 0.48, 5, 0.03, 0.05);
                AddMain("Indigo", true, Poly((0.67, 0.52), (0.88, 0.62), (0.83, 0.48)));
                Add("Gold", true, Poly((0.23, 0.33), (0.12, 0.37), (0.24, 0.40)));
                Add("Black", true, Ellipse(0.29, 0.32, 0.018, 0.018, 8));
                break;

            case "boat":
                Add("Orange", true, Arc(0.24, 0.46, 0.06, 0.09, 180, 360, 14));
                Add("Turquoise", true, Map(0.04, 0.70), Map(0.96, 0.70));
                HatchLine("Indigo", 0.10, 0.76, 0.90, 0.90, 10, 0.08, 0);
                AddMain("Brown", true, Poly((0.26, 0.68), (0.78, 0.68), (0.70, 0.80), (0.34, 0.80), (0.26, 0.68)));
                HatchLine("Black", 0.32, 0.72, 0.72, 0.72, 2, 0, 0.04);
                Add("Brown", true, Map(0.52, 0.68), Map(0.52, 0.20));
                Add("Gold", true, Poly((0.52, 0.22), (0.30, 0.62), (0.52, 0.62)));
                Add("Orange", true, Poly((0.54, 0.27), (0.74, 0.62), (0.54, 0.62)));
                break;

            case "rocket":
                Add("Gray", true, Bezier(0.50, 0.12, 0.34, 0.32, 0.35, 0.56, 0.39, 0.72, 16));
                Add("Gray", true, Bezier(0.50, 0.12, 0.66, 0.32, 0.65, 0.56, 0.61, 0.72, 16));
                Add("Gray", true, Map(0.39, 0.72), Map(0.61, 0.72));
                AddMain("Red", true, Poly((0.39, 0.56), (0.26, 0.76), (0.41, 0.70)));
                AddMain("Red", true, Poly((0.61, 0.56), (0.74, 0.76), (0.59, 0.70)));
                Add("Turquoise", true, Ellipse(0.50, 0.42, 0.068, 0.068, 16));
                Add("Orange", true, Poly((0.43, 0.73), (0.50, 0.92), (0.57, 0.73)));
                Add("Yellow", false, Poly((0.46, 0.74), (0.50, 0.85), (0.54, 0.74)));
                break;

            case "apple":
                AddMain("Red", true, Bezier(0.50, 0.28, 0.32, 0.16, 0.14, 0.40, 0.22, 0.68, 16));
                AddMain("Red", true, Bezier(0.22, 0.68, 0.28, 0.90, 0.44, 0.90, 0.50, 0.84, 10));
                AddMain("Red", true, Bezier(0.50, 0.84, 0.56, 0.90, 0.72, 0.90, 0.78, 0.68, 10));
                AddMain("Red", true, Bezier(0.78, 0.68, 0.86, 0.40, 0.68, 0.16, 0.50, 0.28, 16));
                HatchLine("Dark red", 0.62, 0.38, 0.72, 0.68, 7, 0.035, 0.04);
                Add("Gold", false, Arc(0.36, 0.46, 0.06, 0.10, 145, 255, 8));
                Add("Brown", true, Bezier(0.50, 0.30, 0.51, 0.20, 0.53, 0.14, 0.56, 0.12, 8));
                Add("Green", true, Bezier(0.53, 0.20, 0.64, 0.10, 0.74, 0.14, 0.74, 0.18, 8));
                Add("Green", true, Bezier(0.74, 0.18, 0.66, 0.26, 0.57, 0.24, 0.53, 0.20, 8));
                break;

            case "sun":
                Add("Orange", true, Ellipse(0.50, 0.50, 0.18, 0.18, 28));
                Add("Yellow", false, Ellipse(0.50, 0.50, 0.205, 0.205, 24));
                for (int i = 0; i < 12; i++)
                {
                    double a = i * Math.PI / 6;
                    double r1 = i % 2 == 0 ? 0.39 : 0.32;
                    Add(i % 2 == 0 ? "Orange" : "Gold", i % 2 == 0,
                        Map(0.50 + 0.24 * Math.Cos(a), 0.50 + 0.24 * Math.Sin(a)),
                        Map(0.50 + r1 * Math.Cos(a), 0.50 + r1 * Math.Sin(a)));
                }
                break;

            case "star":
                AddMain("Gold", true, BuildStar(Map));
                HatchLine("Orange", 0.44, 0.42, 0.58, 0.58, 5, -0.04, 0.04);
                break;

            case "heart":
                AddMain("Red", true, BuildHeart(Map));
                HatchLine("Dark red", 0.56, 0.34, 0.68, 0.58, 6, 0.03, 0.04);
                Add("Yellow", false, Arc(0.35, 0.38, 0.055, 0.075, 165, 275, 8));
                break;

            case "smiley":
                AddMain("Gold", true, Ellipse(0.50, 0.50, 0.33, 0.33, 30));
                Add("Black", true, Ellipse(0.38, 0.41, 0.038, 0.048, 12));
                Add("Black", true, Ellipse(0.62, 0.41, 0.038, 0.048, 12));
                Add("Black", true, Arc(0.50, 0.48, 0.19, 0.17, 24, 156, 16));
                break;

            case "circle":
                AddMain("Indigo", true, Ellipse(0.50, 0.50, 0.31, 0.31, 32));
                HatchLine("Blue-gray", 0.56, 0.36, 0.72, 0.66, 7, -0.04, 0.04);
                break;

            case "square":
                AddMain("Indigo", true, Poly((0.22, 0.22), (0.78, 0.22), (0.78, 0.78), (0.22, 0.78), (0.22, 0.22)));
                HatchLine("Blue-gray", 0.58, 0.26, 0.74, 0.74, 6, -0.06, 0.03);
                break;

            case "rectangle":
                AddMain("Indigo", true, Poly((0.14, 0.28), (0.86, 0.28), (0.86, 0.72), (0.14, 0.72), (0.14, 0.28)));
                HatchLine("Blue-gray", 0.66, 0.32, 0.82, 0.68, 6, -0.06, 0.03);
                break;

            case "triangle":
                AddMain("Indigo", true, Poly((0.50, 0.16), (0.84, 0.82), (0.16, 0.82), (0.50, 0.16)));
                HatchLine("Blue-gray", 0.52, 0.30, 0.76, 0.78, 7, -0.05, 0.03);
                break;

            default:
                AddMain("Black", true, Poly((0.25, 0.25), (0.75, 0.25), (0.75, 0.75), (0.25, 0.75), (0.25, 0.25)));
                break;
        }

        // Keep strokes ordered by (UseBrush, Color) batches where independent, minimizing MS Paint tool switches.
        return strokes;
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
            throw new InvalidOperationException("Paint is open. Try 'draw natural scenery', 'draw an elephant', 'draw a house', 'draw a car', 'draw a flower', or 'draw a tree'.");

        nint hwnd = AppCatalog.FindMatchingWindows("Paint").FirstOrDefault(w => resumedWindow == 0 || w.Handle == resumedWindow)?.Handle ?? 0;
        if (hwnd == 0)
            throw new WindowNotFoundException("Paint");

        stepAsidePanel?.Invoke();
        await Task.Delay(110, ct).ConfigureAwait(false);
        AppCatalog.FocusWindowHandle(hwnd);
        InputDriver.FocusAndVerifyExternalWindow(hwnd);

        var (canvasBounds, _) = await Task.Run(() => LocatePaintCanvasAndTool(hwnd), ct).ConfigureAwait(false);
        if (canvasBounds.Width < 120 || canvasBounds.Height < 100)
            throw new InvalidOperationException("Paint opened, but I couldn't locate the drawing canvas area.");

        IReadOnlyList<ColoredStroke> coloredStrokes;
        if (known)
        {
            coloredStrokes = BuildColoredStrokes(subject, canvasBounds, color);
        }
        else
        {
            var aiStrokes = await customStrokePlanner!(subject, canvasBounds, ct).ConfigureAwait(false);
            if (aiStrokes == null || aiStrokes.Count == 0)
                throw new InvalidOperationException($"Paint is open, but I didn't recognize \"{subject}\". Try 'draw natural scenery', 'draw an elephant', 'draw a flower', 'draw a car', 'draw a star', or 'draw a tree'.");
            string col = string.IsNullOrWhiteSpace(color) ? "Black" : color;
            coloredStrokes = aiStrokes.Select(pts => new ColoredStroke(col, true, pts)).ToArray();
        }

        // Single fast UIA scan caching MS Paint's real Pencil, Brush, and color swatch buttons.
        var ribbon = await Task.Run(() => ScanPaintRibbon(hwnd), ct).ConfigureAwait(false);

        await Task.Run(() =>
        {
            bool? activeBrush = null;
            string activeColor = "";

            foreach (var stroke in coloredStrokes)
            {
                ct.ThrowIfCancellationRequested();
                if (!InputDriver.IsForeground(hwnd))
                    throw new InvalidOperationException("The active window changed. Drawing stopped.");
                if (activeBrush != stroke.UseBrush)
                {
                    bool selected = stroke.UseBrush
                        ? ActivateRibbonElement(ribbon.BrushElement, ribbon.BrushButton, hwnd, ct, isBrushToggle: true)
                        : ActivateRibbonElement(ribbon.PencilElement, ribbon.PencilButton, hwnd, ct, isBrushToggle: false);
                    if (!selected)
                        ActivateRibbonElement(ribbon.PencilElement ?? ribbon.BrushElement, ribbon.PencilButton ?? ribbon.BrushButton, hwnd, ct, isBrushToggle: false);
                    activeBrush = stroke.UseBrush;
                }
                if (!activeColor.Equals(stroke.Color, StringComparison.OrdinalIgnoreCase))
                {
                    if (!ribbon.Colors.TryGetValue(stroke.Color, out var colorItem) &&
                        !ribbon.Colors.TryGetValue("Black", out colorItem))
                        colorItem = null;
                    if (colorItem != null)
                        ActivateColorSwatch(colorItem.Element, colorItem.FallbackPoint, hwnd, ct);
                    activeColor = stroke.Color;
                }
                InputDriver.DragStroke(hwnd, canvasBounds, stroke.Points, ct);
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

    private sealed record RibbonSwatch(AutomationElement Element, Point FallbackPoint);

    private sealed record PaintRibbonMap(
        AutomationElement? PencilElement,
        Point? PencilButton,
        AutomationElement? BrushElement,
        Point? BrushButton,
        Dictionary<string, RibbonSwatch> Colors);

    private static bool ActivateRibbonElement(AutomationElement? el, Point? fallbackPt, nint hwnd, CancellationToken ct, bool isBrushToggle)
    {
        if (el != null)
        {
            try
            {
                if (el.TryGetCurrentPattern(TogglePattern.Pattern, out var tpat) && tpat is TogglePattern tp)
                {
                    if (tp.Current.ToggleState != ToggleState.On)
                        tp.Toggle();
                    Thread.Sleep(22);
                    return true;
                }
                if (!isBrushToggle && el.TryGetCurrentPattern(InvokePattern.Pattern, out var ipat) && ipat is InvokePattern ip)
                {
                    ip.Invoke();
                    Thread.Sleep(22);
                    return true;
                }
            }
            catch { /* fall back to coordinate click */ }
        }
        if (fallbackPt is { } pt)
        {
            InputDriver.ClickAt(pt.X, pt.Y, hwnd, false, false, null, ct);
            Thread.Sleep(35);
            return true;
        }
        return false;
    }

    private static void ActivateColorSwatch(AutomationElement el, Point fallbackPt, nint hwnd, CancellationToken ct)
    {
        try
        {
            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out var ipat) && ipat is InvokePattern ip)
            {
                ip.Invoke();
                Thread.Sleep(20);
                return;
            }
        }
        catch { /* fall back to coordinate click */ }
        InputDriver.ClickAt(fallbackPt.X, fallbackPt.Y, hwnd, false, false, null, ct);
        Thread.Sleep(35);
    }

    private static PaintRibbonMap ScanPaintRibbon(nint hwnd)
    {
        using var _ = new ScreenPicker.PhysicalPixels();
        AutomationElement? pencilEl = null, brushEl = null;
        Point? pencil = null, brush = null;
        var colors = new Dictionary<string, RibbonSwatch>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return new(null, null, null, null, colors);
            var cond = new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "PencilTool"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "BrushesSplitButton"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            foreach (AutomationElement el in root.FindAll(TreeScope.Descendants, cond))
            {
                try
                {
                    var info = el.Current;
                    if (info.IsOffscreen || !info.IsEnabled) continue;
                    Rect r = info.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 8 || r.Height < 8) continue;
                    var center = new Point((int)Math.Round(r.X + r.Width / 2.0), (int)Math.Round(r.Y + r.Height / 2.0));
                    if (info.AutomationId == "PencilTool")
                    {
                        pencilEl = el;
                        pencil = center;
                    }
                    else if (info.AutomationId == "BrushesSplitButton")
                    {
                        brushEl = el;
                        brush = new Point(center.X, (int)Math.Round(r.Y + r.Height * 0.28)); // Top icon activates Brush without opening dropdown.
                    }
                    else if (info.ControlType == ControlType.ListItem && !string.IsNullOrWhiteSpace(info.Name) &&
                             KnownColors.Contains(info.Name.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        colors[info.Name.Trim()] = new RibbonSwatch(el, center);
                    }
                }
                catch { /* skip transient UIA nodes */ }
            }
        }
        catch { /* ribbon lookup is best-effort */ }
        return new(pencilEl, pencil, brushEl, brush, colors);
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

        int insetX = Math.Clamp(rawCanvas.Width / 12, 16, 44);
        int insetY = Math.Clamp(rawCanvas.Height / 12, 16, 44);
        var padded = new Rectangle(
            rawCanvas.X + insetX,
            rawCanvas.Y + insetY,
            Math.Max(0, rawCanvas.Width - 2 * insetX),
            Math.Max(0, rawCanvas.Height - 2 * insetY));
        return (padded, needsSwitch);
    }
}
