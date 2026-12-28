using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Dot.Skydive.Drawing;

public partial class DrawingView : UserControl
{
    private enum ReviewKind { None, Replace, Open, Svg, Png, Mermaid }
    private sealed record Snapshot(Diagram Scene, int? Selection);
    private readonly List<Snapshot> undo = [], redo = [];
    private Snapshot current = new(Diagram.Empty, null);
    private Action<string> audit = _ => { };
    private bool linking, writing;
    private ReviewKind review;
    private Diagram? replacement;
    internal Diagram Scene => current.Scene;
    internal bool Reviewing => review != ReviewKind.None;
    private Node? Selected => Scene.Nodes.FirstOrDefault(n => n.Id == current.Selection);

    public DrawingView()
    {
        InitializeComponent();
        Board.Selecting += Select;
        Board.Moved += next => Commit(next, current.Selection, "Moved shape");
        Board.Zoomed += value => ZoomLabel.Content = value == 100 ? "Fit" : $"{value}%";
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelReview(); };
        Display();
        ShowTab(0);
    }

    internal void Initialize(Action<string> audit) => this.audit = audit;
    internal static bool IsDrawingRequest(string text) => DrawingIntent.Launch(text);

    private void Display()
    {
        UndoButton.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = redo.Count > 0;
        Welcome.Visibility = Scene.Nodes.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Board.Display(Scene, current.Selection);
    }

    private string Message(string value) => Status.Text = value;

    private string Commit(Diagram next, int? selected, string action)
    {
        if (undo.Count >= 40) undo.RemoveAt(0);
        undo.Add(current);
        redo.Clear();
        current = new(next, selected);
        linking = false;
        Display();
        audit("Skydive drawing · " + action);
        return Message($"{action}. {Scene.Nodes.Length} shapes · {Scene.Links.Length} links");
    }

    private string Undo(bool forward)
    {
        var (from, to) = forward ? (redo, undo) : (undo, redo);
        if (from.Count == 0) return Message("No further edits in this direction.");
        to.Add(current);
        current = from[^1];
        from.RemoveAt(from.Count - 1);
        linking = false;
        Display();
        audit(forward ? "Skydive drawing · redo" : "Skydive drawing · undo");
        return Message(forward ? "Edit restored." : "Edit undone.");
    }

    private bool Select(int? id)
    {
        if (linking && id.HasValue && current.Selection.HasValue)
        {
            linking = false;
            Connect(current.Selection.Value, id.Value);
            return true;
        }
        linking = false;
        current = current with { Selection = id };
        Display();
        Message(Selected is { } n ? $"Selected {n.Label} · {n.Color}. Drag to move." : "Drag the background to pan when zoomed.");
        return false;
    }

    private string Connect(int from, int to)
    {
        if (from == to) return Message("Choose two different shapes.");
        var edge = new Link(from, to);
        if (Scene.Links.Contains(edge)) return Message("This link is already present.");
        if (Scene.Links.Length >= Diagram.LinkLimit) return Message("Link limit reached.");
        return Commit(Scene with { Links = [..Scene.Links, edge] }, to, "Connected shapes");
    }

    private string Replace(Diagram next)
    {
        if (Scene.Nodes.Length > 0)
        {
            replacement = next;
            return ShowReview(ReviewKind.Replace, "Replace drawing?",
                $"Replace {Scene.Nodes.Length} shapes and {Scene.Links.Length} links with {next.Nodes.Length} shapes and {next.Links.Length} links. You can undo this edit.");
        }
        Board.Zoom(0);
        return Commit(next, next.Nodes.FirstOrDefault()?.Id, "Created drawing");
    }

    // Only directly entered text and final user utterances are routed here.
    // Unknown instructions, app commands and voice approvals never leave this canvas.
    internal string ApplyCommand(string text)
    {
        if (Reviewing || writing) return "Finish or cancel the drawing review first.";
        if (text.Length > 300) return Message("Use a shorter drawing request.");
        string s = DrawingIntent.Clean(text);
        if (s.Length == 0) return Status.Text;
        switch (s)
        {
            case "undo": case "முந்தைய நிலை": return Undo(false);
            case "redo": return Undo(true);
            case "zoom in": case "zoom out": case "fit": case "reset zoom":
                Board.Zoom(s == "zoom in" ? 1.25 : s == "zoom out" ? .8 : 0);
                return Message("View adjusted.");
            case "new": case "clear canvas": return Replace(Diagram.Empty);
            case "open svg": return ShowReview(ReviewKind.Open, "Open Skydive SVG",
                "Load a local SVG saved by Skydive. This replaces the drawing on the canvas. Undo restores it.");
            case "mermaid": case "show mermaid": case "generate mermaid":
                if (Scene.Nodes.Length == 0) return Message("Draw something first.");
                return ShowReview(ReviewKind.Mermaid, "Mermaid", "Select the text and press Ctrl+C to copy.");
        }

        if (Regex.IsMatch(s, @"^(?:save|export)\b|(?:save (?:பண்ணு|pannu)|சேமி|சேமிக்கவும்)$"))
        {
            if (Scene.Nodes.Length == 0) return Message("Draw something first.");
            bool png = s.Contains("png");
            return ShowReview(png ? ReviewKind.Png : ReviewKind.Svg, png ? "Export PNG" : "Save editable SVG",
                $"Create a new {(png ? "PNG image" : "SVG drawing")} with {Scene.Nodes.Length} shapes and {Scene.Links.Length} links, including labels. Existing files stay untouched.");
        }

        if (s.StartsWith("rename ", StringComparison.Ordinal) || s.StartsWith("name ", StringComparison.Ordinal))
        {
            if (Selected == null) return Message("Select a shape to name.");
            string label = Regex.Replace(text.Trim(), @"^(?:rename|name)\s+", "", RegexOptions.IgnoreCase);
            if (label.Length == 0 || !Diagram.ValidLabel(label)) return Message("Use a short plain label of up to 36 characters.");
            return Commit(Scene.Change(Selected with { Label = label }), Selected.Id, "Renamed shape");
        }

        bool request = IsDrawingRequest(s);
        string raw = text.Trim().TrimEnd('!', '.', '?', '。');
        if (request && (s.Contains("->") || s.Contains('→')))
        {
            string path = Regex.Replace(raw, @"^(?:(?:skydive|dot)[, ]+)?(?:please )?(?:draw|sketch|generate|create|make)\s+(?:(?:a |an )?(?:flow ?chart|network diagram|diagram)\s*[: ]\s*)?", "", RegexOptions.IgnoreCase);
            string[] labels = Regex.Split(path, @"\s*(?:->|→)\s*");
            if (labels.Length is < 2 or > 6 || labels.Any(label => label.Length == 0 || !Diagram.ValidLabel(label)))
                return Message("Use two to six short names, like “draw Client → API → Database”.");
            return Replace(Diagram.Chain(labels));
        }
        if (request && DrawingIntent.Template(s) is { } key)
        {
            var template = Diagram.Template(key);
            var topic = Regex.Match(raw, @"mind ?map (?:of|about|for|on) (.+)$", RegexOptions.IgnoreCase);
            if (key == "mind" && topic.Success && Diagram.ValidLabel(topic.Groups[1].Value))
                template = template.Change(template.Nodes[0] with { Label = topic.Groups[1].Value });
            return Replace(template);
        }

        if (DrawingIntent.Shape(s) is { } kind && (request || s.StartsWith("add ", StringComparison.Ordinal) ||
            s.EndsWith(" சேர்", StringComparison.Ordinal) || s.EndsWith(" add pannu", StringComparison.Ordinal)))
        {
            if (Scene.Nodes.Length >= Diagram.NodeLimit) return Message("Shape limit reached.");
            var name = Regex.Match(raw, @"\b(?:named|called|labelled|labeled) (.+)$", RegexOptions.IgnoreCase);
            string label = name.Success ? name.Groups[1].Value : kind.ToString();
            if (!Diagram.ValidLabel(label)) return Message("Use a short plain label of up to 36 characters.");
            var added = Scene.Add(kind, label);
            var node = added.Nodes[^1];
            if (DrawingIntent.Color(s) is string ink) added = added.Change(node with { Color = ink });
            return Commit(added, node.Id, "Added shape");
        }

        if (s.StartsWith("select ", StringComparison.Ordinal))
        {
            var matches = Scene.Nodes.Where(n => n.Label.Equals(s[7..], StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return Message("Tap the shape to select it.");
            Select(matches[0].Id);
            return Status.Text;
        }

        var pair = Regex.Match(s, @"^(?:connect|link|join) (.+?) (?:to|and|with) (.+)$");
        if (!pair.Success) pair = Regex.Match(s, @"^(.+?)[ -]?(?:க்கும்|kum) (.+?)[ -]?(?:க்கும்|kum) (?:connection|link|இணைப்பு) (?:கொடு|kodu|pannu)$");
        if (pair.Success)
        {
            Node? Match(int group)
            {
                string label = pair.Groups[group].Value.Trim().TrimEnd('-');
                var nodes = Scene.Nodes.Where(n => n.Label.Equals(label, StringComparison.OrdinalIgnoreCase)).ToArray();
                return nodes.Length == 1 ? nodes[0] : null;
            }
            if (Match(1) is { } first && Match(2) is { } second) return Connect(first.Id, second.Id);
            return Message("Select one shape, press Link and tap the other.");
        }

        var selected = Selected;
        if (selected == null) return Message("Choose a template or select a shape first.");
        if (s is "link" or "connect")
        {
            linking = true;
            return Message("Tap another shape to connect or tap the background to cancel.");
        }
        if (s is "remove" or "remove shape" or "delete shape")
        {
            var next = Scene.Remove(selected.Id);
            replacement = next;
            return ShowReview(ReviewKind.Replace, "Remove shape?",
                $"Remove the selected {selected.Kind} and {Scene.Links.Length - next.Links.Length} attached links. You can undo this edit.");
        }
        if (Regex.IsMatch(s, @"bigger|larger|enlarge|perusaakku|perusakku|perusa pannu|பெருசாக்கு|பெரிதாக்கு|smaller|shrink|chinna|சின்னதாக்கு|சிறிதாக்கு"))
        {
            var smaller = Regex.IsMatch(s, @"smaller|shrink|chinna|சின்னதாக்கு|சிறிதாக்கு");
            var resized = selected.Resize(smaller ? .8 : 1.25);
            if (resized == selected) return Message("Size limit reached.");
            return Commit(Scene.Change(resized), selected.Id, "Resized shape");
        }
        var color = DrawingIntent.Color(s);
        if (s == "color")
        {
            var palette = Diagram.Palette.Keys.ToList();
            color = palette[(palette.IndexOf(selected.Color) + 1) % palette.Count];
        }
        if (color != null && (s == color || Regex.IsMatch(s, @"colou?r|make|change|paint|மாத்து|நிறம்|மாற்று|maathu|mathu")))
            return Commit(Scene.Change(selected with { Color = color }), selected.Id, "Changed color");

        return Message("Try “add a circle”, “rename Server” or “make it bigger”.");
    }

    private string ShowReview(ReviewKind kind, string title, string body)
    {
        review = kind;
        audit("Skydive drawing · review " + kind);
        bool file = kind is ReviewKind.Open or ReviewKind.Png or ReviewKind.Svg;
        ReviewTitle.Text = title;
        ReviewText.Text = body;
        Problem.Text = "";
        PathField.Visibility = file ? Visibility.Visible : Visibility.Collapsed;
        PathField.Text = kind is ReviewKind.Png or ReviewKind.Svg
            ? Path.Combine(AppContext.BaseDirectory, $"Skydive-{DateTime.Now:yyyyMMdd-HHmmss}.{(kind == ReviewKind.Svg ? "svg" : "png")}") : "";
        MermaidText.Visibility = kind == ReviewKind.Mermaid ? Visibility.Visible : Visibility.Collapsed;
        MermaidText.Text = kind == ReviewKind.Mermaid ? DiagramFile.Mermaid(Scene) : "";
        Approve.Visibility = kind == ReviewKind.Mermaid ? Visibility.Collapsed : Visibility.Visible;
        Cancel.Content = kind == ReviewKind.Mermaid ? "Close" : "Cancel";
        Editor.IsEnabled = false;
        Review.Visibility = Visibility.Visible;
        Cancel.Focus();
        return title;
    }

    internal void CancelReview()
    {
        if (!Reviewing || writing) return;
        audit("Skydive drawing · review closed");
        review = ReviewKind.None;
        replacement = null;
        Review.Visibility = Visibility.Collapsed;
        Editor.IsEnabled = true;
        MermaidText.Clear();
        PathField.Clear();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => CancelReview();

    private async void ApproveClick(object sender, RoutedEventArgs e)
    {
        if (writing || !Reviewing || review == ReviewKind.Mermaid) return;
        if (review == ReviewKind.Replace && replacement != null)
        {
            var next = replacement;
            CancelReview();
            Board.Zoom(0);
            Commit(next, next.Nodes.FirstOrDefault()?.Id, "Updated drawing");
            return;
        }

        var path = PathField.Text.Trim();
        var action = review;
        bool read = action == ReviewKind.Open;
        writing = true;
        Review.IsEnabled = false;
        try
        {
            audit("Skydive drawing · approved " + action);
            string ext = action == ReviewKind.Png ? ".png" : ".svg";
            DiagramFile.ValidatePath(path, ext);
            var data = read ? null : action == ReviewKind.Png ? DiagramFile.Png(Scene) : DiagramFile.Svg(Scene);
            var imported = await Task.Run(() =>
            {
                DiagramFile.CheckLocation(path, ext, read);
                if (read)
                {
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (input.Length is 0 or > 262144) throw new InvalidDataException();
                    var bytes = new byte[input.Length];
                    input.ReadExactly(bytes);
                    return DiagramFile.Read(bytes);
                }
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(data!);
                return null;
            });
            if (imported != null)
            {
                Board.Zoom(0);
                Commit(imported, imported.Nodes.First().Id, "Opened SVG");
            }
            else
            {
                audit("Skydive drawing · saved " + action);
                Message($"Saved {Path.GetFileName(path)}.");
            }
            writing = false;
            CancelReview();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException
            or System.Xml.XmlException or InvalidOperationException or NotSupportedException)
        {
            audit("Skydive drawing · file operation failed");
            Problem.Text = read ? "Choose a local Skydive SVG on D:." : "Choose an unused filename in an existing local folder on D:.";
        }
        finally
        {
            writing = false;
            Review.IsEnabled = true;
            if (!IsVisible) CancelReview();
        }
    }

    private void ShowTab(int index)
    {
        UIElement[] panels = [Templates, Shapes, Styles, Files];
        for (int i = 0; i < panels.Length; i++)
        {
            panels[i].Visibility = index == i ? Visibility.Visible : Visibility.Collapsed;
            var tab = (Button)Tabs.Children[i];
            tab.SetResourceReference(BackgroundProperty, index == i ? "Selected" : "Sunken");
            tab.SetResourceReference(ForegroundProperty, index == i ? "Accent" : "Secondary");
        }
    }

    private void Tab(object sender, RoutedEventArgs e) => ShowTab(int.Parse((string)((Button)sender).Tag));
    private void Edit(object sender, RoutedEventArgs e) => ApplyCommand((string)((Button)sender).Tag);
    private void Rename(object sender, RoutedEventArgs e)
    {
        if (Selected == null) { Message("Select a shape first."); return; }
        Input.Text = "rename " + Selected.Label;
        Input.Focus();
        Input.Select(7, Selected.Label.Length);
    }

    private void Submit(object sender, RoutedEventArgs e)
    {
        var command = Input.Text;
        Input.Clear();
        ApplyCommand(command);
    }

    private void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Submit(sender, e);
    }

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (Reviewing && e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelReview();
        }
        if (Reviewing || Keyboard.Modifiers != ModifierKeys.Control || e.Key is not (Key.Z or Key.Y)) return;
        e.Handled = true;
        Undo(e.Key == Key.Y);
    }
}
