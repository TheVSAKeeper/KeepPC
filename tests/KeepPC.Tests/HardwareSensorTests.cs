using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using LibreHardwareMonitor.Hardware;

namespace KeepPC.Tests;

public sealed class HardwareSensorTests
{
    [Test]
    [Arguments(SensorType.Temperature, "CCD1 (Tdie)", "°C")]
    [Arguments(SensorType.Temperature, "Thermal Sensor High Limit", null)]
    [Arguments(SensorType.Temperature, "Temperature Sensor Resolution", null)]
    [Arguments(SensorType.Temperature, "Critical Temperature", null)]
    [Arguments(SensorType.Fan, "Fan #1", "об/мин")]
    [Arguments(SensorType.Power, "Package", "Вт")]
    [Arguments(SensorType.Voltage, "Vcore", "В")]
    [Arguments(SensorType.Clock, "Memory", "МГц")]
    public async Task MapsMeasuredValuesOnly(SensorType type, string name, string? expected)
    {
        await Assert.That(HardwareSampler.Unit(type, name)).IsEqualTo(expected);
    }

    [Test]
    public async Task OnlyFreshReadingsEnterHistoryAndCliJson()
    {
        var session = new MonitorSession(Guid.NewGuid().ToString(), (_, _) =>
            [HistoryTests.Sample(1, 1), HistoryTests.Sample(2, 1)]);
        var frames = new List<HistoryReport>();
        var frame = new SensorFrame(DateTimeOffset.UnixEpoch,
            [new("board", "Board", false, [new("a", "Fan", "об/мин", 0), new("b", "Core", "°C", null)])], true, false);
        await session.RunAsync(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), 2, CancellationToken.None,
            frames.Add, readSensors: () => frames.Count == 0 ? frame : null);
        var values = frames[0].Samples.Single().Devices.Sensors!.Devices.Single().Values;
        await Assert.That(values[0].Value).IsEqualTo(0);
        await Assert.That(values[1].Value).IsNull();
        await Assert.That(ConsoleFormatter.ToJson(frames[0])).Contains("\"Sensors\"");
        await Assert.That(ConsoleFormatter.ToJson(frames[1])).DoesNotContain("\"Sensors\"");
    }
}
