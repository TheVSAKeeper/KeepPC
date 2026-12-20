using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class ChartRangeTests
{
    private static HistoryPoint Point()
    {
        var point = ShellTests.Report(Guid.NewGuid(), 1).Samples[0];
        return point with
        {
            Cpu = point.Cpu with { CoreTempMaxC = 62, CoreTempLimitC = 98, ProcessorUtilityPct = 109 },
            PhysicalDisks = [new("0", 12, 0, 0, 14, TemperatureC: 44) { TemperatureLimitC = 86 }],
            Devices = new([new("LAN", 100, 240, true, 1000000000)], [
                new("gpu", 15, 2048, TemperatureC: 40, SharedMb: 128,
                    Engines: new Dictionary<string, double> { ["3D"] = 15 }, FanRpm: 1200)
                { Limits = new(16384, 8192, 95, 3000) }])
        };
    }

    [Test]
    [Arguments("ram", "used", 32)]
    [Arguments("ram", "free", 32)]
    [Arguments("ram", "commit", 40)]
    [Arguments("cpu", "temperature", 98)]
    [Arguments("cpu", "utility", 109)]
    [Arguments("gpu", "dedicated", 16384)]
    [Arguments("gpu", "shared", 8192)]
    [Arguments("gpu", "combined", 24576)]
    [Arguments("gpu", "temperature", 95)]
    [Arguments("gpu", "fan", 3000)]
    [Arguments("gpu", "engine3D", 100)]
    [Arguments("disk0", "read", 12)]
    [Arguments("disk0", "temperature", 86)]
    [Arguments("netLAN", "receive", 100)]
    [Arguments("netLAN", "sum", 340)]
    public async Task DetailAndMiniaturesAgree(string key, string field, int maximum)
    {
        var point = Point();
        var row = new ResourceRow(Metric.Available(point).Single(m => m.Key == key), key, null);
        var mode = row.Fields.Modes.Single(m => m.Key == field);
        row.SetMiniMode(field);
        row.Update([point]);
        await Assert.That(row.Plot([point], mode, 0, null).Maximum).IsEqualTo((double)maximum);
        await Assert.That(row.MiniChart!.Maximum).IsEqualTo((double)maximum);
    }

    [Test]
    public async Task OverviewKeepsCapacitiesSeparateAndUsesMeasuredPeakForOldCollectors()
    {
        var point = Point();
        var row = new ResourceRow(Metric.Available(point).Single(m => m.Key == "gpu"), "gpu", null);
        var plot = row.GraphicsPlots.Single(p => p.Mode.Key == "dedicated");
        plot.Update(row, [point], 0);
        await Assert.That(plot.Value).IsEqualTo("2 / 16 ГБ");
        await Assert.That(plot.Chart!.Maximum).IsEqualTo(16384d);
        var gpu = point.Devices.Graphics[0] with { Limits = null };
        plot.Update(row, [point with { Devices = new([], [gpu]) }], 0);
        await Assert.That(plot.Chart!.Maximum).IsEqualTo(2048d);
        await Assert.That(plot.Value).Contains("авто");
    }
}
