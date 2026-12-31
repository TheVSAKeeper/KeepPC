using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

internal sealed class ProcessHistoryChart(HistoryMeasure measure, ChartSeries series, double? peak) : ObservableObject
{
    public HistoryMeasure Measure { get; } = measure;
    public ChartSeries Series { get; private set; } = series;
    public string Reading => Measure.Format(Series.Values[Series.Cursor]);
    public string Scale => $"до {Measure.Format(Series.Maximum)}";

    internal void FitScale(bool fit)
    {
        double maximum = ChartSeries.UpperBound(peak, fit && peak > 0 ? null : Series.Limit);
        if (maximum == Series.Maximum) return;
        Series = Series with { Maximum = maximum };
        OnPropertyChanged(nameof(Series));
        OnPropertyChanged(nameof(Scale));
    }

    internal void Seek(int index)
    {
        if (Series.Cursor == index) return;
        Series = Series with { Cursor = index };
        OnPropertyChanged(nameof(Series));
        OnPropertyChanged(nameof(Reading));
    }
}

internal sealed partial class ProcessHistoryViewModel(
    Func<ProcessQuery, CancellationToken, Task<ProcessReport>> read,
    ProcessMetric metric = ProcessMetric.Cpu, Func<Guid, ProcessStatistic, string?>? caption = null) : ObservableObject
{
    private ProcessReport? _period, _snapshot;
    private ProcessHistoryRow[] _all = [];
    private ProcessHistoryRow? _tracked;
    private Action? _cancel;
    private bool _changingCharts;
    private string? _error, _notice;
    private int _cursor, _mode;
    private bool _grouped, _notifying, _missingSelection;
    private string _search = "", _sort = "Peak";
    private bool _descending = true;
    private HistoryMeasure _measure = HistoryMeasure.All.Single(item => item.Key == metric);
    private HistoryDuration _duration = HistoryDuration.All[0];

    public IReadOnlyList<HistoryMeasure> Measures => HistoryMeasure.All;
    public IReadOnlyList<HistoryDuration> Durations => HistoryDuration.All;
    public IReadOnlyList<string> Modes { get; } = ["Период", "Замер", "Использование", "Архив"];
    public bool ShowingUsage { get; private set; }
    public bool ShowingArchive { get; private set; }
    public bool ShowingProcesses => !ShowingUsage && !ShowingArchive;
    public ArchiveViewModel? Archive { get; init; }
    public UsageViewModel? Usage { get; init; }
    public ProcessHistoryRow[] Rows { get; private set; } = [];
    public ProcessHistoryRow? Selected { get; private set; }
    private HistoryMeasure[]? _chosen;
    public IReadOnlyList<HistoryMeasure> Chosen => _chosen ?? [Measure];
    public ProcessHistoryChart[] Charts { get; private set; } = [];
    public bool Multiple => Chosen.Count > 1;
    public bool NoCharts => Chosen.Count == 0;
    public bool CanChooseCharts => !Busy || _changingCharts;
    public bool FitToPeak { get; private set; }
    public string ChartTitle => $"Графики ({Chosen.Count})";
    internal Task Pending { get; private set; } = Task.CompletedTask;
    private ProcessMoment[] Samples => _period?.Samples ?? [];
    private ProcessMoment? Point => Samples.Length > _cursor ? Samples[_cursor] : null;
    public int LastIndex => Math.Max(0, Samples.Length - 1);
    public bool HasPeriod => Samples.Length > 0;
    public bool AtSample => _mode == 1;
    public bool CanInspect => Selected?.Statistic.Pid != null && !Busy;
    public bool CanSeekPeak => _tracked?.HasPeak == true;
    public bool Busy => _cancel != null;
    public bool HasError => _error != null;
    public string Name => _tracked == null ? "Выберите процесс" : _tracked.Title +
        (_tracked.LastSeen is { } time && !AtSample ? $"  ·  Виден до {time}" : "");
    public string Time => Point is { } point ? (!AtSample && point.Sequence == _tracked?.Statistic.PeakSequence
        ? $"Пик в {Stamp(point)}" : Stamp(point)) : "";
    public string FirstTime => HasPeriod ? Stamp(Samples[0]) : "";
    public string LastTime => HasPeriod ? Stamp(Samples[^1]) : "";
    public string TotalTitle => _period?.TotalUnit == null ? "Замеры" : "Всего";
    public string Count => $"{Rows.Length} из {_all.Length}";
    public string Status => _error ?? (Busy ? "Чтение истории…" :
        _missingSelection ? "Этот запуск уже недоступен. Выберите другой процесс" : _notice ??
        (Rows.Length == 0 ? Search.Length > 0 ? "Совпадений нет" : "Нет данных о процессах за этот период" :
        AtSample && _tracked != null && !_all.Any(row => row.Id == _tracked.Id) ? "Выбранного запуска в замере нет" :
        _tracked == null ? "Выберите строку для графика" : $"Измерений по процессу   {_tracked.Coverage}"));
    public string FirstHeader => Header("Name", Grouped ? "Имя" : "Имя · PID");
    public string ValueHeader => Header("Value", AtSample ? "Замер" : "Среднее");
    public string PeakHeader => Header("Peak", "Пик");
    public string TimeHeader => Header("Time", "Когда");
    public string TotalHeader => Header("Total", TotalTitle);

    private string Stamp(ProcessMoment point) => point.CapturedAtUtc.LocalDateTime.ToString(
        Samples[0].CapturedAtUtc.LocalDateTime.Date != Samples[^1].CapturedAtUtc.LocalDateTime.Date
            ? "dd.MM HH:mm:ss" : "HH:mm:ss");

    private string Header(string key, string title) => key != _sort ? title : title + (_descending ? " ↓" : " ↑");

    public HistoryMeasure Measure
    {
        get => _measure;
        set
        {
            if (_notifying || value == null || value == _measure) return;
            _measure = value;
            Pending = ReloadAsync(keepPeriod: true);
        }
    }

    public HistoryDuration Duration
    {
        get => _duration;
        set
        {
            if (_notifying || value == null || value == _duration) return;
            _duration = value;
            Pending = ReloadAsync(keepPeriod: false);
        }
    }

    public bool Grouped
    {
        get => _grouped;
        set
        {
            if (_notifying || value == _grouped) return;
            _grouped = value;
            Pending = ReloadAsync(keepPeriod: true);
        }
    }

    public int Mode
    {
        get => ShowingArchive ? 3 : ShowingUsage ? 2 : _mode;
        set
        {
            if (_notifying || value is < 0 or > 3 || value == Mode) return;
            ShowingUsage = value == 2;
            ShowingArchive = value == 3;
            if (!ShowingProcesses || value == _mode || !HasPeriod) Notify();
            else Pending = ChangeModeAsync(value, _cursor);
        }
    }

    public int Cursor
    {
        get => _cursor;
        set
        {
            if (!_notifying && value != _cursor) Seek(value);
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (_notifying || value == _search) return;
            _search = value;
            Filter();
            Notify();
        }
    }

    internal Task OpenAsync(ProcessInstance? instance = null, ProcessWindow? at = null) =>
        Pending = ReloadAsync(false, instance, at);

    [RelayCommand]
    private Task RefreshAsync() => Pending = ReloadAsync(false);

    private Task ReloadAsync(bool keepPeriod, ProcessInstance? instance = null, ProcessWindow? at = null)
    {
        var before = _tracked;
        var range = keepPeriod ? _period?.Window : null;
        long? moment = at?.First ?? (keepPeriod && AtSample ? Point?.Sequence : null);
        if (at != null)
        {
            _mode = 1;
            _sort = "Value";
        }
        string? groupName = before?.Statistic.Name;
        var preferred = instance is { } run ? new HistoryIdentity(run.Pid, run.Started, null) : before?.Id;
        ClearPeriod();
        return RequestAsync(async token =>
        {
            var query = new ProcessQuery(Measure.Key, range.HasValue ? 0 : Duration.Seconds, ByName: Grouped) { Window = range };
            var report = await FetchAsync(query, token);
            if (at != null && at.Value.SessionId != report.SessionId) throw Missing();
            _period = report;
            if (moment.HasValue && !HasPeriod) throw Missing();
            if (!HasPeriod) return;
            _cursor = moment is long sequence ? Index(sequence) : LastIndex;
            if (range != null && report.Samples[0].Sequence > range.Value.First)
                _notice = "Начало периода уже вышло за пределы истории";
            else if (Samples.Any(p => !p.Available)) _notice = "До обновления сохранились только общие показатели";
            if (AtSample) await LoadMomentAsync(token);
            BuildRows();
            var match = _all.FirstOrDefault(row => row.Id == preferred);
            bool toggledGroup = before != null && Grouped != (before.Statistic.Pid == null);
            if (toggledGroup && groupName != null)
                match = _all.FirstOrDefault(row => string.Equals(row.Statistic.Name, groupName, StringComparison.OrdinalIgnoreCase));
            if (match == null && preferred != null)
            {
                _missingSelection = true;
                return;
            }
            var choice = match ?? Rows.FirstOrDefault(row => row.Statistic.Pid != 0 && row.HasPeak) ?? Rows.FirstOrDefault();
            if (choice != null) await PlotAsync(choice, token);
        });
    }

    private void ClearPeriod()
    {
        _period = _snapshot = null;
        _tracked = Selected = null;
        _all = Rows = [];
        Charts = [];
        _notice = null;
        _missingSelection = false;
        _cursor = 0;
    }

    private static InvalidOperationException Missing() => new("Замер недоступен. Обновите период.");

    private int Index(long sequence)
    {
        long index = sequence - Samples[0].Sequence;
        if (index < 0 || index >= Samples.Length || Samples[(int)index].Sequence != sequence) throw Missing();
        return (int)index;
    }

    private async Task LoadMomentAsync(CancellationToken token)
    {
        if (Point is not { Available: true } point) throw Missing();
        _snapshot = await FetchAsync(new ProcessQuery(Measure.Key, ByName: Grouped)
            .At(_period!.SampleKey(point.Sequence)), token);
    }

    internal void Seek(int index)
    {
        if (index < 0 || index >= Samples.Length) return;
        Pending = ChangeModeAsync(1, index);
    }

    private Task ChangeModeAsync(int mode, int index, ProcessHistoryRow? focus = null)
    {
        if (!HasPeriod) return Task.CompletedTask;
        if (_mode != mode)
        {
            _mode = mode;
            if (AtSample) _search = "";
            _sort = AtSample ? "Value" : "Peak";
            _descending = true;
        }
        _cursor = index;
        _snapshot = null;
        _all = Rows = [];
        Selected = null;
        foreach (var chart in Charts) chart.Seek(index);
        return RequestAsync(async token =>
        {
            if (AtSample) await LoadMomentAsync(token);
            BuildRows();
            var target = focus ?? _tracked;
            if (target != null && (Charts.Length != Chosen.Count || _tracked?.Id != target.Id)) await PlotAsync(target, token);
        });
    }

    [RelayCommand]
    private void Peak(ProcessHistoryRow? row)
    {
        row ??= _tracked;
        if (row?.Statistic.PeakSequence is not long peak || !HasPeriod) return;
        Pending = ChangeModeAsync(1, Index(peak), row);
    }

    internal void Select(ProcessHistoryRow row)
    {
        if (_notifying || !Rows.Contains(row) || _tracked?.Id == row.Id && Charts.Length == Chosen.Count) return;
        Pending = RequestAsync(token => PlotAsync(row, token));
    }

    private async Task PlotAsync(ProcessHistoryRow row, CancellationToken token)
    {
        _missingSelection = false;
        _tracked = row;
        if (!AtSample) _cursor = Index(row.Statistic.PeakSequence ?? row.Statistic.LastSequence);
        Selected = Rows.FirstOrDefault(r => r.Id == row.Id);
        Charts = [];
        Notify();
        await LoadChartsAsync(row, token);
    }

    internal void ChooseCharts(IEnumerable<HistoryMeasure> measures, bool? fitToPeak = null)
    {
        var selection = Measures.Intersect(measures).ToArray();
        if (!CanChooseCharts) return;
        FitToPeak = fitToPeak ?? FitToPeak;
        _chosen = selection.Length == 1 && selection[0] == Measure ? null : selection;
        if (_tracked is { } row)
            Pending = RequestAsync(token => LoadChartsAsync(row, token), changingCharts: true);
        else Notify();
    }

    private async Task LoadChartsAsync(ProcessHistoryRow row, CancellationToken token)
    {
        var chosen = Chosen;
        if (Charts.Any(chart => !chosen.Contains(chart.Measure)))
        {
            Charts = Charts.Where(chart => chosen.Contains(chart.Measure)).ToArray();
            OnPropertyChanged(nameof(Charts));
        }
        foreach (var chart in Charts) chart.FitScale(FitToPeak);
        if (Charts.Length == chosen.Count) return;
        var charts = new List<ProcessHistoryChart>();
        foreach (var measure in chosen)
        {
            var cached = Charts.FirstOrDefault(chart => chart.Measure == measure);
            var chart = cached ?? await LoadChartAsync(row, measure, token);
            chart.FitScale(FitToPeak);
            charts.Add(chart);
        }
        Charts = charts.ToArray();
    }

    private async Task<ProcessHistoryChart> LoadChartAsync(ProcessHistoryRow row, HistoryMeasure measure, CancellationToken token)
    {
        var report = await FetchAsync(new(measure.Key, ByName: Grouped)
        {
            Window = _period!.Window,
            Series = row.Statistic.Anchor
        }, token);
        var values = new double?[Samples.Length];
        double? peak = null;
        foreach (var sample in report.Samples)
        {
            values[Index(sample.Sequence)] = sample.Value;
            if (sample.Value is double reading && (peak == null || reading > peak)) peak = reading;
        }
        if (report.Window != _period.Window) _notice = "Начало периода уже вышло за пределы истории";
        var times = Samples;
        return new(measure, new ChartSeries(measure.Brush, values, [], ChartSeries.UpperBound(peak, report.UpperBound), Cursor)
        {
            Limit = report.UpperBound,
            SpeedScale = measure.Network && peak > 0,
            Timestamp = i => times[i].CapturedAtUtc.LocalDateTime.ToString("dd.MM HH:mm:ss"),
            Label = i => measure.Format(values[i]),
            BreakBefore = i => i > 0 && times[i].SessionElapsed - times[i - 1].SessionElapsed > times[i].Elapsed * 1.5
        }, peak);
    }

    private void BuildRows()
    {
        if (_period == null) return;
        var at = _snapshot?.Rows.ToDictionary(HistoryIdentity.For);
        var rows = new List<ProcessHistoryRow>(at?.Count ?? _period.Rows.Length);
        foreach (var statistic in _period.Rows)
        {
            var sample = at?.GetValueOrDefault(HistoryIdentity.For(statistic));
            if (AtSample && sample == null) continue;
            rows.Add(new(statistic, sample, _period, Measure, caption?.Invoke(_period.SessionId, statistic)));
        }
        _all = rows.ToArray();
        Filter();
    }

    [RelayCommand]
    private void Sort(string key)
    {
        _descending = _sort == key ? !_descending : key != "Name";
        _sort = key;
        Filter();
        Notify();
    }

    private void Filter()
    {
        string filter = Search.Trim();
        var rows = filter == "" ? _all.AsEnumerable() : _all.Where(r =>
            r.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || r.Detail.Contains(filter, StringComparison.OrdinalIgnoreCase));
        double? Number(ProcessHistoryRow row) => _sort switch
        {
            "Value" => AtSample ? row.AtSample : row.Statistic.Average,
            "Time" => row.Statistic.PeakSequence,
            "Total" => _period?.TotalUnit == null ? row.Statistic.Measured : row.Statistic.Total,
            _ => row.Statistic.Peak
        };
        var sorted = _sort == "Name"
            ? (_descending ? rows.OrderByDescending(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
                : rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase))
            : rows.OrderBy(r => Number(r) == null).ThenBy(r => _descending ? -Number(r) : Number(r));
        Rows = sorted.ThenBy(r => r.Statistic.Pid).ThenBy(r => r.Statistic.FirstSequence).ToArray();
        Selected = Rows.FirstOrDefault(row => row.Id == _tracked?.Id);
    }

    internal async Task<(ProcessLiveEntry Entry, DateTimeOffset Time, ProcessFamily Family)?> InspectAsync(ProcessHistoryRow row)
    {
        if (row.Statistic.Pid == null || _period == null || !Rows.Contains(row)) return null;
        (ProcessLiveEntry, DateTimeOffset, ProcessFamily)? result = null;
        await RequestAsync(async token =>
        {
            if (Charts.Length != Chosen.Count || _tracked?.Id != row.Id) await PlotAsync(row, token);
            var data = _snapshot ?? await FetchAsync(new ProcessQuery(Measure.Key)
                .At(_period.SampleKey(row.Statistic.PeakSequence ?? row.Statistic.LastSequence)), token);
            var entry = data.Snapshot?.FirstOrDefault(p => p.Pid == row.Statistic.Pid && p.StartedAtUtc == row.Statistic.StartedAtUtc);
            if (entry == null) throw Missing();
            result = (entry, data.Samples[0].CapturedAtUtc, ProcessFamily.From(entry, data.Snapshot!, _period));
        });
        return result;
    }

    private async Task<ProcessReport> FetchAsync(ProcessQuery query, CancellationToken token)
    {
        var report = await read(query, token);
        token.ThrowIfCancellationRequested();
        return report;
    }

    internal void Close()
    {
        _cancel?.Invoke();
        Usage?.Cancel();
        Archive?.Cancel();
    }

    private async Task RequestAsync(Func<CancellationToken, Task> action, bool changingCharts = false)
    {
        _cancel?.Invoke();
        using var request = new CancellationTokenSource();
        Action cancel = request.Cancel;
        _cancel = cancel;
        _changingCharts = changingCharts;
        _error = null;
        Notify();
        try { await action(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            if (!request.IsCancellationRequested)
                _error = ex is InvalidOperationException ? ex.Message : "Не удалось получить историю. Проверьте сборщик.";
        }
        finally
        {
            if (_cancel == cancel)
            {
                _cancel = null;
                Notify();
            }
        }
    }

    private void Notify()
    {
        _notifying = true;
        try { OnPropertyChanged(string.Empty); }
        finally { _notifying = false; }
    }
}
