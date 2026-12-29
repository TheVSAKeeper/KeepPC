using KeepPC.Cli.Formatting;
using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;
using LibreHardwareMonitor.Hardware;

namespace KeepPC.Tests;

public sealed class HardwareSensorTests
{
    [Test]
    public async Task HottestReadingKeepsItsOwnTrendAndDeviceIdentity()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sensors = new SensorsViewModel(dashboard) { Active = true };
        var session = Guid.NewGuid();
        void Sample(int sequence, double? hotSpot)
        {
            var report = ShellTests.Report(session, sequence);
            var point = report.Samples.Single();
            var frame = new SensorFrame(point.CapturedAtUtc, [
                new("gpu/0", "Card", false, [
                    new("core", "Core", "°C", 60), new("hot", "Hot Spot", "°C", hotSpot, 85),
                    new("fan", "Fan", "об/мин", 1500)]),
                new("gpu/1", "Card", false, [new("core", "Core", "°C", 30)])], true, false);
            dashboard.Display(report with
            {
                OldestAvailableSequence = 1,
                Samples = [point with { Devices = point.Devices with { Sensors = frame } }]
            });
        }
        Sample(1, null);
        await Assert.That(sensors.Tiles.Length).IsEqualTo(2);
        var tile = sensors.Tiles[0];
        await Assert.That(tile.Peak.Name).IsEqualTo("Core");
        Sample(2, 88);
        await Assert.That(sensors.Tiles[0]).IsSameReferenceAs(tile);
        await Assert.That(tile.Peak.Name).IsEqualTo("Hot Spot");
        await Assert.That(tile.Peak.Range).IsEqualTo("Выше предела на 3 °C");
        await Assert.That(tile.Peak.History[0].Value).IsNull();
        sensors.Search = "Hot";
        sensors.OpenDeviceCommand.Execute(sensors.Tiles.Single());
        await Assert.That(sensors.Rows.Length).IsEqualTo(3);
        await Assert.That(sensors.Selected).IsSameReferenceAs(tile.Peak);
        Sample(3, 54);
        await Assert.That(sensors.Selected!.Name).IsEqualTo("Hot Spot");
        await Assert.That(sensors.Selected.Range).IsEqualTo("До предела 31 °C");
        sensors.Statistics = true;
        sensors.BackCommand.Execute(null);
        await Assert.That(sensors.Overview).IsTrue();
        await Assert.That(sensors.Search).IsEqualTo("Hot");
        sensors.Search = "";
        await Assert.That(sensors.Tiles[0].Peak.Name).IsEqualTo("Core");
        await Assert.That(sensors.Tiles[1].Peak.Current).IsEqualTo("30");
    }

    [Test]
    public async Task MissingReadingsAndPausesDoNotCreateAContinuousTrend()
    {
        var dashboard = new DashboardViewModel(new ShellTests.ClipboardDouble(), new());
        var sensors = new SensorsViewModel(dashboard) { Active = true };
        var session = Guid.NewGuid();
        dashboard.Display(Report(session, 1, 0));
        var cpu = sensors.Tiles.First().Peak;
        await Assert.That(cpu.Current).IsEqualTo("0");
        dashboard.Display(Report(session, 2, null));
        await Assert.That(cpu.Range).IsEqualTo("Нет показания");
        dashboard.Display(Report(session, 3, 40));
        sensors.SetShiftPause(true);
        dashboard.Display(Report(session, 100, 55));
        await Assert.That(cpu.Current).IsEqualTo("40");
        sensors.SetShiftPause(false);
        await Assert.That(cpu.BreakBefore(3)).IsTrue();
        sensors.Mode = 1;
        await Assert.That(sensors.Chart!.BreakBefore!(3)).IsTrue();
    }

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
        var sensors = new SensorsViewModel(dashboard) { Active = true, Mode = 1 };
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
        sensors.Mode = 2;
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
        var sensors = new SensorsViewModel(dashboard) { Active = true, Mode = 2 };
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
