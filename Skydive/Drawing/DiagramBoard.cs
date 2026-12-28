using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Dot.Skydive.Drawing;

/// <summary>One retained drawing surface, repainted on interaction and appearance changes.</summary>
public sealed class DiagramBoard : FrameworkElement
{
    // A palette switch should repaint the retained drawing, even when no shapes move.
    private static DependencyProperty PaintProperty(string name) =>
        DependencyProperty.Register(name, typeof(SolidColorBrush), typeof(DiagramBoard),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty PaperProperty = PaintProperty("Paper");
    private static readonly DependencyProperty LetteringProperty = PaintProperty("Lettering");
    private static readonly DependencyProperty ConnectorProperty = PaintProperty("Connector");

    private Diagram scene = Diagram.Empty;
    private Diagram? preview;
    private Node? moving;
    private Vector pan, initialPan;
    private Point start;
    private int? selected;
    private double zoom = 1;
    private double Scale => Math.Max(.01, zoom * Math.Min(ActualWidth / Diagram.Width, ActualHeight / Diagram.Height));
    private double X => (ActualWidth - Diagram.Width * Scale) / 2 + pan.X;
    private double Y => (ActualHeight - Diagram.Height * Scale) / 2 + pan.Y;

    internal event Func<int?, bool>? Selecting;
    internal event Action<Diagram>? Moved;
    internal event Action<int>? Zoomed;

    public DiagramBoard()
    {
        SetResourceReference(PaperProperty, "Field");
        SetResourceReference(LetteringProperty, "Ink");
        SetResourceReference(ConnectorProperty, "Secondary");
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        Focusable = true;
        SizeChanged += (_, _) => Constrain();
    }

    internal void Display(Diagram drawing, int? selection)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        scene = drawing;
        selected = selection;
        InvalidateVisual();
    }

    internal void Zoom(double factor)
    {
        zoom = factor == 0 ? 1 : Math.Clamp(zoom * factor, 1, 4);
        pan = factor == 0 ? default : pan * factor;
        Constrain();
        Zoomed?.Invoke((int)Math.Round(zoom * 100));
    }

    private void Constrain()
    {
        double width = Math.Max(0, (Diagram.Width * Scale - ActualWidth) / 2);
        double height = Math.Max(0, (Diagram.Height * Scale - ActualHeight) / 2);
        pan = new Vector(Math.Clamp(pan.X, -width, width), Math.Clamp(pan.Y, -height, height));
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size size) =>
        new(double.IsInfinity(size.Width) ? 330 : Math.Min(330, size.Width), double.IsInfinity(size.Height) ? 224 : Math.Min(224, size.Height));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new MatrixTransform(Scale, 0, 0, Scale, X, Y));
        DiagramFile.Draw(dc, preview ?? scene, selected, GetValue(PaperProperty) as SolidColorBrush,
            GetValue(LetteringProperty) as SolidColorBrush, GetValue(ConnectorProperty) as SolidColorBrush);
        dc.Pop();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 1.25 : .8);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        start = e.GetPosition(this);
        var point = new Point((start.X - X) / Scale, (start.Y - Y) / Scale);
        var node = scene.Nodes.LastOrDefault(n => n.Bounds.Contains(point));
        if (Selecting?.Invoke(node?.Id) == true) return;
        moving = node;
        initialPan = pan;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var delta = e.GetPosition(this) - start;
        if (moving != null)
        {
            var node = moving.Move(moving.X + delta.X / Scale, moving.Y + delta.Y / Scale);
            preview = node == moving ? null : scene.Change(node);
            InvalidateVisual();
        }
        else
        {
            pan = initialPan + delta;
            Constrain();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var next = preview;
        ReleaseMouseCapture();
        if (next != null) Moved?.Invoke(next);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        moving = null;
        preview = null;
        InvalidateVisual();
    }
}
