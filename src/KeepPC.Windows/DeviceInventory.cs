using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using KeepPC.Core;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

internal sealed class DeviceInventory : IDisposable
{
    private readonly Dictionary<string, (string? Media, string? Bus, long? Capacity)> _disks = [];
    private readonly Dictionary<string, GraphicsAdapter> _graphics = [];
    private Dictionary<string, NetworkActivity>? _connections;

    public CpuTopology? Topology { get; } = ReadTopology();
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

    private static CpuTopology? ReadTopology()
    {
        const int All = 0xffff;
        int length = 0;
        GetLogicalProcessorInformationEx(All, null, ref length);
        if (length <= 0) return null;
        var buffer = new byte[length];
        if (!GetLogicalProcessorInformationEx(All, buffer, ref length)) return null;
        return ParseTopology(buffer.AsSpan(0, length), IsAmdX3D());
    }

    private static bool IsAmdX3D()
    {
        if (!System.Runtime.Intrinsics.X86.X86Base.IsSupported) return false;
        Span<byte> name = stackalloc byte[48];
        for (int i = 0; i < 3; i++)
        {
            var brand = System.Runtime.Intrinsics.X86.X86Base.CpuId(unchecked((int)0x80000002) + i, 0);
            MemoryMarshal.Write(name[(i * 16)..], in brand);
        }
        return name.IndexOf("AMD"u8) >= 0 && name.IndexOf("X3D"u8) >= 0;
    }

    internal static CpuTopology? ParseTopology(ReadOnlySpan<byte> remaining, bool x3d)
    {
        const int Core = 0, Cache = 2, Package = 3;
        var coresByMask = new List<(ushort Group, ulong Mask, int Core)>();
        var l3 = new List<(ushort Group, ulong Mask, uint Size)>();
        int cores = 0, sockets = 0;
        Span<long> caches = stackalloc long[4];
        caches.Clear();
        while (remaining.Length >= 8)
        {
            int size = BitConverter.ToInt32(remaining[4..]);
            if (size < 8 || size > remaining.Length) return null;
            switch (BitConverter.ToInt32(remaining))
            {
                case Core:
                    AddMasks(remaining[..size], 32, (group, mask) => coresByMask.Add((group, mask, cores)));
                    cores++;
                    break;
                case Package: sockets++; break;
                // CACHE_RELATIONSHIP follows the eight-byte relationship header.
                case Cache when size >= 16 && remaining[8] is >= 1 and <= 3:
                    uint bytes = BitConverter.ToUInt32(remaining[12..]);
                    caches[remaining[8]] += bytes;
                    if (remaining[8] == 3)
                        AddMasks(remaining[..size], 40, (group, mask) => l3.Add((group, mask, bytes)));
                    break;
            }
            remaining = remaining[size..];
        }
        if (cores == 0 || !remaining.IsEmpty) return null;
        var groups = coresByMask.Select(core =>
        {
            var cache = l3.Find(c => c.Group == core.Group && (c.Mask & core.Mask) == core.Mask);
            return new CoreAffinity(core.Group, core.Mask, core.Core, cache.Size > 0 ? cache.Size : null,
                x3d && cache.Size >= 96 * 1024 * 1024);
        }).ToArray();
        return new(cores, sockets, caches[1], caches[2], caches[3]) { Groups = groups };
    }

    // winnt.h: SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX, PROCESSOR_RELATIONSHIP and CACHE_RELATIONSHIP.
    private static void AddMasks(ReadOnlySpan<byte> record, int start, Action<ushort, ulong> add)
    {
        int stride = IntPtr.Size + 8;
        if (record.Length < start + stride) return;
        int count = BitConverter.ToUInt16(record[(start - 2)..]);
        if (count == 0 && start == 40) count = 1; // Older CACHE_RELATIONSHIP has one GroupMask.
        if (count > (record.Length - start) / stride) return;
        for (int i = 0; i < count; i++)
        {
            var item = record[(start + i * stride)..];
            ulong mask = IntPtr.Size == 8 ? BitConverter.ToUInt64(item) : BitConverter.ToUInt32(item);
            if (mask != 0) add(BitConverter.ToUInt16(item[IntPtr.Size..]), mask);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref int length);

    public DeviceInventory() => NetworkChange.NetworkAddressChanged += OnNetworkChange;

    private void OnNetworkChange(object? sender, EventArgs args) => Interlocked.Exchange(ref _connections, null);

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChange;
        foreach (var adapter in _graphics.Values) adapter.Dispose();
    }

    private static Dictionary<string, NetworkActivity> Connections()
    {
        var result = new Dictionary<string, NetworkActivity>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                var key = adapter.Description.Replace('(', '[').Replace(')', ']').Replace('/', '_').Replace('\\', '_').Replace('#', '_');
                if (result.GetValueOrDefault(key)?.Connected == true) continue;
                bool up = adapter.OperationalStatus == OperationalStatus.Up;
                result[key] = new(key, null, null, up);
                try
                {
                    string? address = null;
                    foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                        address = unicast.Address.ToString();
                        break;
                    }
                    result[key] = new(key, null, null, up, adapter.Speed > 0 ? adapter.Speed : null,
                        adapter.NetworkInterfaceType.ToString(), address);
                }
                catch (NetworkInformationException) { }
            }
        }
        catch (NetworkInformationException) { }
        return result;
    }

    public DeviceActivity Describe(DeviceActivity counters)
    {
        var connections = _connections ??= Connections();
        foreach (var id in _graphics.Keys.Except(counters.Graphics.Select(g => g.Id)).ToArray())
        {
            _graphics[id].Dispose();
            _graphics.Remove(id);
        }
        return new(counters.Network.Select(n => connections.TryGetValue(n.Name, out var link)
            ? link with { ReceiveBps = n.ReceiveBps, SendBps = n.SendBps } : n).ToArray(), counters.Graphics.Select(g =>
        {
            if (!_graphics.TryGetValue(g.Id, out var adapter))
            {
                adapter = new GraphicsAdapter(g.Id);
                _graphics.Add(g.Id, adapter);
            }
            return adapter.Describe(g);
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
        return disk with
        {
            MediaType = info.Media,
            BusType = info.Bus,
            CapacityBytes = info.Capacity,
            TemperatureC = info.Media == "SSD" || info.Bus == "NVMe" ? ReadTemperature(disk.Name) : null
        };
    }

    private readonly byte[] _temperature = new byte[512];

    private double? ReadTemperature(string name)
    {
        if (!uint.TryParse(name.Split(' ')[0], out var number)) return null;
        using var handle = CreateFileW($@"\\.\PhysicalDrive{number}", 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x2D1400, [52, 0, 0], 12, _temperature,
            _temperature.Length, out uint size, 0) || size > _temperature.Length) return null;
        return Temperature(_temperature.AsSpan(0, (int)size));
    }

    internal static double? Temperature(ReadOnlySpan<byte> data)
    {
        // ntddstor.h: StorageDeviceTemperatureProperty, STORAGE_TEMPERATURE_DATA_DESCRIPTOR.
        if (data.Length < 40 || BitConverter.ToUInt16(data[12..]) == 0 || BitConverter.ToUInt16(data[24..]) != 0) return null;
        short value = BitConverter.ToInt16(data[26..]);
        return value == short.MinValue ? null : value;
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, uint[] query, int inputSize,
        [Out] byte[] buffer, int size, out uint returned, nint overlapped);
}
