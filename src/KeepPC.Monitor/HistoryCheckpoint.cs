using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeepPC.Core;

namespace KeepPC.Monitor;

internal sealed record HistoryCheckpoint(int Version, string Owner, Guid Boot, long Frequency,
    long StartTimestamp, long SavedTimestamp, long LastSequence, CheckpointSample[] Samples)
{
    internal const int Format = 1;

    internal void Validate(string owner, Guid boot, TimeProvider clock, long now)
    {
        if (Version != Format || Owner != owner || Boot != boot || boot == Guid.Empty ||
            Frequency != clock.TimestampFrequency || StartTimestamp < 0 || SavedTimestamp < StartTimestamp ||
            SavedTimestamp > now || LastSequence < 0 || LastSequence >= long.MaxValue - 1 || Samples == null)
            throw new InvalidDataException("Сохранённая история несовместима с текущим сборщиком.");

        long sequence = LastSequence - Samples.LongLength;
        long timestamp = StartTimestamp;
        if (sequence < 0) throw InvalidSample();
        foreach (var sample in Samples)
        {
            if (sample == null || sample.Sequence != ++sequence || sample.Timestamp < timestamp ||
                sample.Timestamp > SavedTimestamp || sample.SourceSessionId == Guid.Empty ||
                sample.CapturedAtUtc.Offset != TimeSpan.Zero || sample.CapturedAtUtc == default ||
                sample.Elapsed < TimeSpan.Zero || sample.ProcessCount < 0 || !sample.HasValidMeasurements())
                throw InvalidSample();
            timestamp = sample.Timestamp;
        }
    }

    private static InvalidDataException InvalidSample() => new("Сохранённая история содержит некорректный замер.");

    internal async Task SaveAsync(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                created = true;
                await JsonSerializer.SerializeAsync(stream, this, CheckpointJsonContext.Default.HistoryCheckpoint)
                    .ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    internal static async Task RestoreAsync(string path, SampleHistory history, string owner, Guid boot, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete,
            bufferSize: 4096, useAsync: true);
        var checkpoint = await JsonSerializer.DeserializeAsync(stream, CheckpointJsonContext.Default.HistoryCheckpoint, token)
            .ConfigureAwait(false) ?? throw InvalidSample();
        history.ValidateCheckpoint(checkpoint, owner, boot);
        token.ThrowIfCancellationRequested();
        File.Delete(path);
        history.Restore(checkpoint);
    }

    internal static async Task RestoreForCollectorAsync(string path, SampleHistory history, string owner, CancellationToken token)
    {
        try
        {
            await RestoreAsync(path, history, owner, WindowsBoot.GetIdentifier(), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            token.ThrowIfCancellationRequested();
            File.Move(path, path + "." + Guid.NewGuid().ToString("N") + ".rejected");
            throw;
        }
    }
}

internal sealed record CheckpointSample(long Sequence, long Timestamp, Guid SourceSessionId, bool StartsCollectorRun,
    DateTimeOffset CapturedAtUtc, TimeSpan Elapsed, CpuSummary Cpu, MemorySummary Memory, int ProcessCount,
    IReadOnlyList<PhysicalDiskSummary> Disks, IReadOnlyList<CheckpointNetwork> Network, IReadOnlyList<GraphicsActivity> Graphics)
{
    public NetworkAccounting? Traffic { get; init; }

    internal bool HasValidMeasurements() =>
        Cpu?.Processors != null && Cpu.Processors.All(p => p != null) &&
        (Cpu.Topology is not { } topology || topology.Groups != null && topology.Groups.All(g => g != null)) &&
        Memory != null && Disks != null && Disks.All(d => d?.Name != null) &&
        Network != null && Network.All(n => n?.Name != null) &&
        Graphics != null && Graphics.All(g => !string.IsNullOrEmpty(g?.Id)) &&
        (Traffic == null || Enum.IsDefined(Traffic.Source) && (Traffic.Unattributed == null ||
            Traffic.Unattributed is { Role: NetworkRole.None, ReceiveBitsPerSec: >= 0, SendBitsPerSec: >= 0 }));

    internal static CheckpointSample From(long timestamp, long sequence, Guid session, bool startsCollectorRun,
        DateTimeOffset captured, TimeSpan elapsed, CpuSummary cpu, MemorySummary memory,
        IReadOnlyList<PhysicalDiskSummary> disks, int processCount, DeviceActivity devices) =>
        new(sequence, timestamp, session, startsCollectorRun, captured, elapsed, cpu, memory, processCount, disks,
            devices.Network.Select(n => new CheckpointNetwork(n.Name, n.ReceiveBps, n.SendBps, n.Connected,
                n.LinkBps, n.ConnectionType)
            { External = n.External }).ToArray(), devices.Graphics)
        { Traffic = devices.Traffic };

    internal HistoryPoint ToPoint(TimeSpan sessionElapsed) =>
        new(Sequence, CapturedAtUtc, Elapsed, Cpu, Memory, Disks, ProcessCount, [], [], [], [])
        {
            SourceSessionId = SourceSessionId,
            StartsCollectorRun = StartsCollectorRun,
            IsRestored = true,
            SessionElapsed = sessionElapsed,
            Devices = new(Network.Select(n => new NetworkActivity(n.Name, n.ReceiveBps, n.SendBps, n.Connected,
                n.LinkBps, n.ConnectionType)
            { External = n.External }).ToArray(), Graphics)
            { Traffic = Traffic }
        };
}

internal sealed record CheckpointNetwork(string Name, double? ReceiveBps, double? SendBps, bool? Connected,
    long? LinkBps, string? ConnectionType)
{
    public bool? External { get; init; }
}

[JsonSourceGenerationOptions(RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = [typeof(FiniteMeasurementConverter)])]
[JsonSerializable(typeof(HistoryCheckpoint))]
internal sealed partial class CheckpointJsonContext : JsonSerializerContext;

internal sealed class FiniteMeasurementConverter : JsonConverter<double>
{
    public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out double value) || !double.IsFinite(value))
            throw new JsonException("Сохранённая история содержит некорректное число.");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
    {
        if (!double.IsFinite(value)) throw new JsonException("История содержит некорректное число.");
        writer.WriteNumberValue(value);
    }
}

internal static class WindowsBoot
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BootEnvironment
    {
        public Guid Identifier;
        public uint FirmwareType;
        public ulong BootFlags;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQuerySystemInformation(int informationClass, out BootEnvironment information,
        int informationLength, out int returnLength);

    internal static Guid GetIdentifier()
    {
        const int systemBootEnvironmentInformation = 90;
        int status = NtQuerySystemInformation(systemBootEnvironmentInformation, out var information,
            Marshal.SizeOf<BootEnvironment>(), out var length);
        if (status < 0 || length < Marshal.SizeOf<Guid>() || information.Identifier == Guid.Empty)
            throw new IOException("Не удалось определить текущую загрузку Windows.");
        return information.Identifier;
    }
}
