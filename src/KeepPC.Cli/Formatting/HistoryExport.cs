using System.Text;
using System.Text.Json;
using KeepPC.Monitor;

namespace KeepPC.Cli.Formatting;

// Preserve the public HistoryReport JSON shape while consuming one batch at a time.
internal sealed class HistoryExport(HistoryReport header, IAsyncEnumerable<HistoryPoint> samples)
{
    // Copy only metadata so the first batch can be collected while later ones are written.
    public int Version { get; } = header.Version;
    public Guid SessionId { get; } = header.SessionId;
    public long LastSequence { get; } = header.LastSequence;
    public TimeSpan Period { get; } = header.Period;
    public TimeSpan Retention { get; } = header.Retention;
    public DateTimeOffset? OldestAvailableUtc { get; } = header.OldestAvailableUtc;
    public DateTimeOffset? LatestAvailableUtc { get; } = header.LatestAvailableUtc;
    public IAsyncEnumerable<HistoryPoint> Samples { get; } = samples;
    public bool SupportsWindowQuery { get; } = header.SupportsWindowQuery;
    public long? OldestAvailableSequence { get; } = header.OldestAvailableSequence;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WholeSession { get; } = header.WholeSession;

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
