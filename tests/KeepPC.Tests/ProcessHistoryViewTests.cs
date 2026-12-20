using KeepPC.Core;
using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;
using static KeepPC.Tests.HistoryTests;

namespace KeepPC.Tests;

public sealed class ProcessHistoryViewTests
{
    private readonly Clock _clock = new();
    private readonly SampleHistory _history;
    private readonly ProcessHistoryViewModel _page;
    private readonly ProcessLiveEntry _editor = Sample(4, 8).Processes[0] with
    {
        StartedAtUtc = DateTimeOffset.UnixEpoch,
        Name = "Editor",
        ParentName = "Terminal",
        ParentPid = 13
    };

    public ProcessHistoryViewTests()
    {
        _history = new(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5), _clock);
        _page = new((query, token) => Task.FromResult(Read(query, token)));
        Add(_editor, _editor with { Name = "Worker", Pid = 9, CpuPct = 9 });
        Add(_editor with { CpuPct = 24 }, _editor with { Pid = 10, CpuPct = 12 });
        Add(_editor with { StartedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(3), CpuPct = 3 });
    }

    private ProcessReport Read(ProcessQuery query, CancellationToken token) =>
        _history.ReadProcesses(query, token) ?? throw new InvalidOperationException("Замер недоступен");

    private void Add(params ProcessLiveEntry[] rows)
    {
        _clock.Seconds++;
        _history.Append(Sample(80, 8) with { CapturedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(_clock.Seconds), Processes = rows });
    }

    [Test]
    public async Task JumpToPeakShowsAllProcessesFromThatPointAndOriginalProperties()
    {
        await _page.OpenAsync(ProcessInstance.From(_editor));
        await Assert.That(_page.Rows.Length).IsEqualTo(4);
        await Assert.That(_page.Selected!.Statistic.PeakSequence).IsEqualTo(2L);
        var properties = await _page.InspectAsync(_page.Selected);
        await Assert.That(properties?.Entry.CpuRate).IsEqualTo(24d);
        await Assert.That(_page.Chart!.Maximum).IsEqualTo(100d);
        await Assert.That(_page.Chart.Values.ToArray()).IsEquivalentTo(new double?[] { 4, 24, null });
        _page.Search = "8";
        _page.SortCommand.Execute("Name");
        await Assert.That(_page.Selected!.Statistic.StartedAtUtc).IsEqualTo(_editor.StartedAtUtc);
        _page.PeakCommand.Execute(null);
        await Assert.That(_page.AtSample).IsTrue();
        await Assert.That(_page.Rows.Length).IsEqualTo(2);
        await Assert.That(_page.Cursor).IsEqualTo(1);
        await Assert.That(_page.Selected!.AtSample).IsEqualTo(24d);
        var original = await _page.InspectAsync(_page.Selected);
        await Assert.That(original?.Entry.StartedAtUtc).IsEqualTo(_editor.StartedAtUtc);
        await Assert.That(original?.Family.Children.Length).IsEqualTo(0);
        _page.Seek(2);
        await Assert.That(_page.Selected).IsNull();
        await Assert.That(_page.Rows.Single().AtSample).IsEqualTo(3d);
        await Assert.That(_page.Reading).IsEqualTo("–");
        _page.Mode = 0;
        await Assert.That(_page.Selected!.Statistic.Peak).IsEqualTo(24d);
    }

    [Test]
    public async Task ChangingMetricAndGroupingKeepsTheOriginalPeriod()
    {
        await _page.OpenAsync();
        Add(_editor with { CpuPct = 100, WorkingSetMb = 5000 });
        _page.Grouped = true;
        await Assert.That(_page.LastIndex).IsEqualTo(2);
        await Assert.That(_page.Rows.Length).IsEqualTo(2);
        await Assert.That(_page.Selected!.Statistic.Peak).IsEqualTo(36d);
        _page.Measure = _page.Measures.Single(m => m.Key == ProcessMetric.WorkingSet);
        await Assert.That(_page.Selected!.Statistic.Peak).IsEqualTo(20d);
        await Assert.That(_page.Chart!.Maximum).IsEqualTo(32768d);
        await Assert.That(_page.TotalTitle).IsEqualTo("Замеры");
        await _page.RefreshCommand.ExecuteAsync(null);
        await Assert.That(_page.LastIndex).IsEqualTo(3);
        await Assert.That(_page.Selected!.Statistic.Peak).IsEqualTo(5000d);
    }

    [Test]
    public async Task OpeningFromGraphSelectsExactSampleAndNeverShiftsAStaleKey()
    {
        var report = Read(new(ProcessMetric.Cpu), CancellationToken.None);
        await _page.OpenAsync(at: new(report.SessionId, 1, 1));
        await Assert.That(_page.Cursor).IsEqualTo(0);
        await Assert.That(_page.Rows[0].Statistic.Name).IsEqualTo("Worker");
        _clock.Seconds = 301;
        _page.Seek(0);
        await Assert.That(_page.HasError).IsTrue();
        await Assert.That(_page.Rows.Length).IsEqualTo(0);
        await _page.OpenAsync(at: new(Guid.NewGuid(), 2, 2));
        await Assert.That(_page.HasError).IsTrue();
        await Assert.That(_page.Rows.Length).IsEqualTo(0);
    }

    [Test]
    public async Task RefreshDoesNotSwitchToAReusedPid()
    {
        await _page.OpenAsync(ProcessInstance.From(_editor));
        _clock.Seconds = 302;
        await _page.RefreshCommand.ExecuteAsync(null);
        await Assert.That(_page.Rows.Single().Statistic.Pid).IsEqualTo(8);
        await Assert.That(_page.Selected).IsNull();
        await Assert.That(_page.Chart).IsNull();
        await Assert.That(_page.Status).Contains("недоступен");
    }

    [Test]
    public async Task OlderReplyCannotReplaceTheNextSelection()
    {
        var first = new TaskCompletionSource<ProcessReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new ProcessHistoryViewModel((query, token) => query.Snapshot && query.Window?.First == 1
            ? first.Task : Task.FromResult(Read(query, token)));
        await page.OpenAsync();
        page.Seek(0);
        var slow = page.Pending;
        page.Seek(1);
        var period = Read(new(ProcessMetric.Cpu), CancellationToken.None);
        first.SetResult(Read(new ProcessQuery(ProcessMetric.Cpu).At(period.SampleKey(1)), CancellationToken.None));
        await slow;
        await Assert.That(page.Cursor).IsEqualTo(1);
        await Assert.That(page.Selected!.AtSample).IsEqualTo(24d);
        await Assert.That(page.Busy).IsFalse();
    }
}
