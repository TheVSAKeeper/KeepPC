using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Wpf;

public readonly record struct WindowTarget(nint Handle, string Title);

internal static class WindowOwners
{
    private const uint Owner = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    private delegate bool Visit(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("user32.dll", EntryPoint = "ShowWindowAsync")] private static extern bool RequestShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, [Out] char[] buffer, int count);

    internal static string? Activate(ProcessLiveEntry entry, WindowTarget target, bool maximize)
    {
        const uint FlashAll = 3;
        const int ShowMaximized = 3;
        nint window = target.Handle;
        bool Available() => ProcessDetails.Matches(entry) && IsWindowVisible(window) &&
            GetWindow(window, Owner) == 0 && GetWindowThreadProcessId(window, out int pid) != 0 && pid == entry.Pid;

        if (!Available()) return "Окно недоступно. Обновите список процессов.";
        if (!maximize)
        {
            var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window, Flags = FlashAll, Count = 3 };
            _ = FlashWindowEx(ref info);
            return null;
        }
        if (!IsZoomed(window) && !RequestShowWindow(window, ShowMaximized))
            return "Не удалось развернуть окно. Проверьте, отвечает ли приложение.";
        if (!Available() || !SetForegroundWindow(window))
            return "Не удалось вывести окно на передний план. Выберите его на панели задач.";
        return null;
    }

    public static Dictionary<int, WindowTarget[]> Read(IReadOnlyList<ProcessLiveEntry> entries)
    {
        Dictionary<int, List<WindowTarget>> result = [];
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, Owner) != 0 ||
                GetWindowThreadProcessId(window, out int pid) == 0) return true;
            int length = GetWindowTextLengthW(window);
            if (length <= 0) return true;
            var buffer = new char[length + 1];
            int copied = GetWindowTextW(window, buffer, buffer.Length);
            if (copied <= 0 || GetWindowThreadProcessId(window, out int current) == 0 || current != pid) return true;
            if (!result.TryGetValue(pid, out var titles))
            {
                if (entries.FirstOrDefault(e => e.Pid == pid) is not { } entry || !ProcessDetails.Matches(entry)) return true;
                result[pid] = titles = [];
            }
            titles.Add(new(window, new string(buffer, 0, copied)));
            return true;
        }, 0);
        return result.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }
}
