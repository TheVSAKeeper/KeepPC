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
    private Point _location;
    private ToolTip? _tip;
    private (int Group, int Number)? _target;
    private Action? _cancelProbe;
    private string? _activity;
    public bool Detail { get; set; }

    public TraceGraph()
    {
        Unloaded += (_, _) => CloseReading();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseReading(); };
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
        _location = location;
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
        if (hit.Processor >= 0 && Series.Processors[hit.Processor].Cache is { Length: > 0 } cache)
            _tip.Content += "\n" + cache;
        var line = hit.Processor < 0 ? null : Series.Processors[hit.Processor];
        (int Group, int Number)? target = line == null ? null : (line.Group, line.Number);
        if (_target != target)
        {
            ResetProbe();
            if (target is { } cpu && Window.GetWindow(this) is MainWindow { Feed.Probe: { } probe })
            {
                _target = cpu;
                _activity = "Замер текущей активности…";
                _ = ShowProcessesAsync(probe, cpu.Group, cpu.Number);
            }
        }
        if (!string.IsNullOrEmpty(_activity)) _tip.Content += "\n" + _activity;
        _tip.HorizontalOffset = location.X + 12;
        _tip.VerticalOffset = location.Y + 16;
        _tip.IsOpen = true;
        return _tip;
    }

    private async Task ShowProcessesAsync(Func<int, int, CancellationToken, Task<string>> probe, int group, int number)
    {
        using var stop = new CancellationTokenSource();
        _cancelProbe = stop.Cancel;
        var result = await probe(group, number, stop.Token);
        if (stop.IsCancellationRequested) return;
        _cancelProbe = null;
        _activity = result;
        if (_tip?.IsOpen == true) ShowReading(_location);
    }

    private void ResetProbe()
    {
        _target = null;
        _activity = null;
        _cancelProbe?.Invoke();
        _cancelProbe = null;
    }

    internal void CloseReading()
    {
        ResetProbe();
        if (_tip != null) _tip.IsOpen = false;
        _hover = null;
        _hoverLayer.Children.Clear();
    }

    internal static (int Columns, int Rows) Layout(int count, double width, double height)
    {
        double ideal = Math.Sqrt(count * Math.Max(1, width) / Math.Max(1, height));
        int columns = Math.Clamp((int)Math.Round(ideal), 1, count);
        double best = double.MaxValue;
        for (int divisor = 1; divisor <= count; divisor++)
        {
            if (count % divisor != 0 || count > 3 && (divisor == 1 || divisor == count)) continue;
            double distance = Math.Abs(Math.Log(divisor / ideal));
            if (distance >= best) continue;
            best = distance;
            columns = divisor;
        }
        return (columns, (count + columns - 1) / columns);
    }

    private Rect Cell(int count, int index, (int Columns, int Rows) layout)
    {
        var (columns, rows) = layout;
        int row = index / columns;
        double width = ActualWidth / Math.Min(columns, count - row * columns);
        double height = ActualHeight / rows;
        return new(index % columns * width + 2, row * height + 2, Math.Max(0, width - 4), Math.Max(0, height - 4));
    }

    internal (int Sample, int Processor) Hit(Point point, int last)
    {
        double x = point.X / Math.Max(1, ActualWidth);
        int processor = -1;
        if (Series?.Processors.Count is > 0)
        {
            int count = Series.Processors.Count;
            var (columns, rows) = Layout(count, ActualWidth, ActualHeight);
            int row = Math.Clamp((int)(point.Y / Math.Max(1, ActualHeight) * rows), 0, rows - 1);
            int length = Math.Min(columns, count - row * columns);
            processor = row * columns + Math.Clamp((int)(x * length), 0, length - 1);
            var cell = Cell(count, processor, (columns, rows));
            x = (point.X - cell.Left) / Math.Max(1, cell.Width);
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
        var layout = Layout(graph.Processors.Count, w, h);
        if (w / layout.Columns <= 4 || h / layout.Rows <= 7) return;
        var normal = new Pen((Brush)FindResource("Fg.Muted"), 2);
        var stacked = new Pen((Brush)FindResource("Accent.Text"), 2);
        for (int i = 0; i < graph.Processors.Count; i++)
        {
            var bounds = Cell(graph.Processors.Count, i, layout);
            if (graph.Processors[i].Affinity is { } core)
            {
                bool joined = i % layout.Columns != 0 && graph.Processors[i - 1].Affinity?.Core == core.Core;
                dc.PushOpacity(core.Stacked ? 0.85 : 0.45);
                dc.DrawLine(core.Stacked ? stacked : normal, new(bounds.Left + (joined ? -6 : 2), bounds.Top - 1),
                    new(bounds.Right - 2, bounds.Top - 1));
                dc.Pop();
            }
            dc.PushTransform(new TranslateTransform(bounds.Left, bounds.Top));
            var cell = new ChartSeries(graph.BrushKey, graph.Processors[i].Values, [], 100,
                graph.Cursor == graph.Values.Count - 1 ? -1 : graph.Cursor);
            DrawPlot(dc, cell, bounds.Width, bounds.Height, gridLine, true);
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
            var bounds = Cell(graph.Processors.Count, hit.Processor, Layout(graph.Processors.Count, ActualWidth, ActualHeight));
            left = bounds.Left;
            top = bounds.Top;
            width = bounds.Width;
            height = bounds.Height;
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
        var breakBefore = Series?.BreakBefore;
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
                    while (++i < series.Count && series[i] is double v && breakBefore?.Invoke(i) != true)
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
