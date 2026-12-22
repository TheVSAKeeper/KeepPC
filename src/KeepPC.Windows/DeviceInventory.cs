using System.Diagnostics;
using System.Runtime.InteropServices;
using KeepPC.Core;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

internal sealed class DeviceInventory(ISamplerObserver? observer = null) : IDisposable
{
    private readonly Dictionary<string, (string? Media, string? Bus, long? Capacity)> _disks = [];
    private readonly Dictionary<string, GraphicsAdapter> _graphics = [];
    internal NetworkAdapters Network { get; } = new();

    public CpuTopology? Topology { get; } = NativeCpuTopology.Read();
    public int? NominalMhz { get; } = ReadNominalMhz();

    // https://learn.microsoft.com/windows/win32/power/processor-power-information-str
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(int level, nint input, uint inputSize,
        [Out] ProcessorPowerInformation[] output, uint outputSize);

    private static int? ReadNominalMhz()
    {
        const int ProcessorInformation = 11;
        var count = GetActiveProcessorCount(ushort.MaxValue);
        if (count == 0) return null;
        var data = new ProcessorPowerInformation[count];
        var bytes = checked(count * (uint)Marshal.SizeOf<ProcessorPowerInformation>());
        if (CallNtPowerInformation(ProcessorInformation, 0, 0, data, bytes) != 0) return null;

        // A single aggregate performance ratio needs a common reference clock.
        var reference = data[0].MaxMhz;
        return reference is > 0 and <= int.MaxValue && data.All(cpu => cpu.MaxMhz == reference)
            ? (int)reference : null;
    }

    internal static CpuTopology? ParseTopology(ReadOnlySpan<byte> data, bool x3d) =>
        NativeCpuTopology.Parse(data, IntPtr.Size, x3d ? true : null);

    public void Dispose()
    {
        Network.Dispose();
        foreach (var adapter in _graphics.Values) adapter.Dispose();
    }

    public DeviceActivity Describe(DeviceActivity counters)
    {
        foreach (var id in _graphics.Keys.Except(counters.Graphics.Select(g => g.Id)).ToArray())
        {
            _graphics[id].Dispose();
            _graphics.Remove(id);
        }
        return new(Network.Read(counters.Network), counters.Graphics.Select(g =>
        {
            if (!_graphics.TryGetValue(g.Id, out var adapter))
            {
                adapter = new GraphicsAdapter(g.Id);
                _graphics.Add(g.Id, adapter);
            }
            long start = observer == null ? 0 : Stopwatch.GetTimestamp();
            var result = adapter.Describe(g);
            observer?.GraphicsAdapter(Stopwatch.GetElapsedTime(start));
            return result;
        }).ToArray());
    }

    public void RetainDisks(IEnumerable<string> names)
    {
        foreach (var missing in _disks.Keys.Except(names).ToArray()) _disks.Remove(missing);
    }

    public PhysicalDiskSummary Describe(PhysicalDiskSummary disk)
    {
        if (!_disks.TryGetValue(disk.Name, out var info))
            _disks[disk.Name] = info = ReadDisk(disk.Name);
        var temperature = info.Media == "SSD" || info.Bus == "NVMe" ? ReadTemperature(disk.Name) : default;
        return disk with
        {
            MediaType = info.Media,
            BusType = info.Bus,
            CapacityBytes = info.Capacity,
            TemperatureC = temperature.Value,
            TemperatureLimitC = temperature.Limit
        };
    }

    private readonly byte[] _temperature = new byte[512];

    private (double? Value, double? Limit) ReadTemperature(string name)
    {
        if (!uint.TryParse(name.Split(' ')[0], out var number)) return default;
        long start = observer == null ? 0 : Stopwatch.GetTimestamp();
        var handle = CreateFileW($@"\\.\PhysicalDrive{number}", 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        int error = observer != null && handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        long opened = observer == null ? 0 : Stopwatch.GetTimestamp();
        double? query = null;
        (double? Value, double? Limit) result = default;
        try
        {
            if (handle.IsInvalid) return default;
            bool success = DeviceIoControl(handle, 0x2D1400, [52, 0, 0], 12, _temperature,
                _temperature.Length, out uint size, 0);
            if (observer != null)
            {
                if (!success) error = Marshal.GetLastPInvokeError();
                query = Stopwatch.GetElapsedTime(opened).TotalMilliseconds;
            }
            if (success && size <= _temperature.Length) result = ReadSensor(_temperature.AsSpan(0, (int)size));
            return result;
        }
        finally
        {
            long closing = observer == null ? 0 : Stopwatch.GetTimestamp();
            handle.Dispose();
            observer?.DiskTemperature(new(number, Stopwatch.GetElapsedTime(start, opened).TotalMilliseconds,
                query, query.HasValue ? Stopwatch.GetElapsedTime(closing).TotalMilliseconds : null, error, result.Value.HasValue));
        }
    }

    internal static (double? Value, double? Limit) ReadSensor(ReadOnlySpan<byte> data)
    {
        // ntddstor.h: StorageDeviceTemperatureProperty, STORAGE_TEMPERATURE_DATA_DESCRIPTOR.
        if (data.Length < 40 || BitConverter.ToUInt16(data[12..]) == 0 || BitConverter.ToUInt16(data[24..]) != 0) return default;
        short value = BitConverter.ToInt16(data[26..]);
        short critical = BitConverter.ToInt16(data[8..]);
        return (value == short.MinValue ? null : value, critical > 0 ? critical : null);
    }

    private static (string?, string?, long?) ReadDisk(string name)
    {
        if (!uint.TryParse(name.Split(' ')[0], out var number)) return default;
        using var handle = CreateFileW($@"\\.\PhysicalDrive{number}", 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (handle.IsInvalid) return default;
        var buffer = new byte[512];
        // IOCTL_STORAGE_QUERY_PROPERTY: STORAGE_DEVICE_DESCRIPTOR and DEVICE_SEEK_PENALTY_DESCRIPTOR.
        bool Query(uint property, uint minimum) => DeviceIoControl(handle, 0x2D1400, [property, 0, 0], 12,
            buffer, buffer.Length, out uint size, 0) && size >= minimum;
        var bus = Query(0, 32) ? BitConverter.ToUInt32(buffer, 28) switch
        {
            1 => "SCSI",
            3 => "ATA",
            7 => "USB",
            8 => "RAID",
            10 => "SAS",
            11 => "SATA",
            12 => "SD",
            13 => "MMC",
            17 => "NVMe",
            _ => null
        } : null;
        var media = Query(7, 9) ? (buffer[8] != 0 ? "HDD" : "SSD") : null;
        // IOCTL_DISK_GET_DRIVE_GEOMETRY_EX returns DiskSize after DISK_GEOMETRY.
        long? capacity = DeviceIoControl(handle, 0x700a0, [], 0, buffer, buffer.Length, out uint size, 0) && size >= 32
            ? BitConverter.ToInt64(buffer, 24) : null;
        return (media, bus, capacity);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, uint[] query, int inputSize,
        [Out] byte[] buffer, int size, out uint returned, nint overlapped);
}
