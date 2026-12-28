using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using static System.FormattableString;

namespace Dot.Skydive.Drawing;

/// <summary>Shared geometry for WPF, PNG and standalone SVG. Imported files never enter a browser.</summary>
internal static class DiagramFile
{
    private static readonly XNamespace SvgNs = "http://www.w3.org/2000/svg";
    private const string Surface = "#101A27", Edge = "#86AACD", Label = "#F0F6FF";

    private static string Outline(Node n)
    {
        var rect = n.Bounds;
        double l = rect.Left, r = rect.Right, t = rect.Top, b = rect.Bottom;
        double x = n.X, y = n.Y, rx = n.Width / 2d, ry = n.Height / 2d;
        return n.Kind switch
        {
            Figure.Decision => Invariant($"M{x},{t} L{r},{y} {x},{b} {l},{y}Z"),
            Figure.Circle => Invariant($"M{l},{y} A{rx},{ry} 0 1 1 {r},{y} A{rx},{ry} 0 1 1 {l},{y}Z"),
            Figure.Triangle => Invariant($"M{x},{t} L{r},{b} {l},{b}Z"),
            Figure.Storage => Invariant($"M{l},{t+11} A{rx},11 0 0 1 {r},{t+11} V{b-11} A{rx},11 0 0 1 {l},{b-11}Z M{l},{t+11} A{rx},11 0 0 0 {r},{t+11}"),
            _ => Invariant($"M{l+13},{t} H{r-13} Q{r},{t} {r},{t+13} V{b-13} Q{r},{b} {r-13},{b} H{l+13} Q{l},{b} {l},{b-13} V{t+13} Q{l},{t} {l+13},{t}Z")
        };
    }

    private static double BorderDistance(Node n, Vector direction)
    {
        double x = Math.Abs(direction.X * 2 / n.Width), y = Math.Abs(direction.Y * 2 / n.Height);
        return n.Kind switch
        {
            Figure.Circle => 1 / Math.Sqrt(x*x + y*y),
            Figure.Decision => 1 / (x + y),
            Figure.Triangle => 1 / Math.Max(y, 2*x - direction.Y * 2 / n.Height),
            _ => 1 / Math.Max(x, y)
        };
    }

    private static string Arrow(Diagram scene, Link link)
    {
        var from = scene.Nodes.First(n => n.Id == link.From);
        var to = scene.Nodes.First(n => n.Id == link.To);
        var unit = new Vector(to.X - from.X, to.Y - from.Y);
        if (unit.Length < 1) return "";
        unit.Normalize();
        var side = new Vector(-unit.Y, unit.X);
        var offset = scene.Links.Any(e => e.From == link.To && e.To == link.From) ? side * 10 : default;
        var start = new Point(from.X, from.Y) + unit * BorderDistance(from, unit) + offset;
        var end = new Point(to.X, to.Y) - unit * (BorderDistance(to, -unit) + 6) + offset;
        var a = end - unit * 13 + side * 8;
        var b = end - unit * 13 - side * 8;
        return Invariant($"M{start.X:F2},{start.Y:F2} L{end.X:F2},{end.Y:F2} M{a.X:F2},{a.Y:F2} L{end.X:F2},{end.Y:F2} {b.X:F2},{b.Y:F2}");
    }

    private static SolidColorBrush Brush(string hex, double opacity = 1, bool darken = false)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        // Keep each hue while giving pastel outlines sufficient contrast on white.
        if (darken) c = Color.FromRgb((byte)(c.R * .53), (byte)(c.G * .53), (byte)(c.B * .53));
        var brush = new SolidColorBrush(c) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static int LabelSize(Node n)
    {
        double space = n.Kind is Figure.Decision or Figure.Triangle ? .55 : .83;
        return Math.Clamp((int)(n.Width * space / Math.Max(1, n.Label.Length * .55)), 8, Math.Min(28, n.Height / 2));
    }

