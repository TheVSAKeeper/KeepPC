using System.Buffers.Binary;

namespace KeepPC.Monitor;

// The existing 12-byte request carries seconds, metric and the negotiated request kind.
// The fixed-size extension contains only flags, numeric identifiers and a session GUID.
internal static class ProcessProtocol
{
    internal const int Size = 52;

    [Flags]
    private enum Options
    {
        None = 0,
        ByName = 1,
        Snapshot = 2,
        Window = 4,
        Series = 8
    }

    internal static byte[] Encode(ProcessQuery query)
    {
        var request = new byte[Size];
        Options options = query.ByName ? Options.ByName : Options.None;
        if (query.Snapshot) options |= Options.Snapshot;
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), query.Pid);
        if (query.Window is { } range)
        {
            options |= Options.Window;
            range.SessionId.TryWriteBytes(request.AsSpan(8, 16));
            BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(24), range.First);
            BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(32), range.Last);
        }
        if (query.Series is { } row)
        {
            options |= Options.Series;
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(40), row.Pid);
            BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(44), row.Sequence);
        }
        BinaryPrimitives.WriteInt32LittleEndian(request, (int)options);
        return request;
    }

    internal static ProcessQuery Decode(HistoryQuery header, ReadOnlySpan<byte> request)
    {
        var options = (Options)BinaryPrimitives.ReadInt32LittleEndian(request);
        if ((options & ~(Options.ByName | Options.Snapshot | Options.Window | Options.Series)) != Options.None)
            throw new ArgumentOutOfRangeException(nameof(request));
        return new((ProcessMetric)header.Top, header.Seconds, BinaryPrimitives.ReadInt32LittleEndian(request[4..]),
            options.HasFlag(Options.ByName))
        {
            Snapshot = options.HasFlag(Options.Snapshot),
            Window = options.HasFlag(Options.Window) ? new(new Guid(request[8..24]),
                BinaryPrimitives.ReadInt64LittleEndian(request[24..]), BinaryPrimitives.ReadInt64LittleEndian(request[32..])) : null,
            Series = options.HasFlag(Options.Series) ? new(BinaryPrimitives.ReadInt32LittleEndian(request[40..]),
                BinaryPrimitives.ReadInt64LittleEndian(request[44..])) : null
        };
    }
}
