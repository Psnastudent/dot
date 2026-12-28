using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;

namespace Dot.Skydive.Drawing;

internal enum Figure { Box, Circle, Decision, Triangle, Storage }
internal sealed record Node(int Id, string Label, Figure Kind, string Color, int X, int Y, int Width, int Height)
{
    internal Rect Bounds => new(X - Width / 2d, Y - Height / 2d, Width, Height);
    internal Node Move(double x, double y) => this with
    {
        X = (int)Math.Clamp(Math.Round(x), Math.Ceiling(Width / 2d) + 3, Diagram.Width - Math.Ceiling(Width / 2d) - 3),
        Y = (int)Math.Clamp(Math.Round(y), Math.Ceiling(Height / 2d) + 3, Diagram.Height - Math.Ceiling(Height / 2d) - 3)
    };

    internal Node Resize(double factor)
    {
        var resized = this with
        {
            Width = Math.Clamp((int)Math.Round(Width * factor), 44, 450),
            Height = Math.Clamp((int)Math.Round(Height * factor), 38, 380)
        };
        return resized.Move(X, Y);
    }
}
internal sealed record Link(int From, int To);

/// <summary>Small immutable scene snapshots keep each drag or voice edit a single undo step.</summary>
internal sealed record Diagram(Node[] Nodes, Link[] Links)
{
    internal const int Width = 840, Height = 480, NodeLimit = 48, LinkLimit = 96;
    internal static readonly Diagram Empty = new([], []);
    internal static readonly IReadOnlyDictionary<string, string> Palette = new Dictionary<string, string>
    {
        ["cyan"] = "#4FE7F7", ["blue"] = "#709FFF", ["purple"] = "#B29CFF", ["green"] = "#60E4AC",
        ["yellow"] = "#FFC872", ["red"] = "#FF838B"
    };

    internal static bool ValidLabel(string text) => text.Length <= 36 && Regex.IsMatch(text, @"\A[\p{L}\p{M}\p{N} .&()+/_-]*\z");
    internal Diagram Change(Node changed) => this with { Nodes = Nodes.Select(n => n.Id == changed.Id ? changed : n).ToArray() };
    internal Diagram Remove(int id) => new(Nodes.Where(n => n.Id != id).ToArray(),
        Links.Where(l => l.From != id && l.To != id).ToArray());

    internal Diagram Add(Figure kind, string label)
    {
        var id = Nodes.Length == 0 ? 1 : Nodes.Max(n => n.Id) + 1;
        var node = new Node(id, label, kind, "cyan", 420, 240, kind is Figure.Circle ? 102 : 146, 98);
        var slots = from y in new[] { 240, 78, 402, 160, 320 }
                    from x in new[] { 420, 225, 615, 90, 750 }
                    select node.Move(x, y);
        return this with { Nodes = [..Nodes, slots.FirstOrDefault(slot => Nodes.All(n => !slot.Bounds.IntersectsWith(n.Bounds))) ?? node] };
    }

    internal static Diagram Template(string key)
    {
        static Node Box(int id, string label, int x, int y, string color = "cyan", Figure shape = Figure.Box,
            int width = 190, int height = 92) => new(id, label, shape, color, x, y, width, height);
        return key switch
        {
            "network" => new([
                Box(1, "Clients", 128, 240, "blue", Figure.Circle),
                Box(2, "Router", 396, 240),
                Box(3, "Server", 690, 106, "purple"),
                Box(4, "Database", 690, 372, "green", Figure.Storage, height: 122),
                Box(5, "Firewall", 396, 72, "yellow")
            ], [new(1, 2), new(2, 5), new(5, 3), new(3, 4)]),
            "system" => new([
                Box(1, "Client", 120, 240), Box(2, "API", 399, 240, "blue"),
                Box(3, "Database", 700, 78, "green", Figure.Storage, height: 108),
                Box(4, "Worker", 700, 240, "purple"), Box(5, "Cache", 700, 404, "yellow")
            ], [new(1, 2), new(2, 3), new(2, 4), new(2, 5)]),
            "flow" => new([
                Box(1, "Start", 127, 240, "cyan", Figure.Circle),
                Box(2, "Ready?", 420, 240, "yellow", Figure.Decision, 242, 180),
                Box(3, "Yes / Run", 703, 97, "green"), Box(4, "No / Retry", 703, 383, "purple")
            ], [new(1, 2), new(2, 3), new(2, 4)]),
            "mind" => new([
                Box(1, "Topic", 420, 240, "cyan", Figure.Circle, 208, 140),
                Box(2, "Ideas", 140, 100, "purple"), Box(3, "People", 140, 380, "green"),
                Box(4, "Goals", 700, 100, "blue"), Box(5, "Next steps", 700, 380, "yellow")
            ], [new(1, 2), new(1, 3), new(1, 4), new(1, 5)]),
            "house" => new([
                Box(1, "", 418, 315, "blue", Figure.Box, 368, 240),
                Box(2, "", 418, 136, "purple", Figure.Triangle, 440, 172),
                Box(3, "", 418, 362, "yellow", Figure.Box, 80, 146),
                Box(4, "", 304, 300, "cyan", width: 72, height: 72),
                Box(5, "", 532, 300, "cyan", width: 72, height: 72),
                Box(6, "", 716, 115, "yellow", Figure.Circle, 114, 114)
            ], []),
            _ => Empty
        };
    }

