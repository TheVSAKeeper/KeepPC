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

        double X(int i) => graph.Values.Count <= 1 ? w : i * w / (graph.Values.Count - 1);
        double Y(double value) => (h - 3) * (1 - Math.Clamp(value / graph.Maximum, 0, 1)) + 1.5;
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
