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

    private int _columns;
    private double _height;

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = InternalChildren.Count;
        if (count == 0) return default;
        int maximum = Math.Max(1, (int)(availableSize.Width / (6.7 * FontSize)));
        int rows = (count + maximum - 1) / maximum;
        _columns = (count + rows - 1) / rows;
        _height = 0;
        for (int i = 0; i < count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(WidthAt(i, availableSize.Width), double.PositiveInfinity));
            _height = Math.Max(_height, child.DesiredSize.Height);
        }
        return new Size(0, _height * rows);
    }

    private double WidthAt(int index, double width) =>
        width / Math.Min(_columns, InternalChildren.Count - index / _columns * _columns);

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            double width = WidthAt(i, finalSize.Width);
            InternalChildren[i].Arrange(new Rect(i % _columns * width, i / _columns * _height, width, _height));
        }
        return finalSize;
    }
}
