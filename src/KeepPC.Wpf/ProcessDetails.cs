using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KeepPC.Core;
using KeepPC.Windows;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Wpf;

public sealed record ProcessDetail(ImageSource? Icon, string? Publisher, string? Command, string? Isolation,
    bool? Suspended, double? Disk, double? Network, double? Power, double? Trend, string? ImageName = null);

internal sealed class ProcessDetails
{
    internal sealed record FileInfoEntry(ImageSource? Icon, string? Publisher, string? Description, string? Version);
    private sealed record Identity(string? Path, string? Command, string? Isolation);
    private Dictionary<(int, long), Identity> _identities = [];
    private Dictionary<string, FileInfoEntry> _files = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, ProcessAccounting> _previous = [];
    private Dictionary<int, double> _trends = [];
    private long _timestamp;

    public Dictionary<int, ProcessDetail> Read(IReadOnlyList<ProcessLiveEntry> entries, bool commands, bool accounting)
    {
        var current = accounting ? ProcessAccounting.Read() : [];
        var now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_timestamp, now).TotalSeconds;
        Dictionary<int, ProcessDetail> result = [];
        Dictionary<(int, long), Identity> identities = [];
        Dictionary<string, FileInfoEntry> files = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<int, double> trends = [];
        foreach (var entry in entries)
        {
            var pid = entry.Pid;
            if (entry.StartedAtUtc is not { } started) continue;
            var created = started.ToFileTime();
            var key = (pid, created);
            if (!_identities.TryGetValue(key, out var identity) || commands && identity.Command == null && identity.Path != null)
                identity = Identify(pid, created, commands);
            if (!commands && identity.Command != null) identity = identity with { Command = null };
            identities[key] = identity;
            FileInfoEntry? file = null;
            if (identity.Path is { } path && !path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                if (!files.TryGetValue(path, out file) && !_files.TryGetValue(path, out file)) file = Load(path);
                files[path] = file;
            }
            double? power = null, trend = null;
            bool? suspended = null;
            if (current.TryGetValue(pid, out var sample) && sample.Created == created)
            {
                suspended = sample.Suspended;
                if (_previous.TryGetValue(pid, out var before) && before.Created == created && seconds > 0)
                {
                    if (sample.Cycles >= before.Cycles)
                    {
                        // Relative CPU activity, not watts. Smooth over two minutes.
                        double cycles = (sample.Cycles - before.Cycles) / seconds / 1e6;
                        power = cycles;
                        trend = trends[pid] = cycles + (_trends.GetValueOrDefault(pid, cycles) - cycles) * Math.Exp(-seconds / 120);
                    }
                }
            }
            result[pid] = new(file?.Icon, file?.Publisher, identity.Command, identity.Isolation, suspended, entry.DiskBytesPerSec, entry.NetworkBitsPerSec, power, trend, Path.GetFileName(identity.Path));
        }
        _identities = identities;
        _files = files;
        _timestamp = now;
        _previous = current;
        _trends = trends;
        return result;
    }

    internal static FileInfoEntry Load(string path)
    {
        ImageSource? icon = null;
        FileVersionInfo? info = null;
        try
        {
            if (ExtractIconExW(path, 0, 0, out var handle, 1) == 1 && handle != 0)
            {
                try
                {
                    icon = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    icon.Freeze();
                }
                finally { DestroyIcon(handle); }
            }
            info = FileVersionInfo.GetVersionInfo(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or COMException or InvalidOperationException or NotSupportedException) { }
        return new(icon, info?.CompanyName, info?.FileDescription, info?.FileVersion);
    }

    internal static bool Matches(ProcessLiveEntry entry)
    {
        if (entry.StartedAtUtc is not { } started || started < DateTimeOffset.FromFileTime(0)) return false;
        using var handle = OpenProcess(0x1000, false, entry.Pid);
        return !handle.IsInvalid && GetProcessTimes(handle, out var start, out _, out _, out _) && start == started.ToFileTime();
    }

    internal static (string? Path, string? Isolation) Location(ProcessLiveEntry entry)
    {
        if (entry.StartedAtUtc is not { } started || started < DateTimeOffset.FromFileTime(0)) return default;
        var identity = Identify(entry.Pid, started.ToFileTime(), false);
        return (identity.Path, identity.Isolation);
    }

    private static Identity Identify(int pid, long created, bool commands)
    {
        using var handle = OpenProcess(0x1000, false, pid);
        if (handle.IsInvalid || !GetProcessTimes(handle, out var start, out _, out _, out _) || start != created)
            return new(null, null, null);
        int size = 32768;
        var path = new char[size];
        string? name = QueryFullProcessImageNameW(handle, 0, path, ref size) ? new string(path, 0, size) : null;
        string? isolation = null;
        if (OpenProcessToken(handle, 8, out var token))
        {
            using (token)
                if (GetTokenInformation(token, 29, out int container, sizeof(int), out _))
                    isolation = container != 0 ? "AppContainer" : "Нет";
        }
        return new(name, commands ? CommandLine(handle) : null, isolation);
    }

    private static string? CommandLine(SafeProcessHandle handle)
    {
        const int ProcessCommandLineInformation = 60;
        NtQueryInformationProcess(handle, ProcessCommandLineInformation, 0, 0, out int size);
        if (size < IntPtr.Size * 2 || size > ushort.MaxValue + IntPtr.Size * 2 + 2) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _) != 0) return null;
            int length = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
            if (text < buffer || text > buffer + size - length) return null;
            return Marshal.PtrToStringUni(text, length / 2);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, [Out] char[] path, ref int size);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle handle, int access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int type, out int value, int size, out int used);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(SafeProcessHandle handle, int type, nint data, int length, out int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint ExtractIconExW(string path, int index, nint large, out nint small, int count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