    // Interactive colors are supplied by the board. PNG and SVG keep their original
    // background, labels and node colors regardless of the active application theme.
    internal static void Draw(DrawingContext dc, Diagram scene, int? selected = null,
        SolidColorBrush? paper = null, SolidColorBrush? lettering = null, SolidColorBrush? connector = null)
    {
        paper ??= Brush(Surface);
        lettering ??= Brush(Label);
        var bg = paper.Color;
        bool lightPaper = .2126 * bg.ScR + .7152 * bg.ScG + .0722 * bg.ScB > .5;
        dc.DrawRectangle(paper, null, new Rect(0, 0, Diagram.Width, Diagram.Height));
        var edge = new Pen(connector ?? Brush(Edge), 4);
        foreach (var link in scene.Links)
            dc.DrawGeometry(null, edge, Geometry.Parse(Arrow(scene, link)));
        foreach (var n in scene.Nodes)
        {
            var color = Diagram.Palette[n.Color];
            var outline = Geometry.Parse(Outline(n));
            dc.DrawGeometry(paper, null, outline);
            var stroke = Brush(color, darken: lightPaper);
            dc.DrawGeometry(Brush(color, 0.18), new Pen(stroke, 3), outline);
            if (n.Id == selected)
            {
                Rect frame = n.Bounds;
                frame.Inflate(8, 8);
                dc.DrawRoundedRectangle(null, new Pen(lettering, 2) { DashStyle = DashStyles.Dash }, frame, 8, 8);
            }
            if (n.Label.Length == 0) continue;
            var text = new FormattedText(n.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                LabelSize(n), lettering, 1);
            var scale = Math.Min(1, (n.Width - 14) / Math.Max(text.Width, 1));
            dc.PushTransform(new ScaleTransform(scale, scale, n.X, n.Y));
            dc.DrawText(text, new Point(n.X - text.Width / 2, n.Y - text.Height / 2 + (n.Kind == Figure.Triangle ? n.Height * .16 : 0)));
            dc.Pop();
        }
    }

