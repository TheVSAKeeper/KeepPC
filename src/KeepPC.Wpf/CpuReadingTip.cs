using System.Windows;
using System.Windows.Controls;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Wpf;

internal sealed class CpuReadingTip : StackPanel
{
    private readonly TextBlock _cpu = Label();
    private readonly TextBlock _load = Label("Accent.Text");
    private readonly TextBlock _time = Label("Fg.Secondary");
    private readonly TextBlock _topology = Label("Fg.Secondary");
    private readonly StackPanel _processes = new();
    private readonly Border _divider;
    private ProcessorActivity? _activity;
    private ProcessorSeries? _line;
    private CpuGridTintMode _mode;

    internal CpuReadingTip()
    {
        MaxWidth = 265;
        var heading = new DockPanel();
        _cpu.FontWeight = _load.FontWeight = FontWeights.SemiBold;
        _load.Margin = new Thickness(12, 0, 0, 0);
        _time.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(_time, Dock.Right);
        heading.Children.Add(_time);
        heading.Children.Add(_cpu);
        heading.Children.Add(_load);
        Children.Add(heading);
        _topology.Margin = new Thickness(0, 3, 0, 0);
        Children.Add(_topology);
        _divider = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(0, 5, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _processes
        };
        _divider.SetResourceReference(Border.BorderBrushProperty, "Border.Default");
        Children.Add(_divider);
    }

    private static TextBlock Label(string brush = "Fg.Primary")
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return text;
    }

    internal void Update(ProcessorSeries line, int index, string? time, ProcessorActivity? activity, CpuGridTintMode mode)
    {
        if (!ReferenceEquals(_line, line) || _mode != mode)
        {
            _line = line;
            _mode = mode;
            _cpu.Text = line.Label;
            _topology.Text = line.TopologyLabel(mode);
            _topology.Visibility = _topology.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        _time.Text = time;
        _load.Text = index < line.Values.Length && line.Values[index] is double load ? $"{Metric.Number(load)} %" : "Нет данных";
        ShowActivity(activity);
    }

    internal void ShowActivity(ProcessorActivity? activity)
    {
        if (ReferenceEquals(activity, _activity)) return;
        _activity = activity;
        _processes.Children.Clear();
        _divider.Visibility = activity == null ? Visibility.Collapsed : Visibility.Visible;
        if (activity == null) return;
        var caption = Label("Fg.Secondary");
        caption.Text = activity.Caption;
        _processes.Children.Add(caption);
        if (activity.Rows.Length == 0) return;
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        foreach (var row in activity.Rows)
        {
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var name = Label();
            name.Text = row.Name;
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var pid = Label("Fg.Secondary");
            pid.Text = $"PID {row.Pid}";
            pid.Margin = new Thickness(8, 0, 10, 0);
            var value = Label();
            value.Text = $"{row.Milliseconds:0.0} мс";
            value.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(pid, 1);
            Grid.SetColumn(value, 2);
            foreach (var text in new[] { name, pid, value })
            {
                Grid.SetRow(text, grid.RowDefinitions.Count - 1);
                grid.Children.Add(text);
            }
        }
        _processes.Children.Add(grid);
    }
}
