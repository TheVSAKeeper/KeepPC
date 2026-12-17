using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using KeepPC.Core;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

internal sealed class DeviceInventory : IDisposable
{
    private readonly Dictionary<string, (string? Media, string? Bus)> _disks = [];
    private readonly Dictionary<string, GraphicsAdapter> _graphics = [];
    private Dictionary<string, bool>? _connections;

    public DeviceInventory() => NetworkChange.NetworkAddressChanged += OnNetworkChange;

    private void OnNetworkChange(object? sender, EventArgs args) => Interlocked.Exchange(ref _connections, null);

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChange;
        foreach (var adapter in _graphics.Values) adapter.Dispose();
    }

    private static Dictionary<string, bool> Connections()
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                var key = adapter.Description.Replace('(', '[').Replace(')', ']').Replace('/', '_').Replace('\\', '_').Replace('#', '_');
                result[key] = result.GetValueOrDefault(key) || adapter.OperationalStatus == OperationalStatus.Up;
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
        return new(counters.Network.Select(n => n with
        {
            Connected = connections.TryGetValue(n.Name, out var up) ? up : null
        }).ToArray(), counters.Graphics.Select(g =>
        {
            if (!_graphics.TryGetValue(g.Id, out var adapter))
                _graphics[g.Id] = adapter = new GraphicsAdapter(g.Id);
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
        return disk with { MediaType = info.Media, BusType = info.Bus };
    }

    private static (string?, string?) ReadDisk(string name)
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
        return (media, bus);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, uint[] query, int inputSize,
        [Out] byte[] buffer, int size, out uint returned, nint overlapped);
}
