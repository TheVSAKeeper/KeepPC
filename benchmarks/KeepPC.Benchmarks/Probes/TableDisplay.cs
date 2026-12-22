using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using KeepShell.Services.Platform;
using static KeepPC.Benchmarks.Probes.ProbeRun;
using Timer = System.Threading.Timer;

namespace KeepPC.Benchmarks.Probes;

// VisibleWindow.MeasureAsync activates its window. This measurement must leave the keyboard with its owner.
internal sealed class TableDisplay : IAsyncDisposable
{
    private readonly Window _window;
    private readonly Screen _screen;
    private readonly nint _desktop = GetThreadDesktop(GetCurrentThreadId());
    private readonly uint _occluded = RegisterWindowMessage("NeedsRePresentOnWake");
    private readonly CancellationTokenSource _stop = new();
    private nint _handle;
    private HwndSource? _source;
    private Timer? _timer;
    private string? _failure;
    private TaskCompletionSource<long>? _next;
    private TimeSpan? _previous;

    internal TableDisplay(Window window, int number)
    {
        Require(!SmokeProcess.IsIsolated && ReceivesInput(), "Для замера нужен текущий рабочий стол Windows.");
        _screen = Screen.AllScreens.SingleOrDefault(s => s.DeviceName == $@"\\.\DISPLAY{number}") ??
            throw new InvalidOperationException($"Проверьте, подключён ли монитор {number}.");
        Require(_occluded != 0, "Не удалось включить проверку показа кадров.");
        _window = window;
        window.Title = "KeepPC · Проверка таблицы";
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.IsHitTestVisible = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Activated += Activated;
        window.Closed += Closed;
        window.SourceInitialized += Place;
    }

    private void Place(object? sender, EventArgs e)
    {
        const int extendedStyle = -20, noActivate = 0x08000000;
        const uint noSize = 1, keepOrder = 4, keepFocus = 16;
        _handle = new WindowInteropHelper(_window).Handle;
        var style = GetWindowLongPtr(_handle, extendedStyle);
        SetWindowLongPtr(_handle, extendedStyle, style | noActivate);
        var area = _screen.WorkingArea;
        Require((GetWindowLongPtr(_handle, extendedStyle) & noActivate) != 0 &&
            SetWindowPos(_handle, 0, area.Left, area.Top, 0, 0, noSize | keepOrder | keepFocus),
            "Не удалось разместить окно без активации.");
    }

    internal void Start()
    {
        _source = HwndSource.FromHwnd(_handle) ?? throw new InvalidOperationException("Окно проверки закрыто.");
        _source.AddHook(WatchPresent);
        ComponentDispatcher.ThreadFilterMessage += WatchQueue;
        Check();
        _timer = new Timer(_ => Check(), null, 25, 25);
        CompositionTarget.Rendering += Render;
    }

    private void Render(object? sender, EventArgs args)
    {
        var stamp = ((RenderingEventArgs)args).RenderingTime;
        if (_previous == stamp) return;
        _previous = stamp;
        _next?.TrySetResult(System.Diagnostics.Stopwatch.GetTimestamp());
        _next = null;
    }

    internal async Task<long> NextAsync()
    {
        _next ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return await _next.Task.WaitAsync(_stop.Token); }
        catch (OperationCanceledException) { throw new InvalidOperationException(_failure); }
    }

    internal async Task FinishAsync()
    {
        // WPF can report S_PRESENT_OCCLUDED after the callback that triggered it.
        await Task.Delay(150);
        if (_timer != null) await _timer.DisposeAsync();
        Check();
        if (_failure != null) throw new InvalidOperationException(_failure);
    }

    private void Reject(string reason)
    {
        if (Interlocked.CompareExchange(ref _failure, reason, null) == null) _stop.Cancel();
    }

    private void Activated(object? sender, EventArgs e) => Reject("Окно проверки получило фокус.");
    private void Closed(object? sender, EventArgs e) => Reject("Окно проверки закрыто.");

    private void WatchQueue(ref MSG message, ref bool handled)
    {
        if (message.hwnd == _handle && (uint)message.message == _occluded)
            Reject("Windows приостановила показ кадров.");
    }

    private nint WatchPresent(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        if ((uint)message == _occluded) Reject("Windows приостановила показ кадров.");
        if ((message == 5 && wParam == 1) || (message == 0x18 && wParam == 0)) Reject("Окно скрыто или свёрнуто.");
        return 0;
    }

    private bool ReceivesInput() => _desktop != 0 &&
        GetUserObjectInformation(_desktop, 6, out int current, sizeof(int), out _) && current != 0;

    private void Check()
    {
        if (!ReceivesInput() || !TryBounds(_handle, out var bounds) || !_screen.WorkingArea.Contains(bounds))
        {
            Reject("Окно не видно целиком на выбранном мониторе.");
            return;
        }
        bool reached = false;
        EnumWindows((handle, _) =>
        {
            if (handle == _handle) { reached = true; return false; }
            return !TryBounds(handle, out var other, covering: true) || !other.IntersectsWith(bounds);
        }, 0);
        if (!reached) Reject("Окно проверки перекрыто. Освободите место на выбранном мониторе.");
    }

    private static bool TryBounds(nint handle, out Rectangle bounds, bool covering = false)
    {
        bounds = default;
        if (!IsWindowVisible(handle) || IsIconic(handle)) return false;
        bool known = DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) == 0;
        if (known ? cloaked != 0 : !covering) return false;
        if (DwmGetWindowAttribute(handle, 9, out Bounds frame, Marshal.SizeOf<Bounds>()) != 0 &&
            (!covering || !GetWindowRect(handle, out frame))) return false;
        bounds = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    public async ValueTask DisposeAsync()
    {
        CompositionTarget.Rendering -= Render;
        ComponentDispatcher.ThreadFilterMessage -= WatchQueue;
        if (_timer != null) await _timer.DisposeAsync();
        if (_source is { IsDisposed: false }) _source.RemoveHook(WatchPresent);
        _window.Activated -= Activated;
        _window.Closed -= Closed;
        _window.SourceInitialized -= Place;
        _stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    private delegate bool Visit(nint window, nint state);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern nint GetThreadDesktop(uint thread);

    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW")]
    private static extern bool GetUserObjectInformation(nint handle, int index, out int value, int size, out int used);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(Visit visit, nint state);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Bounds bounds);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out Bounds value, int size);
}
