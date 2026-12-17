using System.Windows;
using System.Windows.Controls;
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
        if (e.NewValue is ChartSeries data)
            ((TraceGraph)target).SetResourceReference(ForegroundProperty, data.BrushKey);
    }

    public bool Detail { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Series is not { } graph) return;
        var gridLine = new Pen((Brush)FindResource("Border.Default"), 1);
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (Detail)
        {
            for (int i = 0; i <= 6; i++)
            {
                double x = w * i / 6, y = h * i / 6;
                dc.DrawLine(gridLine, new(x, 0), new(x, h));
                dc.DrawLine(gridLine, new(0, y), new(w, y));
            }
        }

        double X(int i) => graph.Values.Count <= 1 ? w : i * w / (graph.Values.Count - 1);
        double Y(double value) => (h - 3) * (1 - Math.Clamp(value / graph.Maximum, 0, 1)) + 1.5;
        void Draw(IReadOnlyList<double?> series, Brush color, bool secondary)
        {
            var pen = new Pen(color, Detail ? 2 : 1.4) { LineJoin = PenLineJoin.Round };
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
        Draw(graph.Secondary, (Brush)FindResource("State.InfoText"), true);
        if (Detail && graph.Cursor >= 0 && graph.Cursor < graph.Values.Count)
        {
            double x = X(graph.Cursor);
            dc.DrawLine(new Pen((Brush)FindResource("Fg.Muted"), 1), new(x, 0), new(x, h));
            if (graph.Values[graph.Cursor] is double v) dc.DrawEllipse(Foreground, new Pen((Brush)FindResource("Fg.Primary"), 1), new(x, Y(v)), 4, 4);
        }
    }
}
