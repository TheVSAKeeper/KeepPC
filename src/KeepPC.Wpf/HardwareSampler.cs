using System.Diagnostics;
using KeepPC.Core;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Logging;
using SensorValue = KeepPC.Core.SensorValue;

namespace KeepPC.Wpf;

internal sealed class HardwareSampler(Func<object?> request, ILogger log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<ISensor, string> _identifiers = new(ReferenceEqualityComparer.Instance);
    private object? _owner;
    private Computer? _computer;
    private SensorFrame? _ready;
    private long _started;
    private long _slow;
    private bool _failed;

    internal SensorFrame? Take()
    {
        if (!_gate.Wait(0)) return null;
        var current = request();
        var result = ReferenceEquals(current, _owner) ? _ready : null;
        _ready = null;
        if (ReferenceEquals(current, _owner) && (current == null || _failed ||
            Stopwatch.GetElapsedTime(_started) < TimeSpan.FromSeconds(2)))
        {
            _gate.Release();
            return result;
        }
        _started = Stopwatch.GetTimestamp();
        _ = Task.Run(() =>
        {
            try { Capture(current); }
            finally { _gate.Release(); }
        });
        return result;
    }

    private void Capture(object? current)
    {
        if (!ReferenceEquals(current, _owner))
        {
            Close();
            _owner = current;
            _failed = false;
            _slow = 0;
        }
        if (current == null || !ReferenceEquals(request(), current) || _failed) return;
        try
        {
            if (_computer == null)
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMemoryEnabled = true,
                    IsMotherboardEnabled = true,
                    IsStorageEnabled = true
                };
                _computer.Open();
            }
            bool slow = _slow == 0 || Stopwatch.GetElapsedTime(_slow) >= TimeSpan.FromSeconds(30);
            if (slow) _slow = Stopwatch.GetTimestamp();
            var devices = new List<SensorDevice>();
            bool partial = false;
            foreach (var hardware in _computer.Hardware)
            {
                if (!ReferenceEquals(request(), current)) return;
                bool occasional = hardware.HardwareType is HardwareType.Storage or HardwareType.Memory;
                if (!occasional || slow) Read(hardware, occasional, devices, ref partial);
            }
            _ready = new(DateTimeOffset.UtcNow, devices.ToArray(), slow, partial);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Не удалось открыть аппаратные датчики");
            _ready = new(DateTimeOffset.UtcNow, [], true, true);
            _failed = true;
            Close();
        }
    }

    private void Read(IHardware hardware, bool slow, List<SensorDevice> devices, ref bool partial)
    {
        try
        {
            hardware.Update();
            var sensors = hardware.Sensors;
            var values = new List<SensorValue>(sensors.Length);
            foreach (var sensor in sensors)
            {
                string? unit = Unit(sensor.SensorType, sensor.Name);
                if (unit == null) continue;
                double? limit = null;
                if (sensor.SensorType == SensorType.Temperature)
                {
                    limit = (sensor as ISensorLimits)?.HighLimit ?? (sensor as ICriticalSensorLimits)?.CriticalHighLimit;
                    if (sensor.Name == "Composite Temperature")
                        limit ??= sensors.FirstOrDefault(s => s.Name == "Warning Temperature")?.Value;
                    if (hardware.HardwareType == HardwareType.Memory)
                        limit ??= sensors.FirstOrDefault(s => s.Name == "Thermal Sensor High Limit")?.Value;
                }
                if (!_identifiers.TryGetValue(sensor, out string? id))
                    _identifiers.Add(sensor, id = sensor.Identifier.ToString());
                values.Add(new(id, sensor.Name, unit,
                    sensor.Value is float v && float.IsFinite(v) ? v : null, limit is > 0 and < double.PositiveInfinity ? limit : null));
            }
            if (values.Count > 0)
            {
                string id = hardware.Identifier.ToString();
                string name = hardware.HardwareType == HardwareType.Storage
                    ? $"Диск {id[(id.LastIndexOf('/') + 1)..]} · {hardware.Name}" : hardware.Name;
                devices.Add(new(id, name, slow, values.ToArray()));
            }
        }
        catch (Exception ex)
        {
            partial = true;
            log.LogWarning(ex, "Не удалось прочитать датчики {Device}", hardware.Name);
        }
        foreach (var child in hardware.SubHardware) Read(child, slow, devices, ref partial);
    }

    internal static string? Unit(SensorType type, string name) => type switch
    {
        SensorType.Temperature when name.EndsWith(" Limit", StringComparison.Ordinal) ||
            name is "Temperature Sensor Resolution" or "Warning Temperature" or "Critical Temperature" => null,
        SensorType.Temperature => "°C",
        SensorType.Fan => "об/мин",
        SensorType.Voltage => "В",
        SensorType.Power => "Вт",
        SensorType.Current => "А",
        SensorType.Clock => "МГц",
        SensorType.Frequency => "Гц",
        SensorType.Control or SensorType.Level => "%",
        SensorType.Load when !name.StartsWith("D3D ", StringComparison.Ordinal) => "%",
        SensorType.Flow => "л/ч",
        SensorType.SmallData => "МБ",
        SensorType.Data => "ГБ",
        _ => null
    };

    private void Close()
    {
        try { _computer?.Close(); }
        catch (Exception ex) { log.LogWarning(ex, "Не удалось закрыть аппаратные датчики"); }
        _computer = null;
        _identifiers.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Dispose();
        if (_computer != null) await Task.Run(Close).ConfigureAwait(false);
    }
}
