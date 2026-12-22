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
    public static readonly DependencyProperty CpuGridTintModeProperty = DependencyProperty.Register(
        nameof(CpuGridTintMode), typeof(CpuGridTintMode), typeof(TraceGraph),
        new FrameworkPropertyMetadata(CpuGridTintMode.Auto, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CpuGridTintStrengthProperty = DependencyProperty.Register(
        nameof(CpuGridTintStrength), typeof(CpuGridTintStrength), typeof(TraceGraph),
        new FrameworkPropertyMetadata(CpuGridTintStrength.Weak, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        "GridBrush", typeof(Brush), typeof(TraceGraph),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public CpuGridTintMode CpuGridTintMode
    {
        get => (CpuGridTintMode)GetValue(CpuGridTintModeProperty);
        set => SetValue(CpuGridTintModeProperty, value);
    }

    public CpuGridTintStrength CpuGridTintStrength
    {
        get => (CpuGridTintStrength)GetValue(CpuGridTintStrengthProperty);
        set => SetValue(CpuGridTintStrengthProperty, value);
    }

    public ChartSeries? Series
    {
        get => (ChartSeries?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    private static void OnSeriesChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var graph = (TraceGraph)target;
        if (!ReferenceEquals((e.OldValue as ChartSeries)?.Processors, (e.NewValue as ChartSeries)?.Processors))
            graph._slots = e.NewValue is ChartSeries { Processors.Count: > 0 } cpu ? CpuGrid.Slots(cpu.Processors) : [];
        if (e.NewValue is ChartSeries data && (e.OldValue as ChartSeries)?.BrushKey != data.BrushKey)
            graph.SetResourceReference(ForegroundProperty, data.BrushKey);
        if (graph._tip?.IsOpen == true) graph.ShowReading(Mouse.GetPosition(graph));
    }

    private readonly DrawingGroup _hoverLayer = new();
    private SpeedCaption? _speedCaption;
    private int[] _slots = [];
    private (int Sample, int Processor)? _hover;
    private bool _sharedL3;
    private InputManager? _hoverInput;
    private Point _location;
    private ToolTip? _tip;
    private (int Group, int Number)? _target;
    private Action? _cancelProbe;
    private ProcessorActivity? _activity;
    private CpuReadingTip? _cpuTip;
    private CpuGridTintMode _resolvedMode;
    public bool Detail { get; set; }

    public TraceGraph()
    {
        SetResourceReference(GridBrushProperty, "Chart.Grid");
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
        bool sharedL3 = hit.Processor >= 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (_hover != hit || _sharedL3 != sharedL3)
        {
            _hover = hit;
            _sharedL3 = sharedL3;
            DrawHover(Series);
        }
        if (hit.Processor >= 0 && _hoverInput == null && IsMouseOver)
        {
            _hoverInput = InputManager.Current;
            _hoverInput.PostProcessInput += OnHoverInput;
        }
        _tip ??= new ToolTip { PlacementTarget = this, Placement = PlacementMode.Relative, IsHitTestVisible = false };
        var line = hit.Processor < 0 ? null : Series.Processors[hit.Processor];
        (int Group, int Number)? target = line == null ? null : (line.Group, line.Number);
        if (_target != target)
        {
            ResetProbe();
            if (target is { } cpu && Window.GetWindow(this) is MainWindow { Feed.Probe: { } probe })
            {
                _target = cpu;
                _activity = new("Замер процессов…");
                _ = ShowProcessesAsync(probe, cpu.Group, cpu.Number);
            }
        }
        if (line == null) _tip.Content = Series.Reading(hit.Sample);
        else
        {
            _cpuTip ??= new CpuReadingTip();
            _cpuTip.Update(line, hit.Sample, Series.Timestamp?.Invoke(hit.Sample), _activity,
                sharedL3 ? CpuGridTintMode.ByL3Group : _resolvedMode);
            _tip.Content = _cpuTip;
        }
        _tip.HorizontalOffset = location.X + 12;
        _tip.VerticalOffset = location.Y + 16;
        _tip.IsOpen = true;
        return _tip;
    }

    private async Task ShowProcessesAsync(Func<int, int, CancellationToken, Task<ProcessorActivity?>> probe, int group, int number)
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
        if (_hoverInput != null)
        {
            _hoverInput.PostProcessInput -= OnHoverInput;
            _hoverInput = null;
        }
        _hover = null;
        _hoverLayer.Children.Clear();
    }

    private void OnHoverInput(object sender, ProcessInputEventArgs e)
    {
        if (_hover is not { Processor: >= 0 } ||
            e.StagingItem.Input is not KeyEventArgs { Key: Key.LeftCtrl or Key.RightCtrl }) return;
        bool sharedL3 = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (_sharedL3 == sharedL3) return;
        ShowReading(_location);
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

    private Rect Cell(ChartSeries graph, int slot, (int Columns, int Rows) layout)
    {
        var (columns, rows) = layout;
        int count = _slots.Length;
        int row = slot / columns, column = slot % columns;
        double width = ActualWidth / Math.Min(columns, count - row * columns);
        double height = ActualHeight / rows;
        var line = graph.Processors[_slots[slot]];
        bool Related(int other) => CpuGrid.Related(line, graph.Processors[_slots[other]], false);
        double left = column > 0 && Related(slot - 1) ? 0.5 : 2;
        double right = column + 1 < columns && slot + 1 < count && Related(slot + 1) ? 0.5 : 2;
        double top = row > 0 && Related(slot - columns) ? 0.5 : 2;
        double bottom = slot + columns < count && Related(slot + columns) ? 0.5 : 2;
        return new(column * width + left, row * height + top,
            Math.Max(0, width - left - right), Math.Max(0, height - top - bottom));
    }

    private double CaptionSize => TryFindResource("Font.Size.Caption") is double size ? size : FontSize;

    internal (int Sample, int Processor) Hit(Point point, int last)
    {
        double x = point.X / Math.Max(1, ActualWidth);
        int processor = -1;
        if (Series is { Processors.Count: > 0 } graph)
        {
            int count = _slots.Length;
            var (columns, rows) = Layout(count, ActualWidth, ActualHeight);
            int row = Math.Clamp((int)(point.Y / Math.Max(1, ActualHeight) * rows), 0, rows - 1);
            int length = Math.Min(columns, count - row * columns);
            int slot = row * columns + Math.Clamp((int)(x * length), 0, length - 1);
            processor = _slots[slot];
            var cell = Cell(graph, slot, (columns, rows));
            x = (point.X - cell.Left) / Math.Max(1, cell.Width);
        }
        return (Math.Clamp((int)Math.Round(x * last), 0, last), processor);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Series is not { } graph) return;
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        var gridLine = CpuGrid.GridPen((Brush)GetValue(GridBrushProperty));
        var style = PlotStyle.Create(Foreground, Detail && graph.Processors.Count == 0 ? 2 : 1.2);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (graph.Processors.Count == 0)
        {
            DrawPlot(dc, graph.Values, graph.Secondary, graph.Maximum, graph.Cursor, w, h, gridLine, style, Detail, false);
            DrawHover(graph);
            dc.DrawDrawing(_hoverLayer);
            return;
        }
        var layout = Layout(graph.Processors.Count, w, h);
        if (w / layout.Columns <= 4 || h / layout.Rows <= 7) return;
        var mode = CpuGrid.Resolve(graph.Processors, CpuGridTintMode);
        _resolvedMode = mode;
        var keys = mode == CpuGridTintMode.None ? [] : graph.Processors.Select(line => CpuGrid.Key(line, mode))
            .Where(key => key.HasValue).Select(key => key.GetValueOrDefault()).Distinct().Order().ToArray();
        var pens = keys.Length == 0 ? [] : CpuGrid.GridPens(gridLine.Brush, GridColors(mode), keys.Length, CpuGridTintStrength);
        int cursor = graph.Cursor == graph.Values.Count - 1 ? -1 : graph.Cursor;
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            var bounds = Cell(graph, slot, layout);
            var line = graph.Processors[_slots[slot]];
            var pen = CpuGrid.Key(line, mode) is long key ? pens[Array.BinarySearch(keys, key)] : gridLine;
            dc.PushTransform(new TranslateTransform(bounds.Left, bounds.Top));
            DrawPlot(dc, line.Values, [], 100, cursor, bounds.Width, bounds.Height, pen, style, true, true);
            dc.Pop();
        }
        DrawHover(graph);
        dc.DrawDrawing(_hoverLayer);
    }

    private static double PlotX(int index, int count, double width) =>
        count <= 1 ? width : index * width / (count - 1);

    // Keep the ends of each continuous run and emit each column's extremes in time order.
    internal static IEnumerable<int> PixelExtrema(IReadOnlyList<double?> values, int start,
        double pixelWidth, Func<int, bool>? breakBefore)
    {
        int lastColumn = (int)Math.Ceiling(pixelWidth) - 1;
        var pages = breakBefore == null && values.Count > pixelWidth * ChartValues.Page ? values as ChartValues : null;
        int Column(int index) => Math.Min(lastColumn, (int)PlotX(index, values.Count, pixelWidth));
        yield return start;
        int column = Column(start);
        int low = start, high = start;
        double minimum = values[start]!.Value, maximum = minimum;
        for (int i = start + 1; ; i++)
        {
            // Skip a complete page only when it has no gaps and fits inside this pixel.
            if (pages != null && pages.TryPageExtrema(i, out int pageLow, out int pageHigh) &&
                Column(i + ChartValues.Page - 1) == column)
            {
                if (pages[pageLow]!.Value < minimum) { low = pageLow; minimum = pages[pageLow]!.Value; }
                if (pages[pageHigh]!.Value > maximum) { high = pageHigh; maximum = pages[pageHigh]!.Value; }
                i += ChartValues.Page - 1;
                continue;
            }
            double? next = i < values.Count ? values[i] : null;
            bool end = !next.HasValue || breakBefore?.Invoke(i) == true;
            double value = next.GetValueOrDefault();
            if (!end && Column(i) == column)
            {
                if (value < minimum) { low = i; minimum = value; }
                else if (value > maximum) { high = i; maximum = value; }
                continue;
            }
            int first = Math.Min(low, high), last = Math.Max(low, high);
            if (first != start) yield return first;
            if (first != last) yield return last;
            if (end)
            {
                if (last < i - 1) yield return i - 1;
                yield break;
            }
            column = Column(i);
            low = high = i;
            minimum = maximum = value;
        }
    }

    private static double PlotY(double value, double maximum, double height) =>
        (height - 3) * (1 - Math.Clamp(value / maximum, 0, 1)) + 1.5;

    private Brush[] GridColors(CpuGridTintMode mode)
    {
        var graphics = (Brush)FindResource(Themes.ChartPalette.Graphics);
        var disk = (Brush)FindResource(Themes.ChartPalette.Disk);
        var memory = (Brush)FindResource(Themes.ChartPalette.Memory);
        var receive = (Brush)FindResource(Themes.ChartPalette.Receive);
        return mode switch
        {
            CpuGridTintMode.ByL3Group => [memory, disk, Foreground, receive, graphics],
            CpuGridTintMode.ByCoreType => [graphics, memory, disk, Foreground, receive],
            _ => [Foreground, receive, graphics, memory, disk]
        };
    }

    private void DrawHover(ChartSeries graph)
    {
        if (_hover is not { } hit) return;
        using var dc = _hoverLayer.Open();
        double radius = Detail ? 4 : 2.5;
        var outline = new Pen((Brush)FindResource("Fg.Primary"), Detail ? 1.6 : 1);
        var crosshair = new Pen((Brush)FindResource("Fg.Secondary"), 1) { DashStyle = DashStyles.Dot };
        if (hit.Processor < 0)
        {
            DrawMarks(new Rect(RenderSize), graph.Values, graph.Maximum, Detail, false);
            return;
        }
        if (hit.Processor >= graph.Processors.Count) return;
        var layout = Layout(_slots.Length, ActualWidth, ActualHeight);
        var source = graph.Processors[hit.Processor];
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            int processor = _slots[slot];
            var line = graph.Processors[processor];
            bool related = processor != hit.Processor;
            if (related && !CpuGrid.Related(source, line, _sharedL3)) continue;
            DrawMarks(Cell(graph, slot, layout), line.Values, 100, true, related);
        }

        void DrawMarks(Rect bounds, IReadOnlyList<double?> values, double maximum, bool detail, bool related)
        {
            if (bounds.Width <= 0 || bounds.Height <= 3 || hit.Sample >= values.Count) return;
            double x = bounds.Left + PlotX(hit.Sample, values.Count, bounds.Width);
            if (related) dc.PushOpacity(0.55);
            if (detail) dc.DrawLine(crosshair, new(x, bounds.Top), new(x, bounds.Bottom));
            if (hit.Processor < 0 && hit.Sample < graph.Secondary.Count)
                Mark(graph.Secondary[hit.Sample], (Brush)FindResource(Themes.ChartPalette.Send));
            Mark(values[hit.Sample], Foreground);
            if (related) dc.Pop();

            void Mark(double? value, Brush brush)
            {
                if (value is not double v) return;
                var center = new Point(x, bounds.Top + PlotY(v, maximum, bounds.Height));
                dc.DrawEllipse(brush, outline, center, radius, radius);
            }
        }
    }

    private readonly record struct PlotStyle(Pen Line, Brush Fill)
    {
        internal static PlotStyle Create(Brush color, double width, bool secondary = false)
        {
            var pen = new Pen(color, width) { LineJoin = PenLineJoin.Round };
            if (secondary) pen.DashStyle = DashStyles.Dash;
            if (color.IsFrozen) pen.Freeze();
            var fill = color.Clone();
            fill.Opacity = secondary ? 0.04 : 0.16;
            if (fill.CanFreeze) fill.Freeze();
            return new(pen, fill);
        }
    }

    private readonly record struct CaptionKey(string Label, Typeface Font, double Size, double PixelsPerDip,
        Brush Foreground, Brush Background);

    private sealed class SpeedCaption
    {
        internal CaptionKey Key { get; }
        internal Size Size { get; }
        internal DrawingGroup Drawing { get; } = new();

        internal SpeedCaption(CaptionKey key)
        {
            Key = key;
            var text = new FormattedText(key.Label, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, key.Font, key.Size, key.Background, key.PixelsPerDip);
            Size = new(text.Width, text.Height);
            using (var dc = Drawing.Open())
            {
                // Cache the halo as glyph runs to keep the graph visible between letters.
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        if (x != 0 || y != 0) dc.DrawText(text, new(x, y));
                text.SetForegroundBrush(key.Foreground);
                dc.DrawText(text, default);
            }
            if (key.Foreground.IsFrozen && key.Background.IsFrozen && Drawing.CanFreeze) Drawing.Freeze();
        }
    }

    private void DrawSpeedMark(DrawingContext dc, double speed, double width, double height)
    {
        double y = height / 2;
        var guide = new Pen((Brush)FindResource("Fg.Secondary"), 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(guide, new(0, y), new(width, y));
        var (divisor, unit) = Metric.SpeedUnit(speed);
        var key = new CaptionKey($"{speed / divisor:0.##} {unit}", new Typeface(FontFamily, FontStyle, FontWeights.SemiBold, FontStretch),
            CaptionSize, VisualTreeHelper.GetDpi(this).PixelsPerDip, (Brush)FindResource("Fg.Primary"), (Brush)FindResource("Bg.Base"));
        if (_speedCaption?.Key != key) _speedCaption = new(key);
        var origin = new Point(width - _speedCaption.Size.Width - 8, y - _speedCaption.Size.Height - 2);
        if (origin.X < 0 || origin.Y < 0) return;
        dc.PushTransform(new TranslateTransform(origin.X, origin.Y));
        dc.DrawDrawing(_speedCaption.Drawing);
        dc.Pop();
    }

    private void DrawPlot(DrawingContext dc, IReadOnlyList<double?> values, IReadOnlyList<double?> secondaryValues,
        double maximum, int cursor, double w, double h, Pen gridLine, PlotStyle style, bool detail, bool split)
    {
        var breakBefore = Series?.BreakBefore;
        double pixelWidth = w * VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (detail)
        {
            int divisions = split && values.Count > 0 ? 4 : 6;
            for (int i = 0; i <= divisions; i++)
            {
                double x = w * i / divisions, y = h * i / divisions;
                dc.DrawLine(gridLine, new(x, 0), new(x, h));
                dc.DrawLine(gridLine, new(0, y), new(w, y));
            }
        }

        double X(int i) => PlotX(i, values.Count, w);
        double Y(double value) => PlotY(value, maximum, h);
        void Draw(IReadOnlyList<double?> series, PlotStyle plot)
        {
            for (int i = 0; i < series.Count;)
            {
                if (series[i] is not double first) { i++; continue; }
                int start = i;
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new(X(i), Y(first)), true, false);
                    if (series.Count > Math.Ceiling(pixelWidth))
                    {
                        foreach (int index in PixelExtrema(series, start, pixelWidth, breakBefore))
                        {
                            if (index != start) ctx.LineTo(new(X(index), Y(series[index]!.Value)), true, true);
                            i = index + 1;
                        }
                    }
                    else
                    {
                        while (++i < series.Count && series[i] is double v && breakBefore?.Invoke(i) != true)
                            ctx.LineTo(new(X(i), Y(v)), true, true);
                    }
                    ctx.LineTo(new(X(i - 1), h), false, false);
                    ctx.LineTo(new(X(start), h), false, false);
                }
                area.Freeze();
                dc.DrawGeometry(plot.Fill, plot.Line, area);
                if (i - start == 1) dc.DrawEllipse(plot.Line.Brush, null, new(X(start), Y(first)), 2, 2);
            }
        }
        Draw(values, style);
        if (secondaryValues.Count != 0)
            Draw(secondaryValues, PlotStyle.Create((Brush)FindResource(Themes.ChartPalette.Send), style.Line.Thickness, true));
        if (detail && !split && Series?.SpeedMark is double mark)
            DrawSpeedMark(dc, mark, w, h);
        if (detail && cursor >= 0 && cursor < values.Count)
        {
            double x = X(cursor);
            dc.DrawLine(new Pen((Brush)FindResource("Chart.Cursor"), 1), new(x, 0), new(x, h));
            if (values[cursor] is double v) dc.DrawEllipse(Foreground, new Pen((Brush)FindResource("Fg.Primary"), 1), new(x, Y(v)), 4, 4);
        }
    }
}
