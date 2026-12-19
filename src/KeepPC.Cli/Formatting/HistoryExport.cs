using System.Text;
using System.Text.Json;
using KeepPC.Monitor;

namespace KeepPC.Cli.Formatting;

// Preserve the public HistoryReport JSON shape while consuming one batch at a time.
internal sealed class HistoryExport(HistoryReport header, IAsyncEnumerable<HistoryPoint> samples)
{
    public int Version => header.Version;
    public Guid SessionId => header.SessionId;
    public long LastSequence => header.LastSequence;
    public TimeSpan Period => header.Period;
    public TimeSpan Retention => header.Retention;
    public DateTimeOffset? OldestAvailableUtc => header.OldestAvailableUtc;
    public DateTimeOffset? LatestAvailableUtc => header.LatestAvailableUtc;
    public IAsyncEnumerable<HistoryPoint> Samples => samples;
    public bool SupportsWindowQuery => header.SupportsWindowQuery;
    public long? OldestAvailableSequence => header.OldestAvailableSequence;

    internal static async Task WriteAsync(Stream output, IAsyncEnumerable<HistoryReport> reports, CancellationToken token)
    {
        await using var batches = reports.WithCancellation(token).ConfigureAwait(false).GetAsyncEnumerator();
        if (!await batches.MoveNextAsync())
            throw new InvalidDataException("Сборщик не вернул историю.");

        async IAsyncEnumerable<HistoryPoint> PointsAsync()
        {
            do
            {
                foreach (var point in batches.Current.Samples)
                {
                    token.ThrowIfCancellationRequested();
                    yield return point;
                }
            } while (await batches.MoveNextAsync());
        }

        var export = new HistoryExport(batches.Current, PointsAsync());
        await JsonSerializer.SerializeAsync(output, export, ReportJsonContext.Default.HistoryExport, token).ConfigureAwait(false);
        await output.WriteAsync(Encoding.UTF8.GetBytes(Environment.NewLine), token).ConfigureAwait(false);
    }
}
