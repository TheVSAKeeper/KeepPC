using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace KeepPC.Windows;

public readonly record struct FocusChange(long Milliseconds, int Pid);
public readonly record struct FocusReading(long Milliseconds, long AwakeTicks, int Pid, FocusChange[] Changes);

public sealed class ForegroundMonitor : IDisposable
{
    private readonly Thread _thread;
    private readonly Lock _gate = new();
    private readonly List<FocusChange> _changes = [];
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private volatile bool _hooked;

    public int SessionId { get; }

    public ForegroundMonitor()
    {
        using var process = Process.GetCurrentProcess();
        SessionId = process.SessionId;
        _thread = new Thread(Listen) { IsBackground = true, Name = "KeepPC foreground" };
        _thread.Start();
    }

    public static string? ApplicationKey(int pid, DateTimeOffset started)
    {
        using var process = NetworkRules.OpenInstance(pid, started.ToFileTime());
        if (process == null) return null;
        uint length = 0;
        string? identity = null;
        if (GetApplicationUserModelId(process, ref length, null) == 122)
        {
            var id = new char[length];
            if (GetApplicationUserModelId(process, ref length, id) == 0)
                identity = new string(id, 0, (int)length - 1);
        }
        identity ??= Win32.ProcessImagePath(process);
        return identity == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())));
    }

    public FocusReading Read()
    {
        bool interactive = _hooked && Interactive();
        lock (_gate)
        {
            long now = GetTickCount64();
            int pid = interactive ? Owner(GetForegroundWindow()) : 0;
            QueryUnbiasedInterruptTime(out long awake);
            var events = interactive ? _changes.ToArray() : [];
            _changes.Clear();
            return new(now, awake, pid, events);
        }
    }

    private static bool Interactive()
    {
        if (!WTSQuerySessionInformationW(0, -1, 25, out var buffer, out int bytes)) return false;
        try
        {
            return bytes >= 20 && Marshal.ReadInt32(buffer) == 1 &&
                Marshal.ReadInt32(buffer, 12) == 0 && Marshal.ReadInt32(buffer, 16) == 1;
        }
        finally { WTSFreeMemory(buffer); }
    }

    private static int Owner(nint window) =>
        window != 0 && GetWindowThreadProcessId(window, out int pid) != 0 ? pid : 0;

    private void Changed(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time)
    {
        long now = GetTickCount64();
        long when = now - unchecked((uint)now - time);
        lock (_gate) _changes.Add(new(when, kind == 3 ? Owner(window) : 0));
    }

    private void Listen()
    {
        EventCallback callback = Changed;
        PeekMessageW(out _, 0, 0, 0, 0);
        var foreground = SetWinEventHook(3, 3, 0, callback, 0, 0, 0);
        var desktop = SetWinEventHook(0x20, 0x20, 0, callback, 0, 0, 0);
        _hooked = foreground != 0 && desktop != 0;
        if (!_hooked) Trace.TraceWarning("Не удалось включить наблюдение за активным окном.");
        _threadId = GetCurrentThreadId();
        _ready.Set();
        try
        {
            while (GetMessageW(out var message, 0, 0, 0) > 0) DispatchMessageW(ref message);
        }
        finally
        {
            _hooked = false;
            if (foreground != 0) UnhookWinEvent(foreground);
            if (desktop != 0) UnhookWinEvent(desktop);
            GC.KeepAlive(callback);
        }
    }

    public void Dispose()
    {
        _ready.Wait();
        if (PostThreadMessageW(_threadId, 0x12, 0, 0)) _thread.Join();
        _ready.Dispose();
    }

    private delegate void EventCallback(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("kernel32.dll")] private static extern long GetTickCount64();
    [DllImport("kernel32.dll")] private static extern bool QueryUnbiasedInterruptTime(out long ticks);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, [Out] char[]? value);
    [DllImport("wtsapi32.dll")] private static extern bool WTSQuerySessionInformationW(nint server, int session, int info, out nint buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint buffer);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, EventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint id, nuint wParam, nint lParam);
}
