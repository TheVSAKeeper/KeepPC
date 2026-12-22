using KeepPC.Core;
using KeepPC.Windows;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal sealed class WindowsTimings : ISamplerObserver
{
    private static readonly SamplerStage[] Stages = Enum.GetValues<SamplerStage>().Except([SamplerStage.None]).ToArray();
    private readonly double[] _times = new double[Stages.Length];
    private readonly List<DiskTiming> _disks = [];
    private readonly List<Reading> _samples = [];
    private ThreadTimer _timer;
    private TimeSpan _paused;
    private int _stage, _attempts, _bytes, _adapters;
    private double _query, _parse, _graphics;
    private double? _temperature;
    private long _stageBytes;
    private double? _gcMs;

    internal long StageBytes { get; private set; }

    private sealed record Reading(DateTimeOffset CapturedAtUtc, double IntervalMs, int Processes, int Attempts, int SnapshotBytes,
        double QueryMs, double ParseMs, double CpuSensorMs, bool CpuAvailable, double? AdaptersMs, int GraphicsSensors,
        DiskTiming[] Disks, Dictionary<string, double> Stages, double TotalMs, double PauseMs, long ThreadBytes,
        int DiskCount, int DiskSensors, string Source);

    public void Begin(SamplerStage stage)
    {
        if (_stage != 0)
        {
            var cost = _timer.Read();
            _stageBytes += cost.ThreadBytes;
            _times[_stage - 1] = cost.ElapsedMs;
        }
        if (stage == SamplerStage.None)
        {
            Require(_stage == Stages.Length, "Не все этапы сбора были измерены.");
            _gcMs = (GC.GetTotalPauseDuration() - _paused).TotalMilliseconds;
            _stage = 0;
            return;
        }
        Require(_stage < Stages.Length && stage == Stages[_stage], "Нарушена последовательность этапов сбора.");
        if (_stage == 0)
        {
            Require(!_gcMs.HasValue, "Не записан предыдущий замер.");
            _disks.Clear();
            _attempts = _bytes = _adapters = 0;
            _query = _parse = _graphics = 0;
            _temperature = null;
            _stageBytes = 0;
            _paused = GC.GetTotalPauseDuration();
        }
        _stage++;
        _timer = new();
    }

    public void ProcessQuery(TimeSpan elapsed)
    {
        _attempts++;
        _query += elapsed.TotalMilliseconds;
    }

    public void ProcessParse(int bytes, TimeSpan elapsed) => (_bytes, _parse) = (bytes, elapsed.TotalMilliseconds);
    public void ProcessorTemperature(TimeSpan elapsed) => _temperature = elapsed.TotalMilliseconds;

    public void GraphicsAdapter(TimeSpan elapsed)
    {
        _adapters++;
        _graphics += elapsed.TotalMilliseconds;
    }

    public void DiskTemperature(DiskTiming timing) => _disks.Add(timing);

    internal void Capture(LiveSample sample)
    {
        Require(_stage == 0 && _gcMs.HasValue && _attempts > 0 && _bytes > 0 && _temperature.HasValue &&
            _adapters == sample.Devices.Graphics.Count, "Нет измерения системного вызова.");
        var disks = sample.PhysicalDisks.Where(d => d.MediaType == "SSD" || d.BusType == "NVMe").ToArray();
        Require(_disks.Count == disks.Length && _disks.Select(d => d.Number).Distinct().Count() == _disks.Count &&
            _disks.Zip(disks).All(p => uint.TryParse(p.Second.Name.Split(' ')[0], out var number) &&
                number == p.First.Number && p.First.Available == p.Second.TemperatureC.HasValue &&
                (!p.First.Available || (p.First.QueryMs.HasValue && p.First.Error == 0))),
            "Состав дисков или доступность датчиков не совпали с показаниями сборщика.");
        StageBytes += _stageBytes;
        _samples.Add(new(sample.CapturedAtUtc, sample.Elapsed.TotalMilliseconds, sample.Processes.Count, _attempts, _bytes,
            _query, _parse, _temperature!.Value, sample.Cpu.CoreTempMaxC.HasValue, _adapters == 0 ? null : _graphics,
            sample.Devices.Graphics.Count(g => g.TemperatureC.HasValue), [.. _disks],
            Stages.Zip(_times).ToDictionary(p => p.First.ToString(), p => p.Second),
            _times.Sum(), _gcMs!.Value, _stageBytes, sample.PhysicalDisks.Count,
            disks.Count(d => d.TemperatureC.HasValue), (sample.Devices.Traffic?.Source ?? NetworkSource.None).ToString()));
        _gcMs = null;
    }

    internal void Save(ProbeRun run)
    {
        Require(_samples.Count == run.Seconds, "Получены не все замеры Windows.");
        File.WriteAllLines(run.FileName("samples.jsonl"), _samples.Select(s => System.Text.Json.JsonSerializer.Serialize(s)));
        foreach (var stage in Stages)
            run.Timings("stage-" + stage, _samples.Select(s => s.Stages[stage.ToString()]).ToArray());
        run.Timings("sample", _samples.Select(s => s.TotalMs).ToArray());
        run.Timings("interval", _samples.Select(s => s.IntervalMs).ToArray());
        run.Timings("process-query", _samples.Select(s => s.QueryMs).ToArray());
        run.Timings("process-parse", _samples.Select(s => s.ParseMs).ToArray());
        run.Timings("cpu-sensor", _samples.Select(s => s.CpuSensorMs).ToArray());
        var graphics = _samples.Select(s => s.AdaptersMs).OfType<double>().ToArray();
        if (graphics.Length > 0) run.Timings("adapter-description", graphics);
        run.Record("snapshot", new { Attempts = _samples.Sum(s => s.Attempts), MaximumBytes = _samples.Max(s => s.SnapshotBytes) });
        var readings = _samples.SelectMany((s, index) => s.Disks.Select(disk => (index, disk)));
        foreach (var group in readings.GroupBy(p => p.disk.Number)) SaveDisk(run, group.Key, group.ToArray());
    }

    private static void SaveDisk(ProbeRun run, uint number, (int Index, DiskTiming Disk)[] sequence)
    {
        string key = $"disk-{number}";
        var readings = sequence.Select(p => p.Disk).ToArray();
        run.Timings(key + "-open", readings.Select(d => d.OpenMs).ToArray());
        var queries = readings.Select(d => d.QueryMs).OfType<double>().ToArray();
        if (queries.Length > 0) run.Timings(key + "-query", queries);
        var closed = readings.Select(d => d.CloseMs).OfType<double>().ToArray();
        Require(queries.Length == closed.Length, "Не совпали число запросов и закрытий диска.");
        if (closed.Length > 0) run.Timings(key + "-close", closed);
        var pairs = sequence.Zip(sequence.Skip(1)).Where(p => p.First.Index + 1 == p.Second.Index).ToArray();
        run.Record(key, new
        {
            Count = readings.Length,
            Available = readings.Count(d => d.Available),
            OpenFailures = readings.Length - queries.Length,
            Errors = readings.Where(d => d.Error != 0).GroupBy(d => d.Error).ToDictionary(g => g.Key, g => g.Count()),
            Lost = pairs.Count(p => p.First.Disk.Available && !p.Second.Disk.Available),
            Recovered = pairs.Count(p => !p.First.Disk.Available && p.Second.Disk.Available)
        });
    }
}
