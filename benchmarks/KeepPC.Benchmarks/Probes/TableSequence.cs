using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Benchmarks.Probes.ProbeRun;
using static KeepPC.Benchmarks.Probes.TableProbe;

namespace KeepPC.Benchmarks.Probes;

internal sealed class TableSequence
{
    private readonly WindowHost _host;
    private readonly ProcessesViewModel _page;
    private readonly ProcessLiveEntry[][] _frames;
    private readonly IReadOnlyList<HistoryPoint> _points;
    private readonly HashSet<int> _windows;
    private ListBox _table = null!;
    private ScrollViewer _scroll = null!;
    private Button _cpu = null!;
    private ListBoxItem? _item;
    private ProcessInstance? _selected;
    private int _current, _sort;
    private int _direction = 1;
    private double _offset;

    internal TableSequence(WindowHost host, int updates)
    {
        _host = host;
        _page = host.Shell.Processes;
        var entries = MonitorFixture.Processes();
        _windows = entries.Where(p => p.Pid % 17 == 0).Select(p => p.Pid).ToHashSet();
        _frames = Enumerable.Range(0, updates + 1).Select(i => entries.Select(p => p with
        {
            CpuPct = (p.Pid % 7 == 0 ? (p.Pid + 17 * i) % entries.Length : p.Pid) / 1000d,
            WorkingSetMb = 100 + p.Pid + (p.Pid % 4 == 0 ? i : 0)
        }).ToArray()).ToArray();
        _points = MonitorFixture.Capture(_frames.Length, null, i => MonitorFixture.Sample(i, _frames[i - 1]))
            .Read(new HistoryQuery(0, 3, 0)).Samples;
    }

    internal async Task PrepareAsync()
    {
        _page.Grouped = false;
        _page.Display(_frames[0], _points[0], _windows);
        await _host.SettleAsync();
        _table = Children<ListBox>(_host.Window).Single(l => l.ItemsSource == _page.Rows);
        _scroll = Children<ScrollViewer>(_table).First();
        _cpu = Children<Button>(_host.Window).Single(b => b.Command == _page.SortCommand && b.CommandParameter as string == "Cpu");
        Require(_table.IsVisible && _cpu.IsVisible && _cpu.IsEnabled && _scroll.ScrollableHeight > 0 &&
            _scroll.ViewportHeight > 0 && _table.Items.Count == _frames[0].Length, "Таблица не готова к прокрутке.");
        _cpu.Command.Execute(_cpu.CommandParameter);
        _scroll.ScrollToTop();
        await _host.SettleAsync();
        _sort = (ListSortDirection?)_cpu.Tag == ListSortDirection.Ascending ? 1 : -1;
        CheckOrder();
    }

    internal void Prepare(string action)
    {
        _offset = _scroll.VerticalOffset;
        if (_offset >= _scroll.ScrollableHeight - _scroll.ViewportHeight) _direction = -1;
        if (_offset <= _scroll.ViewportHeight) _direction = 1;
        if (action is not ("wheel" or "select")) return;
        var choices = Children<ListBoxItem>(_table).Where(i => i.IsVisible && !i.IsSelected &&
            i.DataContext is ProcessRow { Instance: not null } &&
            i.TranslatePoint(default, _scroll).Y >= 0 &&
            i.TranslatePoint(new Point(0, i.ActualHeight), _scroll).Y <= _scroll.ActualHeight).ToArray();
        Require(choices.Length > 0, "Нет видимой строки для выбора.");
        _item = choices[choices.Length / 2];
    }

    internal Task Apply(string action)
    {
        switch (action)
        {
            case "wheel":
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120 * _direction)
                { RoutedEvent = Mouse.MouseWheelEvent };
                _item!.RaiseEvent(wheel);
                Require(wheel.Handled, "Список не обработал прокрутку колесом.");
                break;
            case "page":
                if (_direction == 1) _scroll.PageDown(); else _scroll.PageUp();
                break;
            case "select":
                _selected = ((ProcessRow)_item!.DataContext).Instance;
                _item.SetCurrentValue(ListBoxItem.IsSelectedProperty, true);
                break;
            case "sort":
                _cpu.Command.Execute(_cpu.CommandParameter);
                _sort = -_sort;
                break;
            case "refresh":
                _current++;
                _page.Display(_frames[_current], _points[_current], _windows);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
        return Task.CompletedTask;
    }

    private void CheckOrder()
    {
        var rows = _page.Rows;
        Require(rows.Count == _frames[_current].Length && _table.Items.Count == rows.Count &&
            _cpu.Tag is ListSortDirection order && (order == ListSortDirection.Ascending ? 1 : -1) == _sort,
            "Изменился состав таблицы или направление сортировки.");
        for (int i = 0; i < rows.Count; i++)
        {
            int pid = rows[i].Instance!.Value.Pid;
            Require(rows[i].Cpu == _frames[_current][pid - 1].CpuPct &&
                (i == 0 || (rows[i].Cpu - rows[i - 1].Cpu) * _sort >= 0), "Нарушена сортировка по ЦП.");
        }
    }

    internal int Check(string action)
    {
        if (action is "wheel" or "page")
            Require((_scroll.VerticalOffset - _offset) * _direction > 0, "Список не прокрутился в заданную сторону.");
        if (action is "sort" or "refresh") CheckOrder();
        if (_selected != null)
            Require(_page.SelectedRow?.Instance == _selected && _table.SelectedItem == _page.SelectedRow &&
                _table.SelectedIndex >= 0, "После действия выбран другой процесс.");
        if (action == "select")
        {
            var item = _table.ItemContainerGenerator.ContainerFromIndex(_table.SelectedIndex) as ListBoxItem;
            Require(item is { IsSelected: true, IsVisible: true } && item.DataContext == _page.SelectedRow &&
                AutomationProperties.GetHelpText(item) == _page.SelectedRow!.Pid &&
                AutomationProperties.GetName(item) == _page.SelectedRow.AccessibleName &&
                Children<TextBlock>(item).Any(t => t.Text == _page.SelectedRow.Pid && t.IsVisible),
                "Отличаются PID или доступное имя выбранной строки.");
        }
        _item = null;
        int realized = VisualTreeHelper.GetChildrenCount(Children<VirtualizingStackPanel>(_table).First());
        Require(realized > 0 && realized < _table.Items.Count, "Нарушена виртуализация строк.");
        return realized;
    }
}
