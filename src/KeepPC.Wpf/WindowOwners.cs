using System.Runtime.InteropServices;
using KeepPC.Core;

namespace KeepPC.Wpf;

internal static class WindowOwners
{
    private delegate bool Visit(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, [Out] char[] buffer, int count);

    public static Dictionary<int, string[]> Read(IReadOnlyList<ProcessLiveEntry> entries)
    {
        const uint Owner = 4;
        Dictionary<int, List<string>> result = [];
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
            titles.Add(new string(buffer, 0, copied));
            return true;
        }, 0);
        return result.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }
}
