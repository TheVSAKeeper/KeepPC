using System.Buffers;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

public static class Win32
{
    internal const uint Th32csSnapProcess = 0x00000002;
    internal const uint ScManagerEnumerateService = 0x0004;
    internal const uint ServiceQueryConfig = 0x0001;
    internal const uint ServiceKernelDriver = 0x00000001;
    internal const uint ServiceFileSystemDriver = 0x00000002;
    internal const uint ServiceWin32OwnProcess = 0x00000010;
    internal const uint ServiceWin32ShareProcess = 0x00000020;
    internal const uint ServiceStateAll = 0x00000003;
    internal const uint ScEnumProcessInfo = 0;
    internal const uint PdhFmtDouble = 0x00000200;
    internal const uint PdhFmtNoCap100 = 0x00008000;
    internal const uint PdhMoreData = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdhFmtCounterValueItem
    {
        public nint NamePtr;
        public PdhFmtCounterValue FmtValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatusProcess
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EnumServiceStatusProcess
    {
        public nint ServiceNamePtr;
        public nint DisplayNamePtr;
        public ServiceStatusProcess Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryServiceConfigStruct
    {
        public uint ServiceType;
        public uint StartType;
        public uint ErrorControl;
        public nint BinaryPathNamePtr;
        public nint LoadOrderGroupPtr;
        public uint TagId;
        public nint DependenciesPtr;
        public nint ServiceStartNamePtr;
        public nint DisplayNamePtr;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32FirstW(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool Process32NextW(nint snapshot, ref ProcessEntry32 entry);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    internal static extern uint PdhOpenQueryW(string? dataSource, nint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    internal static extern uint PdhAddEnglishCounterW(nint query, string fullCounterPath, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    internal static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    internal static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    internal static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint itemBuffer);

    [DllImport("pdh.dll")]
    internal static extern uint PdhCloseQuery(nint query);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern nint OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    internal static extern nint OpenServiceW(nint scmHandle, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseServiceHandle(nint handle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumServicesStatusExW(
        nint scmHandle,
        uint infoLevel,
        uint serviceType,
        uint serviceState,
        nint services,
        uint bufSize,
        out uint bytesNeeded,
        out uint servicesReturned,
        ref uint resumeHandle,
        string? groupName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceConfigW(
        nint serviceHandle,
        nint serviceConfig,
        uint bufSize,
        out uint bytesNeeded);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] path, ref uint size);

    public static string? ProcessImagePath(SafeProcessHandle process)
    {
        const int InsufficientBuffer = 122;
        int capacity = 260;
        while (true)
        {
            var path = ArrayPool<char>.Shared.Rent(capacity);
            try
            {
                uint size = (uint)path.Length;
                if (QueryFullProcessImageNameW(process, 0, path, ref size)) return new(path, 0, (int)size);
                if (Marshal.GetLastPInvokeError() != InsufficientBuffer) return null;
                capacity = checked(path.Length * 2);
            }
            finally { ArrayPool<char>.Shared.Return(path, clearArray: true); }
        }
    }

    public static Dictionary<int, (int ParentPid, int Threads)> GetProcessParentMap()
    {
        var map = new Dictionary<int, (int, int)>();
        var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == nint.Zero || snap == -1)
        {
            return map;
        }

        try
        {
            var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32FirstW(snap, ref entry))
            {
                return map;
            }

            do
            {
                map[(int)entry.ProcessId] = ((int)entry.ParentProcessId, (int)entry.Threads);
            }
            while (Process32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return map;
    }

    internal static MemoryStatusEx GetMemoryStatus()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        return status;
    }

    public static List<ServiceEntry> EnumerateServices(bool driversOnly) => EnumerateServices(driversOnly, out _);

    public static List<ServiceEntry> EnumerateServices(bool driversOnly, out bool complete)
    {
        complete = false;
        var result = new List<ServiceEntry>();
        var scm = OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (scm == nint.Zero)
        {
            return result;
        }

        try
        {
            var svcType = driversOnly
                ? ServiceKernelDriver | ServiceFileSystemDriver
                : ServiceWin32OwnProcess | ServiceWin32ShareProcess;
            uint resume = 0;
            bool empty = EnumServicesStatusExW(scm, ScEnumProcessInfo, svcType, ServiceStateAll, nint.Zero, 0, out var needed, out _, ref resume, null);
            if (needed == 0)
            {
                complete = empty;
                return result;
            }

            var buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                resume = 0;
                if (!EnumServicesStatusExW(scm, ScEnumProcessInfo, svcType, ServiceStateAll, buf, needed, out _, out var count, ref resume, null))
                {
                    return result;
                }

                complete = true;
                var itemSize = Marshal.SizeOf<EnumServiceStatusProcess>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<EnumServiceStatusProcess>(buf + i * itemSize);
                    var name = Marshal.PtrToStringUni(item.ServiceNamePtr) ?? string.Empty;
                    var display = Marshal.PtrToStringUni(item.DisplayNamePtr) ?? string.Empty;
                    var state = item.Status.CurrentState switch
                    {
                        1 => "Stopped",
                        4 => "Running",
                        2 => "StartPending",
                        3 => "StopPending",
                        _ => item.Status.CurrentState.ToString()
                    };
                    var (startMode, path) = QueryStartAndPath(scm, name);
                    result.Add(new ServiceEntry(name, display, state, startMode, (int)item.Status.ProcessId, path));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return result;
    }

    private static (string StartMode, string Path) QueryStartAndPath(nint scm, string name)
    {
        var h = OpenServiceW(scm, name, ServiceQueryConfig);
        if (h == nint.Zero)
        {
            return ("Unknown", string.Empty);
        }

        try
        {
            QueryServiceConfigW(h, nint.Zero, 0, out var needed);
            if (needed == 0)
            {
                return ("Unknown", string.Empty);
            }

            var buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!QueryServiceConfigW(h, buf, needed, out _))
                {
                    return ("Unknown", string.Empty);
                }

                var cfg = Marshal.PtrToStructure<QueryServiceConfigStruct>(buf);
                var start = cfg.StartType switch
                {
                    0 => "Boot",
                    1 => "System",
                    2 => "Auto",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => cfg.StartType.ToString()
                };
                var path = Marshal.PtrToStringUni(cfg.BinaryPathNamePtr) ?? string.Empty;
                return (start, path);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            CloseServiceHandle(h);
        }
    }

    public sealed record ServiceEntry(string Name, string DisplayName, string State, string StartMode, int ProcessId, string Path);
}

internal sealed class PdhSampler : IDisposable
{
    private nint _query;
    private readonly Dictionary<string, nint> _counters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Dictionary<string, double> Values, Dictionary<string, double>? Spare)> _arrays =
        new(StringComparer.OrdinalIgnoreCase);
    private byte[] _buffer = [];

    internal PdhSampler()
    {
        if (Win32.PdhOpenQueryW(null, nint.Zero, out _query) != 0)
        {
            _query = nint.Zero;
        }
    }

    internal void Add(string key, string englishPath)
    {
        if (_query == nint.Zero)
        {
            return;
        }

        if (Win32.PdhAddEnglishCounterW(_query, englishPath, nint.Zero, out var handle) == 0)
        {
            _counters[key] = handle;
        }
    }

    private bool _collected;

    internal void Collect()
    {
        _collected = _query != nint.Zero && Win32.PdhCollectQueryData(_query) == 0;
    }

    internal double? ReadScalar(string key, bool allowAbove100 = false)
    {
        if (!_collected || !_counters.TryGetValue(key, out var handle))
        {
            return null;
        }

        var format = Win32.PdhFmtDouble | (allowAbove100 ? Win32.PdhFmtNoCap100 : 0u);
        var status = Win32.PdhGetFormattedCounterValue(handle, format, out _, out var value);
        return status == 0 && value.CStatus is 0 or 1 ? value.DoubleValue : null;
    }

    // The span expires on the next read. The original base is for offsets only, never dereference it.
    internal readonly ref struct CounterBuffer(string key, ReadOnlySpan<byte> bytes, nint address, uint count)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        internal string Key => key;
        internal bool IsEmpty => _bytes.IsEmpty;
        internal Dictionary<string, double> Parse(Dictionary<string, double>? previous = null,
            Dictionary<string, double>? destination = null) => ParseArray(_bytes, address, count, previous, destination);
    }

    // The returned dictionary is for building this sample only. The other buffer supplies reusable names.
    internal IReadOnlyDictionary<string, double> ReadArray(string key) => Decode(ReadBuffer(key));

    internal IReadOnlyDictionary<string, double> Decode(CounterBuffer buffer)
    {
        _arrays.Remove(buffer.Key, out var previous);
        if (buffer.IsEmpty) return ReadOnlyDictionary<string, double>.Empty;
        var result = buffer.Parse(previous.Values, previous.Spare);
        _arrays[buffer.Key] = (result, previous.Values);
        return result;
    }

    internal unsafe CounterBuffer ReadBuffer(string key)
    {
        var empty = new CounterBuffer(key, [], 0, 0);
        if (!_collected || !_counters.TryGetValue(key, out var handle))
            return empty;

        uint size = 0;
        var status = Win32.PdhGetFormattedCounterArrayW(handle, Win32.PdhFmtDouble, ref size, out _, nint.Zero);
        if (status != Win32.PdhMoreData || size == 0 || size > Array.MaxLength)
            return empty;

        if (_buffer.Length < size) _buffer = new byte[size];
        fixed (byte* buffer = _buffer)
        {
            nint address = (nint)buffer;
            status = Win32.PdhGetFormattedCounterArrayW(handle, Win32.PdhFmtDouble, ref size, out uint count, address);
            return status == 0 && size <= _buffer.Length
                ? new(key, _buffer.AsSpan(0, (int)size), address, count) : empty;
        }
    }

    // pdh.h: PDH_FMT_COUNTERVALUE_ITEM_W followed by the UTF-16 instance names.
    internal static Dictionary<string, double> ParseArray(ReadOnlySpan<byte> buffer, nint address, uint count,
        Dictionary<string, double>? previous = null, Dictionary<string, double>? destination = null)
    {
        if (destination != null && ReferenceEquals(destination, previous))
            throw new ArgumentException("Для нового замера нужен отдельный буфер.", nameof(destination));
        var result = destination ?? new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        result.Clear();
        var items = MemoryMarshal.Cast<byte, Win32.PdhFmtCounterValueItem>(buffer);
        if (count > items.Length) return result;
        items = items[..(int)count];
        int namesStart = MemoryMarshal.AsBytes(items).Length;
        result.EnsureCapacity(items.Length);
        var names = (previous ?? result).GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (ref readonly var item in items)
        {
            if (item.FmtValue.CStatus is not (0 or 1)) continue;
            long offset = item.NamePtr - address;
            if (offset < namesStart || offset >= buffer.Length || (offset & 1) != 0) continue;
            var text = MemoryMarshal.Cast<byte, char>(buffer[(int)offset..]);
            int length = text.IndexOf('\0');
            if (length <= 0) continue;
            text = text[..length];
            var name = names.TryGetValue(text, out var old, out _) && text.SequenceEqual(old) ? old : new string(text);
            result[name] = item.FmtValue.DoubleValue;
        }
        return result;
    }

    public void Dispose()
    {
        if (_query != nint.Zero)
        {
            Win32.PdhCloseQuery(_query);
            _query = nint.Zero;
        }
    }
}
