using System.Runtime.InteropServices;
using System.Security;
using KeepPC.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

public sealed class NetworkRules
{
    private const string Location = @"Software\KeepPC\NetworkRoles";
    private readonly string _key;
    private readonly Dictionary<string, NetworkRole> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (long Created, string? Path)> _paths = [];

    internal NetworkRules(string key = Location) => _key = key;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] path, ref uint size);

    private static string? Image(int pid, long created)
    {
        if (pid <= 4 || created <= 0) return null;
        using var handle = OpenProcess(0x1000, false, pid);
        if (handle.IsInvalid || !GetProcessTimes(handle, out long actual, out _, out _, out _) || created != actual)
            return null;
        var path = new char[260];
        while (true)
        {
            uint size = (uint)path.Length;
            if (QueryFullProcessImageNameW(handle, 0, path, ref size)) return new(path, 0, (int)size);
            if (Marshal.GetLastPInvokeError() != 122) return null;
            path = new char[checked(path.Length * 2)];
        }
    }

    public static void Set(int pid, DateTimeOffset startedAtUtc, NetworkRole role) =>
        new NetworkRules().Save(pid, startedAtUtc, role);

    internal void Save(int pid, DateTimeOffset startedAtUtc, NetworkRole role)
    {
        if (role is not (NetworkRole.None or NetworkRole.ManualRelay or NetworkRole.ManualApplication))
            throw new ArgumentOutOfRangeException(nameof(role));
        var path = Image(pid, startedAtUtc.UtcTicks - DateTime.FromFileTimeUtc(0).Ticks)
            ?? throw new InvalidOperationException("Процесс завершился или Windows не даёт прочитать путь к программе.");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_key);
            if (role == NetworkRole.None) key.DeleteValue(path, false);
            else key.SetValue(path, (int)role, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            throw new InvalidOperationException("Не удалось сохранить выбор для программы.", ex);
        }
    }

    internal void Refresh(IReadOnlyDictionary<int, ProcessSnapshot> current)
    {
        _rules.Clear();
        _names.Clear();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_key);
            if (key == null)
            {
                _paths.Clear();
                return;
            }
            foreach (var path in key.GetValueNames())
            {
                if (key.GetValue(path, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not int raw ||
                    (NetworkRole)raw is not (NetworkRole.ManualApplication or NetworkRole.ManualRelay)) continue;
                _rules[path] = (NetworkRole)raw;
                string image = Path.GetFileName(path);
                _names.Add(image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image);
            }
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
        {
            _rules.Clear();
            _names.Clear();
        }
        foreach (int pid in _paths.Keys)
            if (!current.ContainsKey(pid)) _paths.Remove(pid);
    }

    internal NetworkRole Get(int pid, string name, long created)
    {
        if (!_names.Contains(name)) return NetworkRole.None;
        if (!_paths.TryGetValue(pid, out var item) || item.Created != created)
            _paths[pid] = item = (created, Image(pid, created));
        return item.Path == null ? NetworkRole.None : _rules.GetValueOrDefault(item.Path);
    }
}
