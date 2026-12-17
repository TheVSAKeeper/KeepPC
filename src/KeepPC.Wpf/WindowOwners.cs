using System.Runtime.InteropServices;

namespace KeepPC.Wpf;

internal static class WindowOwners
{
    private delegate bool Visit(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);

    public static HashSet<int> Read()
    {
        const uint Owner = 4;
        HashSet<int> result = [];
        EnumWindows((window, _) =>
        {
            if (IsWindowVisible(window) && GetWindow(window, Owner) == 0 && GetWindowTextLengthW(window) > 0
                && GetWindowThreadProcessId(window, out int pid) != 0)
                result.Add(pid);
            return true;
        }, 0);
        return result;
    }
}
