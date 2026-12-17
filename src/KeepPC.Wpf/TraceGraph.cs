using System.Windows;
using System.Windows.Media;

namespace KeepPC.Wpf;

public sealed class TraceGraph : FrameworkElement
{
    private static readonly Pen GridLine = new(new SolidColorBrush(Color.FromRgb(41, 52, 68)), 1);
    private IReadOnlyList<double?> _data = [];
    private IReadOnlyList<double?> _secondary = [];
    private Brush _color = Brushes.SkyBlue;
    private double _max = 100;
    private int _cursor = -1;
    public bool Detail { get; set; }

    public void Set(IReadOnlyList<double?> values, Brush color, double max, int cursor = -1,
        IReadOnlyList<double?>? secondary = null)
    {
        _data = values;
        _secondary = secondary ?? [];
        _max = max;
        _color = color;
        _cursor = cursor;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (Detail)
        {
            for (int i = 0; i <= 6; i++)
            {
                double x = w * i / 6, y = h * i / 6;
                dc.DrawLine(GridLine, new(x, 0), new(x, h));
                dc.DrawLine(GridLine, new(0, y), new(w, y));
            }
        }

        double X(int i) => _data.Count <= 1 ? w : i * w / (_data.Count - 1);
        double Y(double value) => (h - 3) * (1 - Math.Clamp(value / _max, 0, 1)) + 1.5;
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
        Draw(_data, _color, false);
        Draw(_secondary, Brushes.Gold, true);
        if (Detail && _cursor >= 0 && _cursor < _data.Count)
        {
            double x = X(_cursor);
            dc.DrawLine(new Pen(Brushes.LightSlateGray, 1), new(x, 0), new(x, h));
            if (_data[_cursor] is double v) dc.DrawEllipse(_color, new Pen(Brushes.White, 1), new(x, Y(v)), 4, 4);
        }
    }
}