    // A short named path can stand on its own or describe the requested topology.
    // The second row reads right-to-left so neighboring nodes stay connected.
    internal static Diagram Chain(string[] labels)
    {
        var nodes = new List<Node>();
        var links = new List<Link>();
        for (int i = 0; i < labels.Length; i++)
        {
            int x = labels.Length == 2 ? 210 + 420*i : 146 + 274*(i < 3 ? i : 5-i);
            int y = labels.Length <= 3 ? 240 : i < 3 ? 110 : 370;
            var kind = Regex.IsMatch(labels[i], @"^(db|database|storage)$", RegexOptions.IgnoreCase) ? Figure.Storage : Figure.Box;
            nodes.Add(new Node(i+1, labels[i], kind, Palette.Keys.ElementAt(i), x, y, 212, 102));
            if (i > 0) links.Add(new Link(i, i+1));
        }
        return new([..nodes], [..links]);
    }
}

internal static class DrawingIntent
{
    internal static string Clean(string input) =>
        Regex.Replace(input.Trim().TrimEnd('!', '.', '?', '。').ToLowerInvariant(), @"\s+", " ");

    internal static bool Launch(string input)
    {
        if (input.Length is 0 or > 300) return false;
        string s = Regex.Replace(Clean(input), @"^(?:skydive|dot)[, ]+", "");
        return Regex.IsMatch(s, @"^(?:please )?(?:open|start|enter) (?:the )?(?:drawing(?: mode| workspace)?|canvas)$") ||
            Regex.IsMatch(s, @"^(?:(?:please )?(?:draw|create|make|sketch|generate) .+|.+ (?:வரை|வரையவும்|வரையு|வரைங்க|வரைந்து கொடு|varai|vara[iy]u|draw pannu|varainthu kodu))$") &&
            (Template(s) != null || Shape(s) != null || s.Contains("diagram") || s.Contains("வரைபடம்") || s.Contains("->") || s.Contains('→'));
    }

    internal static string? Template(string s)
    {
        if (s.Contains("network") || s.Contains("நெட்வொர்க்") || s.Contains("பிணைய")) return "network";
        if (s.Contains("architecture") || s.Contains("system diagram") || s.Contains("கட்டமைப்பு")) return "system";
        if (s.Contains("flowchart") || s.Contains("flow chart") || s.Contains("flow diagram") || s.Contains("ஓட்டப்")) return "flow";
        if (s.Contains("mind map") || s.Contains("mindmap") || s.Contains("மன வரைபட")) return "mind";
        if (s.Contains("house") || s.Contains("வீடு") || s.Contains("வீட்டை")) return "house";
        return null;
    }

    internal static Figure? Shape(string s)
    {
        if (Regex.IsMatch(s, @"\b(box|rectangle|square)\b|பெட்டி|செவ்வகம்|சதுரம்")) return Figure.Box;
        if (Regex.IsMatch(s, @"\b(circle|oval)\b|வட்டம்")) return Figure.Circle;
        if (Regex.IsMatch(s, @"\b(diamond|decision)\b|வைரம்")) return Figure.Decision;
        if (Regex.IsMatch(s, @"\btriangle\b|முக்கோணம்")) return Figure.Triangle;
        if (Regex.IsMatch(s, @"\b(database|storage)\b|தரவுத்தளம்")) return Figure.Storage;
        return null;
    }

    internal static string? Color(string s)
    {
        foreach (var key in Diagram.Palette.Keys)
            if (Regex.IsMatch(s, $@"\b{key}\b")) return key;
        if (s.Contains("நீல")) return "blue";
        if (s.Contains("பச்சை")) return "green";
        if (s.Contains("சிவப்பு")) return "red";
        if (s.Contains("மஞ்சள்")) return "yellow";
        if (s.Contains("ஊதா")) return "purple";
        return null;
    }
}
