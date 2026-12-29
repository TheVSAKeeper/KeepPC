using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf.Views;

public sealed class SensorTrend : Control
{
    public static readonly DependencyProperty RevisionProperty = DependencyProperty.Register(nameof(Revision),
        typeof(long), typeof(SensorTrend), new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public long Revision
    {
        get => (long)GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public SensorTrend()
    {
        Focusable = false;
        IsHitTestVisible = false;
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is SensorRow row) SetResourceReference(ForegroundProperty, row.BrushKey);
            InvalidateVisual();
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not SensorRow row || Foreground is not SolidColorBrush brush ||
            ActualWidth < 10 || ActualHeight < 10) return;
        var points = row.History;
        if (points.Count == 0) return;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i].Value is not double v) continue;
            low = Math.Min(low, v);
            high = Math.Max(high, v);
        }
        if (low > high) return;
        double span = Math.Max(high - low, row.Unit == "°C" ? 5 : 0);
        double mid = (low + high) / 2;
        double width = ActualWidth - 10;
        double height = ActualHeight - 10;
        double X(int index) => points.Count == 1 ? width + 5 : 5 + width * index / (points.Count - 1);
        double Y(double value) => 5 + height * (span > 0 ? 0.5 - (value - mid) / span : 0.5);
        var pen = new Pen(brush, ActualHeight > 30 ? 1.8 : 1.3) { LineJoin = PenLineJoin.Round };
        var fill = new LinearGradientBrush(Color.FromArgb(86, brush.Color.R, brush.Color.G, brush.Color.B),
            Color.FromArgb(4, brush.Color.R, brush.Color.G, brush.Color.B), 90);
        fill.Freeze();
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            for (int i = 0; i < points.Count;)
            {
                if (points[i].Value is not double first) { i++; continue; }
                int start = i;
                ctx.BeginFigure(new(X(start), Y(first)), true, false);
                while (++i < points.Count && points[i].Value is double v && !row.BreakBefore(i))
                    ctx.LineTo(new(X(i), Y(v)), true, true);
                ctx.LineTo(new(X(i - 1), ActualHeight), false, false);
                ctx.LineTo(new(X(start), ActualHeight), false, false);
                if (i == start + 1) dc.DrawEllipse(brush, null, new(X(start), Y(first)), 1.7, 1.7);
            }
        }
        area.Freeze();
        dc.DrawGeometry(fill, pen, area);
        if (row.Number is not double last) return;
        var end = new Point(X(points.Count - 1), Y(last));
        dc.PushOpacity(0.20);
        dc.DrawEllipse(brush, null, end, 5, 5);
        dc.Pop();
        dc.DrawEllipse(brush, null, end, 2.7, 2.7);
    }
}
