using System.Windows;
using System.Windows.Controls;

namespace KeepPC.Wpf;

public sealed class CardPanel : Panel
{
    public static readonly DependencyProperty FontSizeProperty = Control.FontSizeProperty.AddOwner(typeof(CardPanel),
        new FrameworkPropertyMetadata(14d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public static readonly DependencyProperty NarrowProperty = DependencyProperty.Register(
        nameof(Narrow), typeof(bool), typeof(CardPanel));

    public bool Narrow => (bool)GetValue(NarrowProperty);

    private int _columns;
    private double[] _heights = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return default;
        int maximum = Math.Max(1, (int)(availableSize.Width / (6.7 * FontSize)));
        int rows = (count + maximum - 1) / maximum;
        _columns = (count + rows - 1) / rows;
        // Choose captions from the available column width, independently of the current readings.
        bool narrow = availableSize.Width / _columns < 10 * FontSize;
        if (Narrow != narrow) SetValue(NarrowProperty, narrow);
        if (_heights.Length != rows) _heights = new double[rows];
        else Array.Clear(_heights);
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(WidthAt(i, availableSize.Width), double.PositiveInfinity));
            int row = i / _columns;
            _heights[row] = Math.Max(_heights[row], child.DesiredSize.Height);
        }
        return new Size(0, _heights.Sum());
    }

    private double WidthAt(int index, double width) =>
        width / Math.Min(_columns, InternalChildren.Count - index / _columns * _columns);

    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            double width = WidthAt(i, finalSize.Width);
            int row = i / _columns;
            if (i > 0 && i % _columns == 0) top += _heights[row - 1];
            InternalChildren[i].Arrange(new Rect(i % _columns * width, top, width, _heights[row]));
        }
        return finalSize;
    }
}
