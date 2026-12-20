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
        Chart = chart;
        Value = chart.Values[cursor] is not double current ? "Нет данных" :
            !Memory ? Mode.Format(current) :
            chart.Limit is not double capacity ? $"{Mode.Format(current)} · авто" :
            current >= 1024 && capacity >= 1024 ? $"{current / 1024:0.##} / {capacity / 1024:0.##} ГБ" :
            $"{current:0.#} / {capacity:0.#} МБ";
    }
}
