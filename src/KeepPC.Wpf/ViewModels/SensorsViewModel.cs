using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Wpf.ViewModels;

public sealed partial class SensorsViewModel : ObservableObject
{
    private readonly DashboardViewModel _dashboard;
    private readonly PauseState _pause = new();
    private readonly Dictionary<(string DeviceId, string Id, string Device, string Name, string Unit), SensorRow> _rows = [];
    private Guid? _session;
    private long _consumed;
    private long _fast;
    private long _slow;
    private bool _hardware;
    private bool _partial;
    private long _opened;
    private long _first;
    private string _status = "Ожидание первого замера";

    internal SensorsViewModel(DashboardViewModel dashboard)
    {
        _dashboard = dashboard;
        dashboard.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) && dashboard.Report == null && _session != null) Refresh();
            else if (Active && (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(dashboard.Report))) Refresh();
        };
    }

    internal bool Active
    {
        get => _dashboard.SensorRequest != null;
        set
        {
            if (value == Active) return;
            _dashboard.SensorRequest = value ? new object() : null;
            if (value)
            {
                _opened = _dashboard.SensorReader || _session != _dashboard.Report?.SessionId ? 0 : _dashboard.LastSequence;
                Refresh(reopened: true);
            }
        }
    }

    private string? _deviceId;
    private string _overviewSearch = "";
    public IReadOnlyList<string> Modes { get; } = ["Обзор", "Нагрев", "Все"];
    public int Mode
    {
        get;
        set
        {
            if (value < 0 || !SetProperty(ref field, value)) return;
            OnPropertyChanged(nameof(Overview));
            Filter();
        }
    }

    public bool Overview => Mode == 0;
    [ObservableProperty] private bool _statistics;
    public bool InDevice => _deviceId != null;
    public SensorTile[] Tiles { get; private set => SetProperty(ref field, value); } = [];
    public string Summary => $"Устройств  {Tiles.Length}   ·   Датчиков  {Rows.Length}";

    [RelayCommand]
    private void OpenDevice(SensorTile tile)
    {
        _overviewSearch = Search;
        _deviceId = tile.Peak.DeviceId;
        OnPropertyChanged(nameof(InDevice));
        Search = "";
        Mode = 2;
        if (Rows.Contains(tile.Peak)) Selected = tile.Peak;
    }

    [RelayCommand]
    private void Back()
    {
        _deviceId = null;
        OnPropertyChanged(nameof(InDevice));
        Search = _overviewSearch;
        Mode = 0;
    }
    public string Search { get; set { if (SetProperty(ref field, value)) Filter(); } } = "";
    public SensorRow[] Rows { get; private set => SetProperty(ref field, value); } = [];
    public SensorRow? Selected
    {
        get;
        set { if (SetProperty(ref field, value)) ShowChart(); }
    }
    public ChartSeries? Chart { get; private set => SetProperty(ref field, value); }
    public string Detail => Selected?.Detail ?? "";
    public string EmptyMessage => Rows.Length > 0 ? "" : _rows.Count == 0 ? _status :
        Search.Trim().Length > 0 ? "Совпадений нет. Измените запрос." :
        "Температуры недоступны. Выберите «Все», чтобы увидеть другие датчики.";
    public string Time => Selected?.Time ?? "";
    public string Status => Paused ? $"Пауза   ·   {_status}" : _status;
    public bool Paused => _pause.Paused;
    public string PauseLabel => _pause.Label;

    internal void SetShiftPause(bool held)
    {
        if (_pause.SetShift(held)) PauseChanged();
    }

    [RelayCommand]
    private void TogglePause()
    {
        _pause.Toggle();
        PauseChanged();
    }

    private void PauseChanged()
    {
        if (Active && !Paused) Refresh();
        OnPropertyChanged(nameof(Paused));
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(Status));
    }

    private void Refresh(bool reopened = false)
    {
        var points = _dashboard.Points;
        if (_session != _dashboard.Report?.SessionId || _dashboard.Disconnected || points.Count == 0)
        {
            _session = _dashboard.Report?.SessionId;
            _rows.Clear();
            _consumed = _fast = _slow = _first = 0;
            if (!reopened) _opened = 0;
            _hardware = _partial = false;
            _pause.ClearManualPause();
            OnPropertyChanged(nameof(Paused));
            OnPropertyChanged(nameof(PauseLabel));
            Filter();
        }
        if (_dashboard.Disconnected || points.Count == 0)
        {
            _status = _dashboard.Disconnected ? _dashboard.Footer : "Ожидание первого замера";
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(EmptyMessage));
            return;
        }
        var last = points[^1];
        if (Paused || !reopened && last.Sequence <= _consumed) return;
        int first = points.Count - 1;
        while (first > 0 && (last.SessionElapsed - points[first - 1].SessionElapsed ??
            last.CapturedAtUtc - points[first - 1].CapturedAtUtc) <= TimeSpan.FromMinutes(5)) first--;
        int start = points.Count;
        while (start > first && points[start - 1].Sequence > _consumed) start--;
        if (!_hardware)
        {
            for (int i = start; i < points.Count; i++)
                if (points[i].Devices.Sensors != null)
                {
                    start = i;
                    break;
                }
        }
        bool changed = reopened || _first < points[first].Sequence;
        bool regroup = false;
        if (_hardware && _fast < points[first].Sequence)
        {
            _hardware = false;
            _rows.Clear();
            regroup = true;
        }
        for (int i = start; i < points.Count; i++)
        {
            var point = points[i];
            var frame = point.Devices.Sensors;
            if (frame == null && _hardware) continue;
            if (frame != null)
            {
                _partial = frame.Partial;
                if (frame.Devices.Length == 0 && frame.IncludesSlow) frame = null;
                if (_hardware != (frame != null))
                {
                    _rows.Clear();
                    regroup = true;
                    _hardware = frame != null;
                }
            }
            _fast = point.Sequence;
            if (frame == null || frame.IncludesSlow) _slow = point.Sequence;
            foreach (var device in frame?.Devices ?? Basic(point))
            {
                foreach (var reading in device.Values)
                {
                    var key = (device.Id, reading.Id, device.Name, reading.Name, reading.Unit);
                    if (!_rows.TryGetValue(key, out var row))
                    {
                        _rows.Add(key, row = new(device.Id, device.Name, reading, device.Slow));
                        regroup = true;
                    }
                    row.Add(point.Sequence, frame?.CapturedAtUtc ?? point.CapturedAtUtc, reading);
                }
            }
            changed = true;
        }
        _consumed = last.Sequence;
        if (!changed) return;
        _first = points[first].Sequence;
        bool waiting = _hardware && _fast <= _opened;
        foreach (var (key, row) in _rows)
        {
            long latest = row.Slow ? _slow : _fast;
            if (row.Update(_first, _hardware && latest <= _opened ? 0 : latest, _dashboard.Report?.Period ?? TimeSpan.Zero)) continue;
            _rows.Remove(key);
            regroup = true;
        }
        _status = waiting ? "Обновление датчиков…" : _partial ? "Часть датчиков недоступна" :
            _hardware && _dashboard.SensorReader ? "Последние показания из окна сборщика · 5 минут" : _hardware ? "Последние 5 минут" :
            _dashboard.SensorReader ? "Для полного списка откройте «Датчики» в окне сборщика" : "Поиск аппаратных датчиков…";
        OnPropertyChanged(nameof(Status));
        if (regroup) Filter();
        else
        {
            foreach (var tile in Tiles) tile.Refresh();
            ShowChart();
        }
    }

    private void Filter()
    {
        string query = Search.Trim();
        var rows = _rows.Values.Where(row => (Mode == 2 || row.Unit == "°C") &&
            (_deviceId == null || row.DeviceId == _deviceId) &&
            (query.Length == 0 || row.Device.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                row.Caption.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(row => row.Order)
            .ThenBy(row => row.Device, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.DeviceId, StringComparer.Ordinal)
            .ThenBy(row => row.Unit == "°C" ? "" : row.Unit, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < rows.Length; i++) rows[i].First = !InDevice && (i == 0 || rows[i - 1].DeviceId != rows[i].DeviceId);
        Tiles = Overview ? rows.GroupBy(r => r.DeviceId).Select(g => new SensorTile(g.ToArray())).ToArray() : [];
        OnPropertyChanged(nameof(Summary));
        var selected = Selected;
        if (!Rows.AsSpan().SequenceEqual(rows)) Rows = rows;
        var next = selected != null && rows.Contains(selected) ? selected : rows.FirstOrDefault();
        if (Selected == next) ShowChart();
        else Selected = next;
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private void ShowChart()
    {
        Chart = Overview ? null : Selected?.Plot();
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Time));
    }

    private static SensorDevice[] Basic(HistoryPoint p)
    {
        var devices = new List<SensorDevice>
        {
            new("cpu", "Процессор", false, [
                new("cpu-temperature", "Максимум Core Temp", "°C", p.Cpu.CoreTempMaxC, p.Cpu.CoreTempLimitC),
                new("cpu-load", "Загрузка", "%", p.Cpu.ProcessorTimePct),
                new("cpu-clock", "Средняя частота (оценка)", "МГц", p.Cpu.FrequencyMhz)])
        };
        foreach (var gpu in p.Devices.Graphics.Where(g => g.Hardware != false))
            devices.Add(new(gpu.Id, gpu.Name ?? gpu.Id, false, [
                new(gpu.Id + "/temp", "Графический процессор", "°C", gpu.TemperatureC, gpu.Limits?.TemperatureC),
                new(gpu.Id + "/fan", "Вентилятор", "об/мин", gpu.FanRpm),
                new(gpu.Id + "/power", "Мощность", "%", gpu.PowerPct),
                new(gpu.Id + "/memory", "Частота видеопамяти", "МГц", gpu.MemoryMhz)]));
        foreach (var disk in p.PhysicalDisks)
            devices.Add(new(disk.Name, "Диск " + disk.Name, false, [
                new(disk.Name, "Температура", "°C", disk.TemperatureC, disk.TemperatureLimitC)]));
        return devices.ToArray();
    }
}
