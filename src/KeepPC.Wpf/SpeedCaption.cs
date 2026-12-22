using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace KeepPC.Wpf;

internal sealed class SpeedCaption
{
    private readonly record struct Appearance(string Label, FontFamily Family, FontStyle Style, FontStretch Stretch,
        double Size, double PixelsPerDip, Brush Foreground, Brush Background);

    private Appearance _appearance;
    private DrawingGroup? _drawing;
    private Size _size;

    internal void Draw(TraceGraph graph, DrawingContext dc, double speed, double right, double bottom)
    {
        var (divisor, unit) = Metric.SpeedUnit(speed);
        var appearance = new Appearance($"{speed / divisor:0.##} {unit}", graph.FontFamily, graph.FontStyle, graph.FontStretch,
            graph.TryFindResource("Font.Size.Caption") is double size ? size : graph.FontSize,
            VisualTreeHelper.GetDpi(graph).PixelsPerDip, (Brush)graph.FindResource("Fg.Primary"), (Brush)graph.FindResource("Bg.Base"));
        if (_drawing == null || _appearance != appearance)
        {
            (_drawing, _size) = Render(appearance);
            _appearance = appearance;
        }
        if (right < _size.Width || bottom < _size.Height) return;
        dc.PushTransform(new TranslateTransform(right - _size.Width, bottom - _size.Height));
        dc.DrawDrawing(_drawing);
        dc.Pop();
    }

    private static (DrawingGroup Drawing, Size Size) Render(Appearance appearance)
    {
        var font = new Typeface(appearance.Family, appearance.Style, FontWeights.SemiBold, appearance.Stretch);
        var text = new FormattedText(appearance.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            font, appearance.Size, appearance.Background, appearance.PixelsPerDip);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    if (x != 0 || y != 0) dc.DrawText(text, new(x, y));
            text.SetForegroundBrush(appearance.Foreground);
            dc.DrawText(text, default);
        }
        if (appearance.Foreground.IsFrozen && appearance.Background.IsFrozen && drawing.CanFreeze) drawing.Freeze();
        return (drawing, new(text.Width, text.Height));
    }
}
