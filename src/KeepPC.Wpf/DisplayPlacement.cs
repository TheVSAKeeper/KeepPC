using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace KeepPC.Wpf;

internal static class DisplayPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Bounds Screen, Work;
        public uint Flags;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static void MoveToSecondaryScreen(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            const uint primary = 1;
            if (!GetMonitorInfo(monitor, ref info) || (info.Flags & primary) != 0) return true;
            const uint noSize = 1, noZOrder = 4, noActivate = 16;
            // Native screen coordinates may be negative and use a different DPI from the primary display.
            SetWindowPos(handle, 0, info.Work.Left, info.Work.Top, 0, 0, noSize | noZOrder | noActivate);
            return false;
        }, 0);
    }
}
