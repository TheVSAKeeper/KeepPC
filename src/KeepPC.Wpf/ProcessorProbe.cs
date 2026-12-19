using System.Diagnostics;
using KeepPC.Windows;

namespace KeepPC.Wpf;

internal sealed record ProcessorActivity(string Caption, params ProcessorTime[] Rows)
{
    internal static readonly ProcessorActivity NeedsAdministrator = new("Нужны права администратора.\nПерезапуск – в меню графика.");
}

internal sealed class ProcessorProbe(CancellationToken lifetime) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal Task DrainAsync() => _gate.WaitAsync();

    public void Dispose() => _gate.Dispose();

    public async Task<ProcessorActivity?> StartAsync(int group, int number, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(350), stop.Token);
            await _gate.WaitAsync(stop.Token);
            try
            {
                var result = await Task.Run(() => ProcessorTrace.MeasureAsync(group, number, stop.Token), stop.Token);
                if (result.Unavailable == ProcessorMeasurement.NeedsAdministrator) return ProcessorActivity.NeedsAdministrator;
                return new(result.Unavailable ?? $"При наведении · {result.StartedAtUtc?.LocalDateTime:HH:mm:ss} · 1 с", result.Rows);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            Trace.TraceWarning("Kernel scheduling trace: {0}", ex.Message);
            return new("Нет данных планировщика Windows");
        }
    }
}
