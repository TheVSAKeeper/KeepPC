using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KeepPC.Wpf.ViewModels;
using System.Windows.Media;

namespace KeepPC.Wpf;

public sealed class TraceGraph : Control
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(ChartSeries), typeof(TraceGraph),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSeriesChanged));

    public ChartSeries? Series
    {
        get => (ChartSeries?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    private static void OnSeriesChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var graph = (TraceGraph)target;
        if (e.NewValue is ChartSeries data)
            graph.SetResourceReference(ForegroundProperty, data.BrushKey);
        if (graph._tip?.IsOpen == true) graph.ShowReading(Mouse.GetPosition(graph));
    }

    private readonly DrawingGroup _hoverLayer = new();
    private (int Sample, int Processor)? _hover;
    private ToolTip? _tip;
    public bool Detail { get; set; }

    public TraceGraph()
    {
        Unloaded += (_, _) => CloseReading();
        ContextMenuOpening += (_, _) => CloseReading();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (ContextMenu?.IsOpen != true) ShowReading(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        CloseReading();
    }

    internal ToolTip? ShowReading(Point location)
    {
        if (Series == null || Series.Values.Count == 0)
        {
            CloseReading();
            return null;
        }
        var hit = Hit(location, Series.Values.Count - 1);
        if (hit.Sample < 0)
        {
            CloseReading();
            return null;
        }
        if (_hover != hit)
        {
            _hover = hit;
            DrawHover(Series);
        }
        _tip ??= new ToolTip { PlacementTarget = this, Placement = PlacementMode.Relative, IsHitTestVisible = false };
        _tip.Content = Series.Reading(hit.Sample, hit.Processor);
        _tip.HorizontalOffset = location.X + 12;
        _tip.VerticalOffset = location.Y + 16;
        _tip.IsOpen = true;
        return _tip;
    }

    internal void CloseReading()
    {
        if (_tip != null) _tip.IsOpen = false;
        _hover = null;
        _hoverLayer.Children.Clear();
    }

    private (int Columns, int Rows) Layout(int count)
    {
        int columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(count * ActualWidth / Math.Max(1, ActualHeight))), 1, count);
        int rows = (count + columns - 1) / columns;
        if (count % columns != 0 && count % (columns + 1) == 0) return (columns + 1, count / (columns + 1));
        return ((count + rows - 1) / rows, rows);
    }

    internal (int Sample, int Processor) Hit(Point point, int last)
    {
        double x = point.X / Math.Max(1, ActualWidth);
        int processor = -1;
        if (Series?.Processors.Count is > 0)
        {
            var (columns, rows) = Layout(Series.Processors.Count);
            int column = Math.Clamp((int)(x * columns), 0, columns - 1);
            int row = Math.Clamp((int)(point.Y / Math.Max(1, ActualHeight) * rows), 0, rows - 1);
            processor = row * columns + column;
            if (processor >= Series.Processors.Count) return (-1, -1);
            double width = ActualWidth / columns;
            x = (point.X - column * width - 2) / Math.Max(1, width - 4);
        }
        return (Math.Clamp((int)Math.Round(x * last), 0, last), processor);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Series is not { } graph) return;
        var gridLine = new Pen((Brush)FindResource("Chart.Grid"), 1);
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (graph.Processors.Count == 0)
        {
            DrawPlot(dc, graph, w, h, gridLine, Detail);
            DrawHover(graph);
            dc.DrawDrawing(_hoverLayer);
            return;
        }
        var (columns, rows) = Layout(graph.Processors.Count);
        double width = w / columns, height = h / rows;
        if (width <= 4 || height <= 7) return;
        for (int i = 0; i < graph.Processors.Count; i++)
        {
            dc.PushTransform(new TranslateTransform(i % columns * width + 2, i / columns * height + 2));
            var cell = new ChartSeries(graph.BrushKey, graph.Processors[i].Values, [], 100,
                graph.Cursor == graph.Values.Count - 1 ? -1 : graph.Cursor);
            DrawPlot(dc, cell, width - 4, height - 4, gridLine, true);
            dc.Pop();
        }
        DrawHover(graph);
        dc.DrawDrawing(_hoverLayer);
    }

    private static double PlotX(int index, int count, double width) =>
        count <= 1 ? width : index * width / (count - 1);

    private static double PlotY(double value, double maximum, double height) =>
        (height - 3) * (1 - Math.Clamp(value / maximum, 0, 1)) + 1.5;

    private void DrawHover(ChartSeries graph)
    {
        if (_hover is not { } hit) return;
        using var dc = _hoverLayer.Open();
        double left = 0, top = 0, width = ActualWidth, height = ActualHeight;
        var values = graph.Values;
        if (hit.Processor >= 0)
        {
            if (hit.Processor >= graph.Processors.Count) return;
            var (columns, rows) = Layout(graph.Processors.Count);
            left = hit.Processor % columns * width / columns + 2;
            top = hit.Processor / columns * height / rows + 2;
            width = width / columns - 4;
            height = height / rows - 4;
            values = graph.Processors[hit.Processor].Values;
        }
        if (width <= 0 || height <= 3 || hit.Sample >= values.Count) return;
        double x = left + PlotX(hit.Sample, values.Count, width);
        double radius = Detail ? 4 : 2.5;
        var outline = new Pen((Brush)FindResource("Fg.Primary"), Detail ? 1.6 : 1);
        void Mark(double? value, Brush brush)
        {
            if (value is not double v) return;
            var center = new Point(x, top + PlotY(v, graph.Maximum, height));
            dc.DrawEllipse(brush, outline, center, radius, radius);
        }
        if (Detail)
            dc.DrawLine(new Pen((Brush)FindResource("Fg.Secondary"), 1) { DashStyle = DashStyles.Dot },
                new(x, top), new(x, top + height));
        if (hit.Sample < graph.Secondary.Count)
            Mark(graph.Secondary[hit.Sample], (Brush)FindResource("Chart.Send"));
        Mark(values[hit.Sample], Foreground);
    }

    private void DrawPlot(DrawingContext dc, ChartSeries graph, double w, double h, Pen gridLine, bool detail)
    {
        if (detail)
        {
            int divisions = graph.Values.Count > 0 && Series?.Processors.Count > 0 ? 4 : 6;
            for (int i = 0; i <= divisions; i++)
            {
                double x = w * i / divisions, y = h * i / divisions;
                dc.DrawLine(gridLine, new(x, 0), new(x, h));
                dc.DrawLine(gridLine, new(0, y), new(w, y));
            }
        }

        double X(int i) => PlotX(i, graph.Values.Count, w);
        double Y(double value) => PlotY(value, graph.Maximum, h);
        void Draw(IReadOnlyList<double?> series, Brush color, bool secondary)
        {
            var pen = new Pen(color, detail && Series?.Processors.Count == 0 ? 2 : 1.2) { LineJoin = PenLineJoin.Round };
            if (secondary) pen.DashStyle = DashStyles.Dash;
            for (int i = 0; i < series.Count;)
            {
                if (series[i] is not double first) { i++; continue; }
                int start = i;
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new(X(i), Y(first)), true, false);
                    while (++i < series.Count && series[i] is double v)
                        ctx.LineTo(new(X(i), Y(v)), true, true);
                    ctx.LineTo(new(X(i - 1), h), false, false);
                    ctx.LineTo(new(X(start), h), false, false);
                }
                area.Freeze();
                var fill = color.Clone();
                fill.Opacity = secondary ? 0.04 : 0.16;
                dc.DrawGeometry(fill, pen, area);
                if (i - start == 1) dc.DrawEllipse(color, null, new(X(start), Y(first)), 2, 2);
            }
        }
        Draw(graph.Values, Foreground, false);
        Draw(graph.Secondary, (Brush)FindResource("Chart.Send"), true);
        if (detail && graph.Cursor >= 0 && graph.Cursor < graph.Values.Count)
        {
            double x = X(graph.Cursor);
            dc.DrawLine(new Pen((Brush)FindResource("Chart.Cursor"), 1), new(x, 0), new(x, h));
            if (graph.Values[graph.Cursor] is double v) dc.DrawEllipse(Foreground, new Pen((Brush)FindResource("Fg.Primary"), 1), new(x, Y(v)), 4, 4);
        }
    }
}
