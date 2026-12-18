using CommunityToolkit.Mvvm.ComponentModel;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class GraphicsPlot : ObservableObject
{
    internal GraphicsPlot(PlotMode mode) => Mode = mode;
    internal PlotMode Mode { get; }
    public string Title => Mode.Title;
    public bool Memory => Mode.Key is "dedicated" or "shared";
    [ObservableProperty] private ChartSeries? _chart;
    [ObservableProperty] private string _value = "";

    internal void Update(ResourceRow row, HistoryPoint[] points, int cursor)
    {
        var chart = row.Plot(points, Mode, cursor, Chart);
        Chart = Memory ? chart : chart with { Maximum = 100 };
        Value = chart.Values[cursor] == null ? "Нет данных" : Mode.Format(chart.Values[cursor]);
    }
}
