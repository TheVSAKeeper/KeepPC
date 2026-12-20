using System.Globalization;
using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Windows;

internal sealed class GraphicsAdapter : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter { public uint Low, High, Handle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public uint Handle, Type; public nint Data; public int Size; }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref QueryInfo query);
    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref uint handle);

    private uint _handle;
    private readonly int _index;
    private readonly string? _name;
    private readonly bool? _hardware;
    private readonly GraphicsLimits? _limits;
    private readonly nint _buffer;

    public GraphicsAdapter(string id)
    {
        var parts = id.Split('_');
        static bool Hex(string value, out uint number) => uint.TryParse(value.AsSpan(2), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out number);
        if (parts.Length != 5 || parts[1].Length < 3 || parts[2].Length < 3 ||
            !Hex(parts[1], out var high) || !Hex(parts[2], out var low) || !int.TryParse(parts[4], out _index)) return;
        var open = new OpenAdapter { Low = low, High = high };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return;
        _handle = open.Handle;
        _buffer = Marshal.AllocHGlobal(8192);
        // d3dkmthk.h: ADAPTERTYPE requires render support and excludes software and indirect displays.
        if (Query(15, 4)) _hardware = (Marshal.ReadInt32(_buffer) & 0x45) == 1;
        if (Query(65, 8192) || Query(66, 8192))
            _name = Marshal.PtrToStringUni(_buffer, 4096)?.Split('\0')[0];
        // d3dkmthk.h: D3DKMT_SEGMENTGROUPSIZEINFO.LegacyInfo is per physical adapter in a linked group.
        long video = 0, system = 0, shared = 0;
        if (QueryPhysical(42, 56))
        {
            video = Marshal.ReadInt64(_buffer, 8);
            system = Marshal.ReadInt64(_buffer, 16);
            shared = Marshal.ReadInt64(_buffer, 24);
        }
        // D3DKMT_ADAPTER_PERFDATACAPS reports RPM and tenths of a degree Celsius.
        bool caps = QueryPhysical(63, 40);
        _limits = Limits(video, system, shared, caps ? Marshal.ReadInt32(_buffer, 24) : 0,
            caps ? Marshal.ReadInt32(_buffer, 28) : 0);
    }

    internal static GraphicsLimits? Limits(long video, long system, long shared, int fan, int temperature)
    {
        double? dedicatedMb = video >= 0 && system >= 0 && (video > 0 || system > 0)
            ? video / 1048576d + system / 1048576d : null;
        if (dedicatedMb == null && shared <= 0 && fan <= 0 && temperature <= 0) return null;
        return new(dedicatedMb, shared > 0 ? shared / 1048576d : null,
            temperature > 0 ? temperature / 10d : null, fan > 0 ? fan : null);
    }

    private bool QueryPhysical(uint type, int size)
    {
        for (int i = 0; i < size; i += 8) Marshal.WriteInt64(_buffer, i, 0);
        Marshal.WriteInt32(_buffer, _index);
        return Query(type, size);
    }

    private bool Query(uint type, int size)
    {
        var query = new QueryInfo { Handle = _handle, Type = type, Data = _buffer, Size = size };
        return D3DKMTQueryAdapterInfo(ref query) == 0;
    }

    public GraphicsActivity Describe(GraphicsActivity value)
    {
        if (_handle == 0) return value;
        // d3dkmthk.h, D3DKMT_ADAPTER_PERFDATA. Clear fields that a driver may leave untouched.
        var adapter = value with { Name = _name, Hardware = _hardware, Limits = _limits };
        if (!QueryPhysical(62, 64)) return adapter;
        return adapter with
        {
            TemperatureC = Marshal.ReadInt32(_buffer, 56) is > 0 and var temp ? temp / 10d : null,
            MemoryMhz = Marshal.ReadInt64(_buffer, 8) is > 0 and var hz ? hz / 1e6 : null,
            FanRpm = Marshal.ReadInt32(_buffer, 48) is > 0 and var rpm ? rpm : null,
            PowerPct = Marshal.ReadInt32(_buffer, 52) is > 0 and var power ? power / 10d : null
        };
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        D3DKMTCloseAdapter(ref _handle);
        _handle = 0;
        Marshal.FreeHGlobal(_buffer);
    }
}
