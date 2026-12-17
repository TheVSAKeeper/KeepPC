using KeepPC.Wpf.ViewModels;
using KeepShell.Bootstrap;
using KeepShell.Diagnostics;

namespace KeepPC.Wpf;

// Export aggregate facts only. Exception text, process details and host identifiers stay local.
public sealed class MonitorBundleSource(DashboardViewModel dashboard, UnhandledExceptionJournal exceptions)
    : IDiagnosticsBundleSource
{
    public IEnumerable<DiagnosticsEntry> Collect()
    {
        var report = dashboard.Report;
        var errors = exceptions.Snapshot();
        var state = dashboard.Disconnected ? "disconnected" : report?.LatestAvailableUtc == null ? "waiting" : "connected";
        yield return new DiagnosticsEntry("keeppc/collector.txt", FormattableString.Invariant(
            $"state={state}\nsequence={report?.LastSequence}\nperiodSeconds={report?.Period.TotalSeconds}\nretentionSeconds={report?.Retention.TotalSeconds}\n"));
        yield return new DiagnosticsEntry("keeppc/exceptions.txt",
            $"recorded={errors.Count}\nunhandled={errors.Count(item => !item.Handled)}\n");
    }
}
