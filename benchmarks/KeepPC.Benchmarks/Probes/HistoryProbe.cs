using KeepPC.Core;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class HistoryProbe
{
    private const int ProcessCount = 300;
    private const int Samples = 10 * 3600;
    private const int Peak = 3601;
    private const int Restart = 7201;

    internal static Task RunAsync(ProbeRun run)
    {
        var rows = MonitorFixture.Processes(ProcessCount);
        var first = rows[^1] with { Name = rows[0].Name, ParentPid = 1, ParentName = rows[0].Name, CpuPct = 0 };
        rows[^1] = first;
        var sample = MonitorFixture.Sample(0, rows);
        LiveSample Frame(int i)
        {
            if (i == Peak) rows[^1] = first with { CpuPct = 88 };
            if (i == Peak + 1) rows[^1] = first;
            if (i == Restart) rows[^1] = first with { CpuPct = 2, StartedAtUtc = sample.CapturedAtUtc.AddSeconds(i - 1) };
            return sample with { CapturedAtUtc = sample.CapturedAtUtc.AddSeconds(i) };
        }
        long retained = HistoryFootprint.Measure(() =>
        {
            var history = run.Measure("capture", () => MonitorFixture.Capture(Samples, null, Frame));
            Check(run, history, first, rows[0]);
            return history;
        });
        run.Record("dataset", new { Samples, ProcessCount, RetainedManagedBytes = retained });
        return Task.CompletedTask;
    }

    private static void Check(ProbeRun run, SampleHistory history, ProcessLiveEntry first, ProcessLiveEntry parent)
    {
        ProcessReport Read(string name, ProcessQuery query) => run.Measure(name, () =>
            history.ReadProcesses(query, CancellationToken.None) ?? throw new InvalidOperationException("Замер не найден."));

        var query = new ProcessQuery(ProcessMetric.Cpu);
        var report = Read("period", query);
        var launch = report.Rows.Single(row => row.Pid == first.Pid && row.StartedAtUtc == first.StartedAtUtc);
        Require(report.Samples.Length == Samples && report.Rows.Length == ProcessCount + 1 &&
            launch.PeakSequence == Peak && launch.Peak == 88 && launch.LastSequence == Restart - 1 &&
            launch.ParentStartedAtUtc == parent.StartedAtUtc, "Не восстановлен первый запуск или его родитель.");
        var point = Read("peak", query.At(report.SampleKey(Peak)));
        Require(point.Rows.Length == ProcessCount && point.Snapshot!.Single(row => row.Pid == first.Pid).CpuRate == 88,
            "Неполный список на пике.");
        var series = Read("series", query with { Window = report.Window, Series = launch.Anchor });
        Require(series.Samples[Peak - 1].Value == 88 && series.Samples[Restart - 1].Value == null &&
            series.Samples[^1].Value == null, "График включает повторный запуск с тем же PID.");
        var groups = Read("groups", query with { ByName = true });
        Require(groups.Rows.Length == ProcessCount - 1 &&
            groups.Rows.Single(row => row.Name == first.Name).Peak == 88 + parent.CpuRate, "Неверная сумма по имени.");
        var recent = Read("recent", query with { Seconds = 900 });
        Require(recent.Rows.Length == ProcessCount && recent.Samples.Length == 900 &&
            recent.Rows.Single(row => row.Pid == first.Pid).Peak == 2, "Окно последних 15 минут сместилось.");
    }
}
