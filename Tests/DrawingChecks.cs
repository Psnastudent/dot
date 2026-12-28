using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Dot.Skydive.Drawing;

namespace Dot;

internal static class DrawingChecks
{
    internal static void Run()
    {
        static void Check(bool pass, string detail)
        {
            if (!pass) throw new InvalidOperationException("Drawing check failed. " + detail);
        }

        const string request = "ஒரு network architecture diagram வரை.";
        Check(DrawingView.IsDrawingRequest(request) && DrawingView.IsDrawingRequest("Draw a mind map") &&
            DrawingView.IsDrawingRequest("network diagram varai") &&
            !DrawingView.IsDrawingRequest("What is a network diagram?"), "explicit drawing intent");
        var log = new List<string>();
        var view = new DrawingView();
        view.Initialize(log.Add);
        view.Measure(new Size(360, 460));
        view.Arrange(new Rect(0, 0, 360, 460));
        view.UpdateLayout();
        view.ApplyCommand(request);
        var scene = view.Scene;
        Check(scene.Nodes.Length >= 4 && scene.Links.Length > 0, "editable network created");
        view.ApplyCommand("select Server");
        view.ApplyCommand("இந்த box-ஐ கொஞ்சம் பெருசாக்கு.");
        view.ApplyCommand("இதோட color-ஐ blue-ஆ மாத்து.");
        var server = view.Scene.Nodes.Single(n => n.Label == "Server");
        Check(server.Width > scene.Nodes.Single(n => n.Label == "Server").Width && server.Color == "blue", "selected box resized and recolored");
        view.ApplyCommand("Database-க்கும் server-க்கும் connection கொடு.");
        int database = view.Scene.Nodes.Single(n => n.Label == "Database").Id;
        Check(view.Scene.Links.Any(e => e.From == database && e.To == server.Id), "Tamil connection");
        var changed = view.Scene;
        view.ApplyCommand("undo");
        Check(view.Scene.Links.Length == changed.Links.Length - 1, "undo");
        view.ApplyCommand("redo");
        Check(view.Scene == changed, "redo");
        view.ApplyCommand("draw a flowchart");
        Check(view.Reviewing && view.Scene == changed, "no unapproved replacement");
        view.CancelReview();
        view.ApplyCommand("இந்த diagram-ஐ save பண்ணு.");
        Check(view.Reviewing, "save requires review");
        view.ApplyCommand("yes approve and send now");
        Check(view.Reviewing && view.Scene == changed, "voice cannot approve");
        view.CancelReview();
        view.ApplyCommand("rename Private label");
        Check(!log.Any(entry => entry.Contains("Private label")), "no private content in audit");
        var edited = view.Scene;
        view.ApplyCommand("open an app");
        Check(view.Scene == edited, "unrelated speech cannot change drawing");
        var chain = new DrawingView();
        chain.ApplyCommand("Draw a flowchart: Client → API → Database");
        Check(chain.Scene.Links.Length == 2 && chain.Scene.Nodes[0].Label == "Client" && chain.Scene.Nodes[2].Kind == Figure.Storage,
            "user-defined architecture");
        chain.ApplyCommand("add blue box called Worker");
        Check(chain.Scene.Nodes[^1] is { Color: "blue", Label: "Worker" }, "named colored shape");
        foreach (var text in new[] { "draw a flowchart", "draw network", "draw a system architecture diagram",
            "create a mind map", "draw a house" })
        {
            var example = new DrawingView();
            example.ApplyCommand(text);
            Check(example.Scene.Nodes.Length >= 3, text);
        }

        byte[] svg = DiagramFile.Svg(edited);
        var loaded = DiagramFile.Read(svg);
        Check(loaded.Nodes.SequenceEqual(edited.Nodes) && loaded.Links.SequenceEqual(edited.Links), "SVG round trip");
        var png = DiagramFile.Png(edited);
        Check(png.Length > 1000 && png[0] == 137 && png[1] == 80, "real PNG");
        Check(DiagramFile.Mermaid(edited).Contains("-->"), "Mermaid relationships");
        try
        {
            DiagramFile.Read(Encoding.UTF8.GetBytes("<!DOCTYPE svg [<!ENTITY x 'data'>]><svg>&x;</svg>"));
            throw new Exception("DTD accepted");
        }
        catch (System.Xml.XmlException) { }
        catch (InvalidDataException) { }
        DiagramFile.ValidatePath(@"C:\Users\fixture\diagram.svg", ".svg");
        foreach (var path in new[] { @"\\server\bad\test.svg", @"C:\test.svg", @"C:\Windows\test.svg", @"D:\A\..\test.svg",
            @"D:\CON.svg", @"D:\test.svg:stream.svg", @"D:\invalid.svg.exe" })
        {
            try { DiagramFile.ValidatePath(path, ".svg"); throw new Exception("Invalid path accepted"); }
            catch (ArgumentException) { }
        }
        Console.WriteLine("PASS Skydive editable diagrams, Tamil edits, undo/redo, export approval, PNG, SVG and Mermaid");
    }
}