    internal static byte[] Png(Diagram scene)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(2, 2));
            Draw(dc, scene);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(2 * Diagram.Width, 2 * Diagram.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    internal static byte[] Svg(Diagram scene)
    {
        var root = new XElement(SvgNs + "svg", new XAttribute("viewBox", $"0 0 {Diagram.Width} {Diagram.Height}"),
            new XAttribute("data-skydive", "1"),
            new XElement(SvgNs + "rect", new XAttribute("width", "100%"), new XAttribute("height", "100%"), new XAttribute("fill", Surface)));
        foreach (var e in scene.Links)
            root.Add(new XElement(SvgNs + "path", new XAttribute("data-from", e.From), new XAttribute("data-to", e.To),
                new XAttribute("d", Arrow(scene, e)), new XAttribute("fill", "none"), new XAttribute("stroke", Edge), new XAttribute("stroke-width", 4)));
        foreach (var n in scene.Nodes)
        {
            var color = Diagram.Palette[n.Color];
            root.Add(new XElement(SvgNs + "g",
                new XAttribute("id", $"shape-{n.Id}"), new XAttribute("data-id", n.Id), new XAttribute("data-kind", n.Kind),
                new XAttribute("data-x", n.X), new XAttribute("data-y", n.Y), new XAttribute("data-width", n.Width),
                new XAttribute("data-height", n.Height), new XAttribute("data-color", n.Color),
                new XElement(SvgNs + "path", new XAttribute("d", Outline(n)), new XAttribute("fill", Surface)),
                new XElement(SvgNs + "path", new XAttribute("d", Outline(n)), new XAttribute("stroke-width", 3),
                    new XAttribute("stroke", color), new XAttribute("fill", color), new XAttribute("fill-opacity", "0.18")),
                new XElement(SvgNs + "text", new XAttribute("x", n.X), new XAttribute("y", n.Y + (n.Kind == Figure.Triangle ? n.Height * .16 : 0)),
                    new XAttribute("text-anchor", "middle"), new XAttribute("dominant-baseline", "central"), new XAttribute("fill", Label),
                    new XAttribute("font-family", "Segoe UI, sans-serif"), new XAttribute("font-weight", 600),
                    new XAttribute("font-size", LabelSize(n)), n.Label)));
        }
        return Encoding.UTF8.GetBytes(root.ToString());
    }

    // Only our bounded, typed shape metadata is reconstructed. Never execute or render
    // SVG paths, style, scripts, elements or external references from an imported document.
    internal static Diagram Read(byte[] bytes)
    {
        static InvalidDataException Invalid() => new("Choose an editable SVG exported by Skydive.");
        if (bytes.Length is 0 or > 262144) throw Invalid();
        using var input = new MemoryStream(bytes, false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 262144
        });
        static int Number(XElement element, string key) =>
            int.TryParse((string?)element.Attribute("data-" + key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw Invalid();
        var root = XElement.Load(reader);
        if (root.Name != SvgNs + "svg" || (string?)root.Attribute("data-skydive") != "1") throw Invalid();
        var nodes = root.Elements(SvgNs + "g").Take(Diagram.NodeLimit + 1).Select(g =>
        {
            var value = (string?)g.Attribute("data-kind");
            if (!Enum.TryParse<Figure>(value, out var kind) || kind.ToString() != value || !Enum.IsDefined(kind)) throw Invalid();
            var node = new Node(Number(g, "id"), g.Element(SvgNs + "text")?.Value ?? "", kind,
                (string?)g.Attribute("data-color") ?? "", Number(g, "x"), Number(g, "y"), Number(g, "width"), Number(g, "height"));
            if (node.Id is < 1 or > 1000000 || node.Width is < 44 or > 450 || node.Height is < 38 or > 380 ||
                !Diagram.Palette.ContainsKey(node.Color) || !Diagram.ValidLabel(node.Label) ||
                node.Move(node.X, node.Y) != node) throw Invalid();
            return node;
        }).ToArray();
        var ids = nodes.Select(n => n.Id).ToHashSet();
        if (nodes.Length is 0 or > Diagram.NodeLimit || ids.Count != nodes.Length) throw Invalid();
        var links = root.Elements(SvgNs + "path").Take(Diagram.LinkLimit + 1)
            .Select(p => new Link(Number(p, "from"), Number(p, "to"))).ToArray();
        if (links.Length > Diagram.LinkLimit || links.Distinct().Count() != links.Length ||
            links.Any(e => e.From == e.To || !ids.Contains(e.From) || !ids.Contains(e.To))) throw Invalid();
        return new(nodes, links);
    }

    internal static string Mermaid(Diagram scene)
    {
        var text = new StringBuilder("flowchart LR\n");
        foreach (var n in scene.Nodes)
        {
            var (left, right) = n.Kind switch
            {
                Figure.Decision => ("{", "}"), Figure.Circle => ("((", "))"), Figure.Storage => ("[(", ")]"),
                _ => ("[", "]")
            };
            text.AppendLine($"  N{n.Id}{left}\"{(n.Label.Length == 0 ? n.Kind.ToString() : n.Label)}\"{right}");
        }
        foreach (var l in scene.Links) text.AppendLine($"  N{l.From} --> N{l.To}");
        return text.ToString();
    }

    internal static void ValidatePath(string path, string extension)
    {
        if (path.Length is < 7 or > 250 || !char.IsAsciiLetter(path[0]) || path[1..3] != @":\" ||
            path.IndexOf('\\', 3) < 0 || path.Contains('/') || path.IndexOf(':', 2) >= 0 ||
            !Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a subfolder file path on a local drive (C: or D:) with the correct extension.");
        string full = Path.GetFullPath(path);
        string root = full[..3];
        string[] systemDirs = [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(root, "Windows"), Path.Combine(root, "Program Files"),
            Path.Combine(root, "Program Files (x86)"), Path.Combine(root, "ProgramData"),
            Path.Combine(root, "WindowsApps")
        ];
        if (systemDirs.Where(s => !string.IsNullOrEmpty(s)).Any(s =>
            (full + @"\").StartsWith(Path.TrimEndingDirectorySeparator(s) + @"\", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Diagrams cannot be stored inside Windows or program folders.");
        foreach (string part in path[3..].Split('\\'))
            if (part.Length == 0 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                throw new ArgumentException("Use ordinary file and folder names.");
    }

    internal static void CheckLocation(string path, string extension, bool read)
    {
        ValidatePath(path, extension);
        string dir = path[..3];
        if (new DriveInfo(dir).DriveType != DriveType.Fixed) throw new IOException();
        const FileAttributes unsafeLocation = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000;
        foreach (var part in Path.GetDirectoryName(path)![3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            dir = Path.Combine(dir, part);
            if ((File.GetAttributes(dir) & (unsafeLocation | FileAttributes.Directory)) != FileAttributes.Directory) throw new IOException();
        }
        if (read && ((File.GetAttributes(path) & unsafeLocation) != 0 || new FileInfo(path).Length is 0 or > 262144))
            throw new IOException();
    }
}
