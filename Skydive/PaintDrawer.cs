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
/// Draws artist-style, multi-color, contour-hatched illustrations directly inside Microsoft Paint
/// using Paint's real Brush/Pencil tools, UIA Invoke/Toggle ribbon switching, and safe bounded drags.
/// No images or photos are ever pasted.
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

        Point[] Arc(double cx, double cy, double rx, double ry, double startDeg, double endDeg, int steps = 18)
        {
            var pts = new Point[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                double a = (startDeg + (endDeg - startDeg) * i / steps) * Math.PI / 180.0;
                pts[i] = Map(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a));
            }
            return pts;
        }

        Point[] Ellipse(double cx, double cy, double rx, double ry, int steps = 26) =>
            Arc(cx, cy, rx, ry, 0, 360, steps);

        var strokes = new List<ColoredStroke>(160);
        string overrideCol = string.IsNullOrWhiteSpace(requestedColor) ? "" : requestedColor;
        void Add(string color, bool brush, params Point[] pts)
        {
            if (pts.Length >= 2) strokes.Add(new ColoredStroke(color, brush, pts));
        }
        void AddMain(string defaultColor, bool brush, params Point[] pts) =>
            Add(overrideCol.Length > 0 ? overrideCol : defaultColor, brush, pts);

        void Hatch(string color, double x0, double y0, double x1, double y1, int count, double dx, double dy)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count == 1 ? 0.5 : (double)i / (count - 1);
                double sx = x0 + (x1 - x0) * t;
                double sy = y0 + (y1 - y0) * t;
                Add(color, false, Map(sx, sy), Map(sx + dx, sy + dy));
            }
        }

        void CurvedHatch(string color, double x0, double y0, double x1, double y1, int count, double dx, double dy, double bendX, double bendY)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count == 1 ? 0.5 : (double)i / (count - 1);
                double sx = x0 + (x1 - x0) * t;
                double sy = y0 + (y1 - y0) * t;
                Add(color, false, Bezier(sx, sy, sx + dx * 0.35 + bendX, sy + dy * 0.35 + bendY,
                    sx + dx * 0.7 + bendX, sy + dy * 0.7 + bendY, sx + dx, sy + dy, 6));
            }
        }

        // Smooth overlapping scalloped foliage canopy lobes (authentic sketch-artist tree mass, zero spiky polygons).
        void FoliageArcs(string color, bool brush, params (double Cx, double Cy, double Rx, double Ry, double S, double E)[] lobes)
        {
            foreach (var (cx, cy, rx, ry, s, e) in lobes)
                Add(color, brush, Arc(cx, cy, rx, ry, s, e, 11));
        }

        // Delicate curved leaf dashes tucked along the shaded lower contour of a canopy or bush.
        void LeafShading(string color, double cx, double cy, double rx, double ry, int count)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count == 1 ? 0.5 : (double)i / (count - 1);
                double a = (20 + t * 140) * Math.PI / 180.0;
                double sx = cx + rx * Math.Cos(a);
                double sy = cy + ry * Math.Sin(a);
                double curl = 0.014 * (ry / Math.Max(0.02, rx));
                Add(color, false, Bezier(sx - rx * 0.08, sy - curl * 0.4, sx - rx * 0.02, sy + curl * 0.8,
                    sx + rx * 0.05, sy + curl * 0.9, sx + rx * 0.09, sy + curl * 0.2, 5));
            }
        }

        void DrawArtistCloud(double cx, double cy, double cw, double ch)
        {
            Add("Blue-gray", false, [
                .. Arc(cx - cw * 0.32, cy + ch * 0.06, cw * 0.17, ch * 0.27, 175, 290, 9),
                .. Arc(cx - cw * 0.10, cy - ch * 0.09, cw * 0.21, ch * 0.42, 195, 330, 11),
                .. Arc(cx + cw * 0.16, cy - ch * 0.03, cw * 0.18, ch * 0.34, 210, 345, 10),
                .. Arc(cx + cw * 0.34, cy + ch * 0.08, cw * 0.14, ch * 0.23, 245, 372, 8)
            ]);
            Add("Gray", false, Bezier(cx - cw * 0.47, cy + ch * 0.11, cx - cw * 0.18, cy + ch * 0.20, cx + cw * 0.18, cy + ch * 0.19, cx + cw * 0.47, cy + ch * 0.10, 10));
            Add("Light turquoise", false, Bezier(cx - cw * 0.34, cy + ch * 0.05, cx - cw * 0.10, cy + ch * 0.11, cx + cw * 0.12, cy + ch * 0.11, cx + cw * 0.34, cy + ch * 0.06, 8));
        }

        void DrawArtistPine(double x, double baseY, double height, string col)
        {
            Add("Brown", true, Map(x, baseY), Map(x, baseY - height * 0.20));
            for (int tier = 0; tier < 4; tier++)
            {
                double tFrac = tier / 3.0;
                double topY = baseY - height * (0.38 + tFrac * 0.56);
                double botY = baseY - height * (0.14 + tFrac * 0.48);
                double hw = height * (0.155 - tFrac * 0.088);
                Add(col, true, Poly(
                    (x - hw, botY),
                    (x - hw * 0.46, botY - (botY - topY) * 0.38),
                    (x, topY),
                    (x + hw * 0.46, botY - (botY - topY) * 0.38),
                    (x + hw, botY)));
            }
            // Right-side shadow conifer edge ticks following bough angle
            for (int tier = 0; tier < 3; tier++)
            {
                double tFrac = tier / 3.0;
                double y0 = baseY - height * (0.28 + tFrac * 0.22);
                double w = height * (0.075 - tFrac * 0.022);
                Add("Black", false, Map(x + w * 0.22, y0 - height * 0.06), Map(x + w * 0.85, y0 + height * 0.03));
            }
        }

        void DrawArtistTree(double x, double baseY, double height)
        {
            // Gnarled flared trunk with buttress roots stopping cleanly under the canopy rim
            Add("Brown", true, Bezier(x - height * 0.088, baseY + height * 0.015, x - height * 0.040, baseY - height * 0.14, x - height * 0.026, baseY - height * 0.29, x - height * 0.022, baseY - height * 0.45, 12));
            Add("Brown", true, Bezier(x + height * 0.094, baseY + height * 0.015, x + height * 0.042, baseY - height * 0.15, x + height * 0.028, baseY - height * 0.29, x + height * 0.024, baseY - height * 0.45, 12));
            Add("Brown", false, Bezier(x - height * 0.088, baseY + height * 0.015, x - height * 0.14, baseY + height * 0.03, x - height * 0.175, baseY + height * 0.032, x - height * 0.20, baseY + height * 0.040, 7));
            Add("Brown", false, Bezier(x + height * 0.094, baseY + height * 0.015, x + height * 0.145, baseY + height * 0.03, x + height * 0.175, baseY + height * 0.035, x + height * 0.205, baseY + height * 0.039, 7));
            // Primary forked branches tucked up into the lower foliage
            Add("Brown", true, Bezier(x - height * 0.014, baseY - height * 0.33, x - height * 0.055, baseY - height * 0.39, x - height * 0.10, baseY - height * 0.43, x - height * 0.125, baseY - height * 0.47, 7));
            Add("Brown", true, Bezier(x + height * 0.014, baseY - height * 0.35, x + height * 0.06, baseY - height * 0.40, x + height * 0.105, baseY - height * 0.44, x + height * 0.135, baseY - height * 0.48, 7));
            // Flowing vertical bark grain tucked strictly INSIDE the trunk taper
            Add("Black", false, Bezier(x - height * 0.020, baseY - height * 0.02, x - height * 0.012, baseY - height * 0.16, x - height * 0.010, baseY - height * 0.28, x - height * 0.008, baseY - height * 0.41, 7));
            Add("Black", false, Bezier(x + height * 0.008, baseY - height * 0.03, x + height * 0.006, baseY - height * 0.16, x + height * 0.004, baseY - height * 0.28, x + height * 0.006, baseY - height * 0.40, 7));
            Add("Black", false, Bezier(x + height * 0.044, baseY - height * 0.01, x + height * 0.026, baseY - height * 0.14, x + height * 0.018, baseY - height * 0.26, x + height * 0.016, baseY - height * 0.38, 7));

            // Smooth scalloped outer foliage canopy (zero overlapping interior rings or spiky polygons)
            double cy = baseY - height * 0.65;
            FoliageArcs("Green", true,
                (x - height * 0.175, cy + height * 0.065, height * 0.105, height * 0.095, 85, 255),
                (x - height * 0.135, cy - height * 0.040, height * 0.115, height * 0.105, 165, 295),
                (x - height * 0.015, cy - height * 0.115, height * 0.135, height * 0.115, 195, 345),
                (x + height * 0.125, cy - height * 0.045, height * 0.120, height * 0.105, 235, 365),
                (x + height * 0.180, cy + height * 0.065, height * 0.105, height * 0.095, -55, 95),
                (x + height * 0.085, cy + height * 0.120, height * 0.115, height * 0.075, 15, 155),
                (x - height * 0.085, cy + height * 0.120, height * 0.115, height * 0.075, 25, 165));

            // Organic inner leaf clumps (soft curved C-arcs following light from upper-left)
            FoliageArcs("Green", false,
                (x - height * 0.08, cy - height * 0.02, height * 0.062, height * 0.048, 25, 165),
                (x + height * 0.04, cy - height * 0.04, height * 0.068, height * 0.050, 15, 155),
                (x + height * 0.11, cy + height * 0.04, height * 0.060, height * 0.046, 15, 155),
                (x - height * 0.11, cy + height * 0.05, height * 0.058, height * 0.044, 20, 160),
                (x - height * 0.01, cy + height * 0.06, height * 0.072, height * 0.046, 15, 165));
            // Subtle curved underside shade ticks nestled right inside the lower lobe edge
            LeafShading("Black", x + height * 0.02, cy + height * 0.055, height * 0.175, height * 0.110, 7);
            // Soft horizontal-angled ground shadow beneath roots
            Add("Gray", false, Bezier(x - height * 0.21, baseY + height * 0.048, x - height * 0.06, baseY + height * 0.060, x + height * 0.10, baseY + height * 0.058, x + height * 0.24, baseY + height * 0.046, 10));
            Add("Gray", false, Bezier(x - height * 0.15, baseY + height * 0.064, x + height * 0.01, baseY + height * 0.074, x + height * 0.14, baseY + height * 0.072, x + height * 0.21, baseY + height * 0.062, 8));
        }

        switch (shape)
        {
            case "scenery":
            {
                // Layer 1: Upper sky wisps, crisp billowing clouds & soaring birds
                Add("Light turquoise", false, Bezier(0.05, 0.07, 0.18, 0.06, 0.30, 0.07, 0.42, 0.06, 8));
                Add("Light turquoise", false, Bezier(0.58, 0.06, 0.72, 0.05, 0.84, 0.06, 0.94, 0.07, 8));
                DrawArtistCloud(0.18, 0.16, 0.21, 0.095);
                DrawArtistCloud(0.79, 0.14, 0.22, 0.100);
                DrawArtistCloud(0.52, 0.20, 0.13, 0.062);
                foreach (var (bx, by, bs) in new[] { (0.31, 0.20, 0.026), (0.37, 0.16, 0.019), (0.42, 0.22, 0.015), (0.62, 0.22, 0.020) })
                {
                    Add("Black", false, [
                        .. Arc(bx - bs * 0.5, by, bs * 0.55, bs * 0.45, 205, 345, 6),
                        .. Arc(bx + bs * 0.5, by, bs * 0.55, bs * 0.45, 195, 335, 6)
                    ]);
                }

                // Layer 2: Rising sun nestled cleanly inside the open valley saddle (no ridge crossing it!)
                Add("Orange", true, Arc(0.47, 0.45, 0.056, 0.090, 185, 355, 18));
                Add("Yellow", false, Arc(0.47, 0.45, 0.066, 0.105, 187, 353, 16));
                for (int i = 0; i < 7; i++)
                {
                    double a = (198 + i * 24.0) * Math.PI / 180.0;
                    double r0 = 0.076, r1 = i % 2 == 0 ? 0.126 : 0.102;
                    Add("Gold", false, Map(0.47 + r0 * Math.Cos(a), 0.45 + r0 * 1.48 * Math.Sin(a)),
                        Map(0.47 + r1 * Math.Cos(a), 0.45 + r1 * 1.48 * Math.Sin(a)));
                }

                // Layer 3: Distant misty hills clipped strictly to open flanks (zero lines across sun or main peaks!)
                Add("Blue-gray", false, Poly((0.02, 0.51), (0.06, 0.46), (0.09, 0.485)));
                Add("Blue-gray", false, Poly((0.89, 0.46), (0.935, 0.41), (0.98, 0.45)));

                // Layer 4: Twin alpine peaks meeting cleanly at the valley saddle (no crossing X!)
                // Left peak
                Add("Brown", true, Poly(
                    (0.02, 0.59), (0.09, 0.49), (0.15, 0.40), (0.20, 0.32), (0.24, 0.23),
                    (0.29, 0.31), (0.34, 0.39), (0.39, 0.47), (0.435, 0.555)));
                Add("Black", false, Poly((0.24, 0.23), (0.23, 0.31), (0.21, 0.38), (0.26, 0.45), (0.24, 0.53)));
                Add("Black", false, Poly((0.21, 0.38), (0.16, 0.45), (0.12, 0.52)));
                Add("Blue-gray", false, Poly((0.185, 0.35), (0.215, 0.38), (0.24, 0.34), (0.275, 0.38), (0.305, 0.34)));
                Hatch("Gray", 0.26, 0.28, 0.40, 0.51, 9, -0.020, 0.036);

                // Right peak (starts cleanly at valley saddle meeting left peak behind the sun base)
                Add("Brown", true, Poly(
                    (0.495, 0.555), (0.54, 0.46), (0.60, 0.36), (0.65, 0.27), (0.69, 0.19),
                    (0.75, 0.28), (0.81, 0.37), (0.87, 0.46), (0.93, 0.53), (0.98, 0.59)));
                Add("Black", false, Poly((0.69, 0.19), (0.67, 0.28), (0.65, 0.36), (0.71, 0.43), (0.68, 0.52)));
                Add("Black", false, Poly((0.65, 0.36), (0.59, 0.44), (0.54, 0.51)));
                Add("Blue-gray", false, Poly((0.615, 0.34), (0.645, 0.37), (0.68, 0.32), (0.725, 0.37), (0.76, 0.33), (0.785, 0.345)));
                Hatch("Gray", 0.715, 0.24, 0.84, 0.42, 7, -0.020, 0.034);

                // Layer 5: Wooded midground ridge + pines positioned clear of foreground trees
                Add("Green", true, Bezier(0.02, 0.60, 0.18, 0.55, 0.33, 0.58, 0.445, 0.575, 14));
                Add("Green", true, Bezier(0.515, 0.575, 0.62, 0.56, 0.68, 0.56, 0.72, 0.565, 8));
                Add("Green", true, Bezier(0.90, 0.568, 0.94, 0.575, 0.965, 0.588, 0.98, 0.60, 5));
                foreach (double px in new[] { 0.19, 0.25, 0.31, 0.37, 0.57, 0.63 })
                    DrawArtistPine(px, 0.568, 0.105, "Green");

                // Layer 6: Natural winding S-curved river with earth bank, perspective flow & warm reflections
                Add("Brown", true, Bezier(0.45, 0.575, 0.40, 0.67, 0.28, 0.77, 0.19, 0.94, 18));
                Add("Turquoise", true, Bezier(0.46, 0.578, 0.412, 0.672, 0.296, 0.774, 0.21, 0.94, 18));
                Add("Brown", true, Bezier(0.515, 0.575, 0.56, 0.68, 0.50, 0.79, 0.59, 0.94, 18));
                Add("Turquoise", true, Bezier(0.505, 0.578, 0.548, 0.682, 0.488, 0.794, 0.57, 0.94, 18));
                Add("Indigo", false, Bezier(0.478, 0.61, 0.436, 0.70, 0.345, 0.79, 0.290, 0.93, 14));
                Add("Indigo", false, Bezier(0.498, 0.63, 0.514, 0.73, 0.455, 0.82, 0.485, 0.93, 14));
                for (int i = 0; i < 11; i++)
                {
                    double t = i / 10.0;
                    double ry = 0.61 + t * 0.31;
                    double cx = 0.482 - t * 0.095 + Math.Sin(t * 7.5) * 0.018;
                    double rw = (0.014 + t * 0.048) * (0.72 + (i % 3) * 0.18);
                    Add(i < 4 ? "Gold" : (i % 2 == 0 ? "Light turquoise" : "Indigo"), false,
                        Bezier(cx - rw, ry, cx - rw * 0.3, ry - 0.003, cx + rw * 0.3, ry + 0.003, cx + rw, ry, 5));
                }

                // Smooth asymmetric riverbank boulders with curved bottom shadow arcs
                foreach (var (rx, ry, rw, rh) in new[]
                {
                    (0.24, 0.86, 0.044, 0.026), (0.295, 0.90, 0.028, 0.018),
                    (0.56, 0.85, 0.050, 0.029), (0.625, 0.895, 0.030, 0.019)
                })
                {
                    Add("Gray", true, [
                        .. Arc(rx, ry, rw, rh, 165, 360, 10),
                        .. Bezier(rx + rw, ry + rh * 0.05, rx + rw * 0.4, ry + rh * 0.95, rx - rw * 0.4, ry + rh * 0.95, rx - rw, ry + rh * 0.15, 8)
                    ]);
                    Add("Black", false, Arc(rx + rw * 0.05, ry + rh * 0.24, rw * 0.72, rh * 0.56, 20, 160, 8));
                }

                // Layer 7: Hero foreground branching tree, left pine, gentle meadow grass & wildflowers
                DrawArtistTree(0.81, 0.85, 0.43);
                DrawArtistPine(0.10, 0.84, 0.30, "Green");
                foreach (var (gx, gy) in new[] { (0.06, 0.79), (0.18, 0.88), (0.27, 0.73), (0.66, 0.77), (0.72, 0.88), (0.89, 0.88), (0.93, 0.78) })
                {
                    Add("Green", false, Map(gx - 0.009, gy - 0.028), Map(gx, gy), Map(gx + 0.007, gy - 0.038));
                    Add("Green", false, Map(gx, gy), Map(gx + 0.014, gy - 0.024));
                }
                foreach (var (fx, fy, fc) in new[] { (0.22, 0.74, "Red"), (0.31, 0.81, "Orange"), (0.67, 0.80, "Red"), (0.74, 0.85, "Orange"), (0.90, 0.83, "Red") })
                {
                    Add("Green", false, Map(fx, fy + 0.030), Map(fx, fy));
                    Add(fc, false, Ellipse(fx, fy - 0.005, 0.008, 0.011, 8));
                }
                break;
            }

            case "elephant":
            {
                // Savanna horizon outside feet + grass + clean diagonal ground shadow
                Add("Green", false, Bezier(0.05, 0.84, 0.16, 0.82, 0.25, 0.82, 0.33, 0.83, 8));
                Add("Green", false, Bezier(0.77, 0.83, 0.84, 0.82, 0.90, 0.83, 0.95, 0.84, 8));
                Hatch("Gray", 0.28, 0.882, 0.76, 0.882, 13, -0.022, 0.022);
                foreach (double gx in new[] { 0.12, 0.21, 0.81, 0.89 })
                    Add("Green", false, Map(gx - 0.012, 0.81), Map(gx, 0.86), Map(gx + 0.014, 0.80));

                // Anatomically grounded silhouette: back begins cleanly behind the ear edge!
                AddMain("Gray", true, Bezier(0.515, 0.315, 0.565, 0.30, 0.60, 0.305, 0.64, 0.31, 8));
                AddMain("Gray", true, Bezier(0.64, 0.31, 0.73, 0.305, 0.80, 0.37, 0.82, 0.47, 13));
                AddMain("Gray", true, Bezier(0.82, 0.47, 0.84, 0.56, 0.82, 0.64, 0.77, 0.67, 10));
                AddMain("Gray", true, Bezier(0.506, 0.65, 0.56, 0.69, 0.615, 0.68, 0.656, 0.64, 10));

                // Far legs with subtle curved cylinder creases
                Add("Black", true, Bezier(0.355, 0.57, 0.345, 0.68, 0.345, 0.78, 0.350, 0.855, 8));
                Add("Black", true, Poly((0.350, 0.855), (0.398, 0.855)));
                CurvedHatch("Black", 0.355, 0.62, 0.355, 0.81, 4, 0.032, 0.010, 0.004, -0.003);
                Add("Black", true, Bezier(0.615, 0.57, 0.608, 0.68, 0.608, 0.78, 0.612, 0.855, 8));
                Add("Black", true, Poly((0.612, 0.855), (0.658, 0.855)));
                CurvedHatch("Black", 0.615, 0.62, 0.615, 0.81, 4, 0.032, 0.010, 0.004, -0.003);

                // Near front leg starts cleanly BELOW the ear lobe (y=0.56)
                AddMain("Gray", true, Bezier(0.415, 0.575, 0.40, 0.67, 0.396, 0.77, 0.398, 0.865, 10));
                AddMain("Gray", true, Bezier(0.515, 0.54, 0.505, 0.66, 0.504, 0.77, 0.506, 0.865, 10));
                AddMain("Gray", true, Bezier(0.398, 0.865, 0.43, 0.875, 0.47, 0.875, 0.506, 0.865, 6));
                Add("Black", false, Arc(0.452, 0.70, 0.036, 0.014, 15, 165, 8));
                Add("Black", false, Arc(0.452, 0.74, 0.030, 0.011, 20, 160, 7));
                CurvedHatch("Gray", 0.47, 0.58, 0.47, 0.82, 5, 0.028, 0.008, 0.003, -0.002);
                foreach (double nx in new[] { 0.420, 0.452, 0.484 })
                    Add("Light yellow", false, Arc(nx, 0.858, 0.011, 0.009, 180, 360, 6));

                // Near rear leg
                AddMain("Gray", true, Bezier(0.662, 0.52, 0.656, 0.65, 0.656, 0.77, 0.662, 0.865, 10));
                AddMain("Gray", true, Bezier(0.775, 0.52, 0.776, 0.65, 0.766, 0.77, 0.766, 0.865, 10));
                AddMain("Gray", true, Bezier(0.662, 0.865, 0.695, 0.875, 0.732, 0.875, 0.766, 0.865, 6));
                Add("Black", false, Arc(0.714, 0.70, 0.036, 0.014, 15, 165, 8));
                CurvedHatch("Gray", 0.725, 0.57, 0.725, 0.82, 5, 0.030, 0.008, 0.003, -0.002);
                foreach (double nx in new[] { 0.684, 0.716, 0.746 })
                    Add("Light yellow", false, Arc(nx, 0.858, 0.011, 0.009, 180, 360, 6));

                // Subtle curved contour shading hugging the underbelly & rump (zero comb teeth!)
                Add("Gray", false, Bezier(0.515, 0.618, 0.555, 0.645, 0.605, 0.642, 0.648, 0.612, 8));
                Add("Black", false, Bezier(0.520, 0.638, 0.560, 0.664, 0.602, 0.662, 0.644, 0.632, 8));
                CurvedHatch("Gray", 0.74, 0.44, 0.78, 0.59, 5, 0.030, 0.010, 0.004, 0.003);

                // Swinging tasseled tail
                AddMain("Gray", true, Bezier(0.818, 0.47, 0.885, 0.52, 0.895, 0.65, 0.855, 0.73, 10));
                Add("Black", false, Poly((0.855, 0.73), (0.832, 0.785)));
                Add("Black", false, Poly((0.855, 0.73), (0.852, 0.795)));
                Add("Black", false, Poly((0.855, 0.73), (0.875, 0.785)));

                // Sculpted domed head ending cleanly at ear root, brow boss & expressive eye
                AddMain("Gray", true, Bezier(0.18, 0.42, 0.165, 0.255, 0.29, 0.215, 0.38, 0.26, 13));
                Add("Black", false, Arc(0.248, 0.345, 0.038, 0.018, 195, 345, 8));
                Add("Black", false, Arc(0.252, 0.388, 0.022, 0.009, 20, 160, 6));
                Add("Black", false, Ellipse(0.252, 0.372, 0.016, 0.011, 12));
                Add("Black", true, Ellipse(0.250, 0.372, 0.007, 0.007, 8));
                Add("Black", false, Map(0.236, 0.365), Map(0.228, 0.358));

                // Large sculpted ruffled ear with radiating inner veins (foreground over shoulder!)
                AddMain("Gray", true, Bezier(0.325, 0.275, 0.465, 0.185, 0.555, 0.31, 0.51, 0.44, 14));
                AddMain("Gray", true, Bezier(0.51, 0.44, 0.49, 0.52, 0.45, 0.58, 0.39, 0.57, 10));
                AddMain("Gray", true, Bezier(0.39, 0.57, 0.33, 0.54, 0.305, 0.42, 0.325, 0.275, 12));
                Add("Black", false, Bezier(0.37, 0.32, 0.445, 0.30, 0.475, 0.42, 0.42, 0.50, 9));
                CurvedHatch("Black", 0.375, 0.36, 0.395, 0.48, 4, 0.038, -0.006, 0.003, 0.004);

                // Sweeping graduated S-curved trunk with clean compression wrinkles
                AddMain("Gray", true, Bezier(0.19, 0.39, 0.075, 0.46, 0.065, 0.70, 0.19, 0.78, 18));
                AddMain("Gray", true, Bezier(0.19, 0.78, 0.245, 0.80, 0.255, 0.73, 0.205, 0.705, 8));
                AddMain("Gray", true, Bezier(0.205, 0.705, 0.16, 0.62, 0.20, 0.54, 0.275, 0.485, 12));
                for (int i = 0; i < 12; i++)
                {
                    double ty = 0.42 + i * 0.026;
                    if (ty > 0.46 && ty < 0.54) continue; // Keep tusk junction crisp and clean
                    double tx = 0.165 - Math.Sin(i * 0.25) * 0.014 + (i > 8 ? (i - 8) * 0.004 : 0);
                    Add("Black", false, Arc(tx, ty, 0.034 - i * 0.0014, 0.009, 18, 162, 7));
                }
                // Hero near curved ivory tusk + soft underside edge cleanly terminating at mouth line
                Add("Gold", true, Bezier(0.235, 0.48, 0.145, 0.535, 0.09, 0.555, 0.048, 0.485, 10));
                Add("Brown", false, Bezier(0.048, 0.485, 0.095, 0.575, 0.165, 0.575, 0.245, 0.505, 10));
                break;
            }

            case "house":
            {
                // Sky sun + wispy clouds + birds + hill segments outside house
                Add("Orange", true, Ellipse(0.15, 0.17, 0.052, 0.080, 18));
                for (int i = 0; i < 10; i++)
                {
                    double a = i * Math.PI / 5;
                    Add("Gold", false, Map(0.15 + 0.068 * Math.Cos(a), 0.17 + 0.105 * Math.Sin(a)),
                        Map(0.15 + (i % 2 == 0 ? 0.108 : 0.086) * Math.Cos(a), 0.17 + (i % 2 == 0 ? 0.166 : 0.132) * Math.Sin(a)));
                }
                DrawArtistCloud(0.76, 0.16, 0.19, 0.088);
                Add("Green", false, Bezier(0.02, 0.66, 0.10, 0.63, 0.18, 0.62, 0.24, 0.62, 8));
                Add("Green", false, Bezier(0.78, 0.62, 0.86, 0.62, 0.92, 0.64, 0.98, 0.65, 8));

                // Brick chimney with mortar joints strictly inside [0.55..0.62] & wispy smoke
                Add("Dark red", true, Poly((0.55, 0.215), (0.55, 0.145), (0.62, 0.145), (0.62, 0.210)));
                Add("Dark red", true, Poly((0.54, 0.145), (0.63, 0.145), (0.63, 0.168), (0.54, 0.168), (0.54, 0.145)));
                Hatch("Black", 0.553, 0.180, 0.553, 0.204, 3, 0.064, 0);
                Add("Gray", false, Bezier(0.585, 0.135, 0.54, 0.085, 0.64, 0.075, 0.62, 0.025, 12));
                Add("Gray", false, Bezier(0.605, 0.125, 0.67, 0.095, 0.68, 0.055, 0.74, 0.035, 10));

                // Pitched roof with ridge cap beam + scalloped shingles on BOTH front & shaded side slopes
                AddMain("Dark red", true, Poly((0.20, 0.49), (0.43, 0.22), (0.66, 0.49), (0.20, 0.49)));
                AddMain("Dark red", true, Poly((0.43, 0.22), (0.68, 0.20), (0.81, 0.46), (0.66, 0.49)));
                for (int row = 1; row <= 5; row++)
                {
                    double t = row / 6.0;
                    double lx = 0.43 - 0.225 * t, rx = 0.43 + 0.225 * t, y = 0.22 + 0.27 * t;
                    int segs = row + 2;
                    double sw = (rx - lx) / segs;
                    for (int s = 0; s < segs; s++)
                        Add("Black", false, Arc(lx + sw * (s + 0.5), y, sw * 0.52, 0.012, 0, 180, 5));
                    // Side roof slope courses matching perspective angle
                    double sx1 = 0.68 + 0.13 * t, sy1 = 0.20 + 0.26 * t;
                    Add("Black", false, Map(rx + 0.012, y - 0.004), Map(sx1 - 0.010, sy1 - 0.004));
                }
                Hatch("Black", 0.24, 0.49, 0.62, 0.49, 14, -0.012, 0.026);

                // 3/4 walls + stone foundation + clapboard shaded side wall
                Add("Brown", true, Poly((0.24, 0.49), (0.24, 0.84), (0.63, 0.84), (0.63, 0.49)));
                Add("Brown", true, Poly((0.63, 0.84), (0.78, 0.79), (0.78, 0.46), (0.63, 0.49)));
                Hatch("Gray", 0.645, 0.505, 0.765, 0.478, 9, 0, 0.29);
                Hatch("Gray", 0.24, 0.81, 0.62, 0.81, 9, 0, 0.03); // Stone foundation course

                // Paneled wood-grain door + stone stoop + individual flagstones along curved path
                Add("Brown", true, Poly((0.40, 0.84), (0.40, 0.61), (0.49, 0.61), (0.49, 0.84)));
                Add("Black", false, Poly((0.412, 0.63), (0.478, 0.63), (0.478, 0.71), (0.412, 0.71), (0.412, 0.63)));
                Add("Black", false, Poly((0.412, 0.73), (0.478, 0.73), (0.478, 0.82), (0.412, 0.82), (0.412, 0.73)));
                Add("Gold", true, Ellipse(0.475, 0.725, 0.008, 0.011, 8));
                Add("Gray", false, Bezier(0.40, 0.84, 0.36, 0.89, 0.31, 0.92, 0.26, 0.96, 10));
                Add("Gray", false, Bezier(0.49, 0.84, 0.54, 0.89, 0.57, 0.92, 0.62, 0.96, 10));
                foreach (var (sx, sy, sw, sh) in new[] { (0.44, 0.86, 0.032, 0.012), (0.42, 0.895, 0.038, 0.014), (0.45, 0.93, 0.044, 0.016), (0.37, 0.92, 0.028, 0.013) })
                    Add("Gray", false, Ellipse(sx, sy, sw, sh, 8));

                // Multi-pane windows with shutters, glass glare & flower boxes
                foreach (var (wx, wy, ww, wh, box) in new[] { (0.285, 0.57, 0.088, 0.12, true), (0.52, 0.57, 0.078, 0.11, true), (0.67, 0.55, 0.068, 0.11, false) })
                {
                    Add("Indigo", true, Poly((wx, wy), (wx + ww, wy), (wx + ww, wy + wh), (wx, wy + wh), (wx, wy)));
                    Add("Black", false, Map(wx + ww / 2, wy), Map(wx + ww / 2, wy + wh));
                    Add("Black", false, Map(wx, wy + wh / 2), Map(wx + ww, wy + wh / 2));
                    Add("Light turquoise", false, Map(wx + ww * 0.14, wy + wh * 0.42), Map(wx + ww * 0.42, wy + wh * 0.12));
                    if (box)
                    {
                        Add("Brown", false, Poly((wx - 0.008, wy + wh), (wx + ww + 0.008, wy + wh), (wx + ww, wy + wh + 0.024), (wx, wy + wh + 0.024), (wx - 0.008, wy + wh)));
                        Add("Red", false, Ellipse(wx + ww * 0.25, wy + wh - 0.004, 0.008, 0.011, 6));
                        Add("Yellow", false, Ellipse(wx + ww * 0.72, wy + wh - 0.004, 0.008, 0.011, 6));
                    }
                }

                // Lush artist garden tree, sculpted shrubs & picket fence
                DrawArtistTree(0.13, 0.81, 0.39);
                FoliageArcs("Green", true,
                    (0.285, 0.835, 0.030, 0.036, 175, 330), (0.318, 0.828, 0.028, 0.034, 195, 355),
                    (0.545, 0.835, 0.032, 0.036, 175, 330), (0.580, 0.828, 0.028, 0.034, 195, 355));
                for (int i = 0; i < 6; i++)
                {
                    double fx = 0.80 + i * 0.028;
                    Add("Gray", false, Poly((fx, 0.82), (fx, 0.72), (fx + 0.01, 0.70), (fx + 0.02, 0.72), (fx + 0.02, 0.82)));
                }
                Add("Gray", false, Map(0.79, 0.75), Map(0.96, 0.75));
                break;
            }

            case "car":
            {
                // High open sky sun + clipped distant mountain flanks + asphalt highway
                Add("Orange", true, Ellipse(0.84, 0.19, 0.052, 0.080, 18));
                Add("Gold", false, Arc(0.84, 0.19, 0.068, 0.104, 0, 360, 16));
                Add("Blue-gray", false, Poly((0.02, 0.50), (0.12, 0.39), (0.21, 0.45)));
                Add("Blue-gray", false, Poly((0.79, 0.44), (0.88, 0.37), (0.98, 0.48)));
                Add("Gray", false, Map(0.02, 0.78), Map(0.98, 0.78));
                for (double rx = 0.06; rx < 0.94; rx += 0.14)
                    Add("Gold", false, Map(rx, 0.87), Map(rx + 0.07, 0.87));

                // Ground contact shadow
                Hatch("Black", 0.17, 0.795, 0.84, 0.795, 12, -0.018, 0.022);

                // Sleek low-slung fastback coupe silhouette + integrated ducktail + splitter
                AddMain("Red", true, Bezier(0.11, 0.69, 0.10, 0.56, 0.16, 0.505, 0.30, 0.495, 14));
                AddMain("Red", true, Bezier(0.30, 0.495, 0.37, 0.33, 0.45, 0.325, 0.58, 0.33, 14));
                AddMain("Red", true, Bezier(0.58, 0.33, 0.66, 0.34, 0.71, 0.43, 0.76, 0.485, 12));
                AddMain("Red", true, Bezier(0.76, 0.485, 0.85, 0.485, 0.895, 0.54, 0.89, 0.69, 12));
                AddMain("Red", true, Map(0.11, 0.69), Map(0.20, 0.69));
                AddMain("Red", true, Map(0.38, 0.69), Map(0.63, 0.69));
                AddMain("Red", true, Map(0.81, 0.69), Map(0.89, 0.69));
                Add("Black", true, Poly((0.095, 0.69), (0.14, 0.69))); // Splitter edge
                Add("Dark red", true, Poly((0.855, 0.492), (0.89, 0.468), (0.885, 0.498))); // Flush ducktail
                // Character beltline highlight & lower rocker shadow hatch
                AddMain("Dark red", false, Bezier(0.18, 0.57, 0.38, 0.545, 0.66, 0.545, 0.85, 0.57, 12));
                Hatch("Black", 0.40, 0.660, 0.61, 0.660, 7, -0.010, 0.022);

                // Greenhouse windows tucked cleanly inside the fastback roofline + B-pillar + glare
                Add("Indigo", true, Poly((0.35, 0.485), (0.42, 0.365), (0.58, 0.365), (0.69, 0.485), (0.35, 0.485)));
                Add("Black", false, Map(0.51, 0.365), Map(0.50, 0.485));
                Add("Light turquoise", false, Map(0.40, 0.465), Map(0.45, 0.385));
                Add("Light turquoise", false, Map(0.43, 0.465), Map(0.475, 0.395));
                Add("Light turquoise", false, Map(0.56, 0.46), Map(0.60, 0.39));

                // Door cutline, handle, mirror, intake grille, inset headlight & taillight
                Add("Black", false, Map(0.50, 0.485), Map(0.50, 0.665));
                Add("Black", false, Map(0.35, 0.485), Map(0.35, 0.565));
                Add("Gray", false, Poly((0.525, 0.52), (0.565, 0.52)));
                Add("Black", true, Ellipse(0.33, 0.478, 0.014, 0.014, 8));
                Add("Yellow", true, Ellipse(0.165, 0.56, 0.024, 0.018, 10));
                Add("Dark red", true, Ellipse(0.845, 0.555, 0.022, 0.017, 10));
                Hatch("Black", 0.118, 0.618, 0.155, 0.618, 3, 0, 0.036);

                // Recessed wheel arches + concave 5-twin-spoke alloy wheels + brake hub
                foreach (double wx in new[] { 0.29, 0.72 })
                {
                    Add("Black", true, Arc(wx, 0.68, 0.095, 0.145, 180, 360, 14));
                    Add("Black", true, Ellipse(wx, 0.68, 0.082, 0.128, 22));
                    Add("Gray", false, Ellipse(wx, 0.68, 0.068, 0.106, 18)); // Sidewall sheen
                    Add("Gray", true, Ellipse(wx, 0.68, 0.052, 0.082, 16));
                    for (int sp = 0; sp < 5; sp++)
                    {
                        double a = sp * 2 * Math.PI / 5;
                        double nx = -Math.Sin(a) * 0.008, ny = Math.Cos(a) * 0.012;
                        Add("Gray", false, Map(wx + nx, 0.68 + ny), Map(wx + 0.048 * Math.Cos(a) + nx, 0.68 + 0.075 * Math.Sin(a) + ny));
                        Add("Gray", false, Map(wx - nx, 0.68 - ny), Map(wx + 0.048 * Math.Cos(a) - nx, 0.68 + 0.075 * Math.Sin(a) - ny));
                    }
                    Add("Black", true, Ellipse(wx, 0.68, 0.015, 0.023, 8));
                }
                break;
            }

            case "flower":
            {
                // Stem begins cleanly below the bottom red petal rim!
                Add("Green", true, Bezier(0.50, 0.655, 0.485, 0.76, 0.515, 0.85, 0.50, 0.945, 10));
                Add("Green", true, Bezier(0.495, 0.74, 0.36, 0.64, 0.25, 0.65, 0.21, 0.69, 10));
                Add("Green", true, Bezier(0.21, 0.69, 0.30, 0.77, 0.42, 0.78, 0.495, 0.74, 10));
                Add("Green", false, Bezier(0.49, 0.74, 0.39, 0.70, 0.30, 0.69, 0.24, 0.69, 6));
                Add("Green", false, Bezier(0.39, 0.71, 0.35, 0.69, 0.31, 0.68, 0.29, 0.675, 4));
                Add("Green", false, Bezier(0.39, 0.72, 0.35, 0.74, 0.32, 0.745, 0.30, 0.745, 4));
                Add("Green", true, Bezier(0.505, 0.79, 0.64, 0.69, 0.75, 0.70, 0.79, 0.74, 10));
                Add("Green", true, Bezier(0.79, 0.74, 0.70, 0.82, 0.58, 0.82, 0.505, 0.79, 10));
                Add("Green", false, Bezier(0.51, 0.79, 0.61, 0.75, 0.70, 0.74, 0.76, 0.74, 6));
                Add("Green", false, Bezier(0.61, 0.76, 0.65, 0.74, 0.69, 0.73, 0.71, 0.725, 4));
                Add("Green", false, Bezier(0.61, 0.77, 0.65, 0.79, 0.68, 0.795, 0.70, 0.795, 4));

                // Double ring of sculpted botanical Bézier petals with central shading veins
                for (int layer = 0; layer < 2; layer++)
                {
                    int n = 8;
                    double len = layer == 0 ? 0.295 : 0.245;
                    double off = layer == 0 ? 0.0 : Math.PI / n;
                    string pCol = layer == 0 ? (overrideCol.Length > 0 ? overrideCol : "Red") : "Orange";
                    for (int i = 0; i < n; i++)
                    {
                        double a = off + i * 2 * Math.PI / n;
                        double nx = -Math.Sin(a), ny = Math.Cos(a);
                        double b0x = 0.50 + 0.095 * Math.Cos(a), b0y = 0.36 + 0.095 * Math.Sin(a);
                        double tipX = 0.50 + len * Math.Cos(a), tipY = 0.36 + len * Math.Sin(a);
                        double m1x = 0.50 + (len * 0.70) * Math.Cos(a) + 0.072 * nx, m1y = 0.36 + (len * 0.70) * Math.Sin(a) + 0.072 * ny;
                        double m2x = 0.50 + (len * 0.70) * Math.Cos(a) - 0.072 * nx, m2y = 0.36 + (len * 0.70) * Math.Sin(a) - 0.072 * ny;
                        Add(pCol, layer == 0, [
                            .. Bezier(b0x + 0.022 * nx, b0y + 0.022 * ny, m1x, m1y, tipX + 0.042 * nx, tipY + 0.042 * ny, tipX, tipY, 8),
                            .. Bezier(tipX, tipY, tipX - 0.042 * nx, tipY - 0.042 * ny, m2x, m2y, b0x - 0.022 * nx, b0y - 0.022 * ny, 8)
                        ]);
                        Add("Dark red", false, Map(0.50 + 0.115 * Math.Cos(a), 0.36 + 0.115 * Math.Sin(a)),
                            Map(0.50 + (len * 0.80) * Math.Cos(a), 0.36 + (len * 0.80) * Math.Sin(a)));
                    }
                }
                Add("Gold", true, Ellipse(0.50, 0.36, 0.096, 0.096, 22));
                for (int i = 0; i < 18; i++)
                {
                    double a = i * 2.39996, d = Math.Sqrt(i / 18.0) * 0.074;
                    Add("Brown", false, Ellipse(0.50 + Math.Cos(a) * d, 0.36 + Math.Sin(a) * d, 0.007, 0.007, 6));
                }
                break;
            }

            case "tree":
                Add("Green", false, Bezier(0.05, 0.86, 0.30, 0.82, 0.70, 0.82, 0.95, 0.86, 12));
                DrawArtistTree(0.50, 0.86, 0.76);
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
                    Add("Black", false, [
                        .. Bezier(bx + side * 0.008, 0.44, 0.50 + side * 0.17, 0.18, 0.50 + side * 0.37, 0.24, 0.50 + side * 0.32, 0.44, 10),
                        .. Bezier(0.50 + side * 0.32, 0.44, 0.50 + side * 0.22, 0.50, 0.50 + side * 0.11, 0.49, bx + side * 0.008, 0.48, 8)
                    ]);
                    AddMain("Orange", true, [
                        .. Bezier(bx, 0.52, 0.50 + side * 0.26, 0.50, 0.50 + side * 0.32, 0.82, 0.50 + side * 0.09, 0.80, 13),
                        .. Bezier(0.50 + side * 0.09, 0.80, 0.50 + side * 0.04, 0.72, bx, 0.62, bx, 0.52, 8)
                    ]);
                    Add("Black", false, Map(bx, 0.46), Map(0.50 + side * 0.30, 0.30));
                    Add("Black", false, Map(bx, 0.47), Map(0.50 + side * 0.32, 0.41));
                    Add("Black", false, Map(bx, 0.56), Map(0.50 + side * 0.22, 0.70));
                    Add("Yellow", false, Ellipse(0.50 + side * 0.24, 0.39, 0.022, 0.022, 8));
                    Add("Yellow", false, Ellipse(0.50 + side * 0.15, 0.71, 0.020, 0.020, 8));
                }
                break;
            }

            case "mountain":
                DrawArtistCloud(0.20, 0.16, 0.18, 0.082);
                DrawArtistCloud(0.80, 0.18, 0.17, 0.078);
                // Sun clearly in open sky above valley saddle!
                Add("Orange", true, Ellipse(0.39, 0.18, 0.048, 0.074, 18));
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    Add("Gold", false, Map(0.39 + 0.062 * Math.Cos(a), 0.18 + 0.096 * Math.Sin(a)),
                        Map(0.39 + 0.094 * Math.Cos(a), 0.18 + 0.145 * Math.Sin(a)));
                }
                // Left peak (snow ridge + shading)
                Add("Brown", true, Poly((0.02, 0.58), (0.14, 0.41), (0.25, 0.24), (0.37, 0.42), (0.46, 0.58)));
                Add("Blue-gray", false, Poly((0.185, 0.35), (0.22, 0.385), (0.25, 0.335), (0.285, 0.385), (0.32, 0.35)));
                Hatch("Gray", 0.27, 0.29, 0.43, 0.55, 8, -0.022, 0.036);
                // Right peak (begins cleanly after left peak ridge!)
                Add("Brown", true, Poly((0.40, 0.46), (0.56, 0.16), (0.71, 0.36), (0.87, 0.58)));
                Add("Blue-gray", false, Poly((0.48, 0.31), (0.52, 0.35), (0.56, 0.30), (0.61, 0.35), (0.66, 0.30)));
                Hatch("Gray", 0.57, 0.21, 0.81, 0.54, 12, -0.028, 0.042);
                Hatch("Black", 0.59, 0.34, 0.72, 0.54, 6, 0.024, 0.016);
                // Calm lake with centered horizontal ripples growing wider toward viewer (no diagonal staircase!)
                Add("Turquoise", true, Map(0.02, 0.59), Map(0.98, 0.59));
                for (int i = 0; i < 8; i++)
                {
                    double t = i / 7.0;
                    double ry = 0.625 + t * t * 0.27;
                    double rx = 0.44 + Math.Sin(i * 1.9) * 0.08;
                    double halfW = 0.04 + t * 0.20;
                    Add(i < 3 ? "Gold" : (i % 2 == 0 ? "Light turquoise" : "Indigo"), false,
                        Bezier(rx - halfW, ry, rx - halfW * 0.3, ry - 0.004, rx + halfW * 0.3, ry + 0.004, rx + halfW, ry, 6));
                }
                break;

            case "cat":
                AddMain("Orange", true, Bezier(0.22, 0.50, 0.22, 0.22, 0.78, 0.22, 0.78, 0.50, 18));
                AddMain("Orange", true, Bezier(0.78, 0.50, 0.78, 0.82, 0.22, 0.82, 0.22, 0.50, 18));
                AddMain("Orange", true, Poly((0.28, 0.34), (0.24, 0.12), (0.42, 0.24)));
                AddMain("Orange", true, Poly((0.72, 0.34), (0.76, 0.12), (0.58, 0.24)));
                Add("Red", false, Poly((0.30, 0.31), (0.27, 0.18), (0.39, 0.25)));
                Add("Red", false, Poly((0.70, 0.31), (0.73, 0.18), (0.61, 0.25)));
                Hatch("Brown", 0.44, 0.27, 0.56, 0.27, 4, 0, 0.068);
                CurvedHatch("Brown", 0.25, 0.46, 0.25, 0.60, 3, 0.08, 0.01, 0, 0.005);
                CurvedHatch("Brown", 0.75, 0.46, 0.75, 0.60, 3, -0.08, 0.01, 0, 0.005);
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
                Hatch("Turquoise", 0.36, 0.34, 0.36, 0.66, 3, 0.18, 0);
                CurvedHatch("Dark red", 0.44, 0.38, 0.60, 0.58, 5, 0.025, 0.04, 0.004, 0.002); // Scales texture
                Add("Black", true, Ellipse(0.28, 0.45, 0.032, 0.032, 10));
                Add("Turquoise", false, Ellipse(0.10, 0.32, 0.028, 0.028, 10));
                Add("Turquoise", false, Ellipse(0.08, 0.22, 0.018, 0.018, 8));
                break;

            case "bird":
                Add("Brown", true, Bezier(0.08, 0.72, 0.36, 0.66, 0.66, 0.72, 0.92, 0.62, 14));
                AddMain("Indigo", true, Ellipse(0.50, 0.50, 0.19, 0.13, 18));
                AddMain("Indigo", true, Ellipse(0.32, 0.34, 0.10, 0.10, 14));
                Add("Turquoise", true, Arc(0.54, 0.48, 0.14, 0.09, 10, 175, 10));
                CurvedHatch("Black", 0.45, 0.47, 0.63, 0.48, 7, 0.032, 0.048, 0.004, -0.002); // Feather layering
                AddMain("Indigo", true, Poly((0.67, 0.52), (0.88, 0.62), (0.83, 0.48)));
                Add("Gold", true, Poly((0.23, 0.33), (0.12, 0.37), (0.24, 0.40)));
                Add("Black", true, Ellipse(0.29, 0.32, 0.018, 0.018, 8));
                break;

            case "boat":
                Add("Orange", true, Arc(0.24, 0.46, 0.06, 0.09, 180, 360, 14));
                Add("Turquoise", true, Map(0.04, 0.70), Map(0.96, 0.70));
                Hatch("Indigo", 0.10, 0.76, 0.90, 0.90, 12, 0.08, 0);
                AddMain("Brown", true, Poly((0.26, 0.68), (0.78, 0.68), (0.70, 0.80), (0.34, 0.80), (0.26, 0.68)));
                Hatch("Black", 0.32, 0.72, 0.72, 0.72, 2, 0, 0.04);
                Add("Brown", true, Map(0.52, 0.68), Map(0.52, 0.20));
                Add("Gold", true, Bezier(0.52, 0.22, 0.38, 0.36, 0.33, 0.50, 0.30, 0.62, 10));
                Add("Gold", true, Map(0.30, 0.62), Map(0.52, 0.62));
                Add("Orange", true, Bezier(0.54, 0.27, 0.65, 0.40, 0.71, 0.51, 0.74, 0.62, 10));
                Add("Orange", true, Map(0.74, 0.62), Map(0.54, 0.62));
                break;

            case "rocket":
                Add("Gray", true, Bezier(0.50, 0.12, 0.34, 0.32, 0.35, 0.56, 0.39, 0.72, 16));
                Add("Gray", true, Bezier(0.50, 0.12, 0.66, 0.32, 0.65, 0.56, 0.61, 0.72, 16));
                Add("Gray", true, Map(0.39, 0.72), Map(0.61, 0.72));
                CurvedHatch("Black", 0.53, 0.24, 0.57, 0.69, 8, 0.055, 0.015, 0.004, 0.002);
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
                CurvedHatch("Dark red", 0.58, 0.36, 0.69, 0.72, 9, 0.048, 0.042, 0.008, -0.005);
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
                Hatch("Orange", 0.44, 0.42, 0.58, 0.58, 5, -0.04, 0.04);
                break;

            case "heart":
                AddMain("Red", true, BuildHeart(Map));
                CurvedHatch("Dark red", 0.56, 0.34, 0.68, 0.58, 7, 0.032, 0.042, 0.004, -0.002);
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
                CurvedHatch("Blue-gray", 0.56, 0.36, 0.72, 0.66, 8, -0.04, 0.04, 0.004, 0.002);
                break;

            case "square":
                AddMain("Indigo", true, Poly((0.22, 0.22), (0.78, 0.22), (0.78, 0.78), (0.22, 0.78), (0.22, 0.22)));
                Hatch("Blue-gray", 0.58, 0.26, 0.74, 0.74, 7, -0.06, 0.03);
                break;

            case "rectangle":
                AddMain("Indigo", true, Poly((0.14, 0.28), (0.86, 0.28), (0.86, 0.72), (0.14, 0.72), (0.14, 0.28)));
                Hatch("Blue-gray", 0.66, 0.32, 0.82, 0.68, 7, -0.06, 0.03);
                break;

            case "triangle":
                AddMain("Indigo", true, Poly((0.50, 0.16), (0.84, 0.82), (0.16, 0.82), (0.50, 0.16)));
                Hatch("Blue-gray", 0.52, 0.30, 0.76, 0.78, 8, -0.05, 0.03);
                break;

            default:
                AddMain("Black", true, Poly((0.25, 0.25), (0.75, 0.25), (0.75, 0.75), (0.25, 0.75), (0.25, 0.25)));
                break;
        }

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

        // Single UIA scan caching MS Paint's real Pencil, Brush, and color swatch buttons.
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
