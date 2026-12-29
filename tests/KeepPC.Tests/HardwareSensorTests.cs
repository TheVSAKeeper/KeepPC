using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using LibreHardwareMonitor.Hardware;

namespace KeepPC.Tests;

public sealed class HardwareSensorTests
{
    private static HistoryReport Report(Guid session, int sequence, double? value, bool slow = true)
    {
        var report = ShellTests.Report(session, sequence);
        var point = report.Samples.Single();
        SensorDevice[] devices = [new("cpu", "CPU", false, [
            new("cpu/t", "Package", "°C", value, 80), new("cpu/f", "Fan", "об/мин", 0)])];
        if (slow) devices = [.. devices, new("disk", "SSD", true, [new("disk/t", "Composite", "°C", value)])];
        return report with
        {
            OldestAvailableSequence = 1,
            Samples = [point with { Devices = point.Devices with { Sensors = new(point.CapturedAtUtc, devices, slow, false) } }]
        };
    }

    [Test]
    public async Task FilterSelectionPauseAndSlowSamplesFollowTheSameWindow()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sensors = new SensorsViewModel(dashboard) { Active = true };
        var session = Guid.NewGuid();
        dashboard.Display(Report(session, 1, 40));
        var cpu = sensors.Rows.Single(r => r.Device == "CPU");
        var disk = sensors.Rows.Single(r => r.Device == "SSD");
        sensors.Selected = disk;
        sensors.SetShiftPause(true);
        dashboard.Display(Report(session, 2, null, false));
        await Assert.That(cpu.Current).IsEqualTo("40");
        sensors.TogglePauseCommand.Execute(null);
        sensors.SetShiftPause(false);
        await Assert.That(sensors.Paused).IsTrue();
        sensors.TogglePauseCommand.Execute(null);
        await Assert.That(cpu.Current).IsEqualTo("–");
        await Assert.That(disk.Current).IsEqualTo("40");
        dashboard.Display(Report(session, 3, 80));
        await Assert.That(cpu.Warning).IsTrue();
        await Assert.That(cpu.Average).IsEqualTo("60");
        await Assert.That(sensors.Chart!.Values.Count).IsEqualTo(2);
        await Assert.That(sensors.Selected).IsSameReferenceAs(disk);
        sensors.Mode = 1;
        sensors.Search = "fan";
        await Assert.That(sensors.Rows.Single().Current).IsEqualTo("0");
        sensors.Search = "XYZ";
        await Assert.That(sensors.Chart).IsNull();
        await Assert.That(sensors.EmptyMessage).Contains("Совпадений нет");
    }

    [Test]
    public async Task ReopeningRetainsStatisticsButDoesNotPassOldDataOffAsNew()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sensors = new SensorsViewModel(dashboard) { Active = true };
        var session = Guid.NewGuid();
        dashboard.Display(Report(session, 1, 45));
        var request = dashboard.SensorRequest;
        sensors.Active = false;
        await Assert.That(dashboard.SensorRequest).IsNull();
        sensors.Active = true;
        await Assert.That(ReferenceEquals(request, dashboard.SensorRequest)).IsFalse();
        await Assert.That(sensors.Selected!.Current).IsEqualTo("–");
        dashboard.Display(Report(session, 2, 55));
        await Assert.That(sensors.Selected!.Average).IsEqualTo("50");
        dashboard.Display(Report(session, 303, 65));
        await Assert.That(sensors.Selected!.Minimum).IsEqualTo("65");
        dashboard.ShowError("Нет связи");
        await Assert.That(sensors.Rows.Length).IsEqualTo(0);
        dashboard.Display(Report(Guid.NewGuid(), 1, 0));
        await Assert.That(sensors.Selected!.Maximum).IsEqualTo("0");
    }

    [Test]
    public async Task FailedHardwareSourceLeavesStandardReadingsAvailable()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sensors = new SensorsViewModel(dashboard) { Active = true, Mode = 1 };
        var report = ShellTests.Report(Guid.NewGuid(), 1);
        var point = report.Samples.Single();
        var devices = point.Devices with { Sensors = new(point.CapturedAtUtc, [], true, true) };
        dashboard.Display(report with { Samples = [point with { Devices = devices }] });
        await Assert.That(sensors.Rows.Single(r => r.Name == "Загрузка").Current).IsEqualTo("1");
        await Assert.That(sensors.Status).Contains("недоступна");
    }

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
