using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace KeepPC.Windows;

internal sealed class RealtimeTrace : IDisposable
{
    internal delegate void Handler(in Event record, ReadOnlySpan<byte> payload);

    [StructLayout(LayoutKind.Explicit, Size = 112)]
    internal readonly struct Event
    {
        [FieldOffset(16)] internal readonly long Timestamp;
        [FieldOffset(24)] internal readonly Guid Provider;
        [FieldOffset(40)] internal readonly ushort Id;
        [FieldOffset(42)] internal readonly byte Version;
        [FieldOffset(45)] internal readonly byte Opcode;
        [FieldOffset(80)] internal readonly byte Processor;
        [FieldOffset(86)] internal readonly ushort Length;
        [FieldOffset(96)] internal readonly nint Data;
    }

    private const int NameOffset = 120;
    private const int PropertiesSize = NameOffset + 2 * 1024 * sizeof(char);

    [StructLayout(LayoutKind.Explicit, Size = PropertiesSize)]
    private struct Properties
    {
        [FieldOffset(0)] internal uint Size;
        [FieldOffset(24)] internal Guid Id;
        [FieldOffset(40)] internal uint Clock;
        [FieldOffset(44)] internal uint Flags;
        [FieldOffset(64)] internal uint Mode;
        [FieldOffset(68)] internal uint FlushTimer;
        [FieldOffset(72)] internal uint EnableFlags;
        [FieldOffset(88)] internal uint EventsLost;
        [FieldOffset(92)] internal uint BuffersWritten;
        [FieldOffset(100)] internal uint BuffersLost;
        [FieldOffset(116)] internal uint LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Explicit, Size = 448)]
    private struct Log
    {
        [FieldOffset(8)] internal nint LoggerName;
        [FieldOffset(28)] internal uint Mode;
        [FieldOffset(400)] internal nint BufferCallback;
        [FieldOffset(424)] internal nint Callback;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint StartTraceW(out ulong trace, string name, ref Properties properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ControlTraceW(ulong trace, string? name, ref Properties properties, uint control);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint EnableTraceEx2(ulong trace, in Guid provider, uint control, byte level,
        ulong keywords, ulong all, uint timeout, nint parameters);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern ulong OpenTraceW(ref Log log);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint ProcessTrace(in ulong consumer, uint count, nint start, nint end);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint CloseTrace(ulong consumer);

    private delegate void EventCallback(in Event record);
    private delegate uint BufferCallback(nint log);
    private readonly EventCallback _callback;
    private readonly BufferCallback _bufferCallback;
    private readonly object _gate = new();
    private readonly Thread _reader;
    private readonly ulong _session;
    private readonly ulong _consumer;
    private uint _buffersRead;
    private volatile bool _finished;
    private volatile bool _faulted;
    private bool _disposed;
    private uint _eventsLost, _buffersLost;

    internal static bool Elevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static string Name(string kind)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return $"KeepPC-{kind}-{identity.User!.Value}-{process.SessionId}";
    }

    private static Properties NewProperties() => new()
    {
        Size = PropertiesSize,
        LoggerNameOffset = NameOffset
    };

    private static Guid SessionId(string name) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(name)).AsSpan(0, 16));

    internal static bool StopIfOwned(string name)
    {
        var properties = NewProperties();
        Check(ControlTraceW(0, name, ref properties, 0));
        if (properties.Id != SessionId(name)) return false;
        Check(ControlTraceW(0, name, ref properties, 1));
        return true;
    }

    internal unsafe RealtimeTrace(string name, Handler handler, uint kernelFlags = 0, Guid? provider = null,
        ulong keywords = 0)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new PlatformNotSupportedException();
        _callback = (in Event record) =>
        {
            if (_faulted) return;
            try { handler(in record, new ReadOnlySpan<byte>((void*)record.Data, record.Length)); }
            catch (Exception) { _faulted = true; }
        };
        _bufferCallback = OnBuffer;
        _reader = new Thread(Read) { IsBackground = true, Name = name };
        const uint TracedGuid = 0x20000, RealTime = 0x100, SystemLogger = 0x02000000, SharedBuffers = 0x10000000;
        var properties = NewProperties();
        properties.Clock = 1;
        properties.Flags = TracedGuid;
        properties.Id = SessionId(name);
        properties.Mode = RealTime | (kernelFlags == 0 ? SharedBuffers : SystemLogger);
        properties.FlushTimer = 1;
        properties.EnableFlags = kernelFlags;
        uint error = StartTraceW(out _session, name, ref properties);
        if (error == 183 && StopIfOwned(name))
            error = StartTraceW(out _session, name, ref properties);
        Check(error);
        _consumer = ulong.MaxValue;
        try
        {
            if (provider is Guid id) Check(EnableTraceEx2(_session, in id, 1, 4, keywords, 0, 0, 0));
            const uint EventRecord = 0x10000000, RawTimestamp = 0x1000;
            fixed (char* logger = name)
            {
                var log = new Log
                {
                    LoggerName = (nint)logger,
                    Mode = RealTime | EventRecord | RawTimestamp,
                    Callback = Marshal.GetFunctionPointerForDelegate(_callback),
                    BufferCallback = Marshal.GetFunctionPointerForDelegate(_bufferCallback)
                };
                _consumer = OpenTraceW(ref log);
            }
            if (_consumer == ulong.MaxValue) throw new Win32Exception(Marshal.GetLastPInvokeError());
            _reader.Start();
        }
        catch
        {
            ControlTraceW(_session, null, ref properties, 1);
            if (_consumer != ulong.MaxValue) CloseTrace(_consumer);
            throw;
        }
    }

    private static void Check(uint error)
    {
        if (error != 0) throw new Win32Exception((int)error);
    }

    private void Read()
    {
        uint result = ProcessTrace(in _consumer, 1, 0, 0);
        if (result != 0) _faulted = true;
        lock (_gate)
        {
            _finished = true;
            System.Threading.Monitor.PulseAll(_gate);
        }
    }

    private uint OnBuffer(nint log)
    {
        lock (_gate)
        {
            _buffersRead++;
            System.Threading.Monitor.PulseAll(_gate);
        }
        return 1;
    }

    internal bool Failed => _faulted || _finished && !_disposed;

    private void WakeReader()
    {
        lock (_gate) System.Threading.Monitor.PulseAll(_gate);
    }

    internal bool Flush(CancellationToken token = default)
    {
        var properties = NewProperties();
        if (Failed || ControlTraceW(_session, null, ref properties, 3) != 0 || properties.BuffersLost != 0)
        {
            _faulted = true;
            return false;
        }
        using var registration = token.UnsafeRegister(static state => ((RealtimeTrace)state!).WakeReader(), this);
        lock (_gate)
        {
            while (!_finished && !token.IsCancellationRequested && unchecked((int)(properties.BuffersWritten - _buffersRead)) > 0)
                System.Threading.Monitor.Wait(_gate);
        }
        bool complete = !Failed && properties.EventsLost == _eventsLost && properties.BuffersLost == _buffersLost;
        _eventsLost = properties.EventsLost;
        _buffersLost = properties.BuffersLost;
        return complete;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var properties = NewProperties();
        if (ControlTraceW(_session, null, ref properties, 1) != 0)
        {
            _faulted = true;
            CloseTrace(_consumer);
            _reader.Join();
        }
        else
        {
            if (properties.EventsLost != _eventsLost || properties.BuffersLost != _buffersLost) _faulted = true;
            _reader.Join();
            CloseTrace(_consumer);
        }
        GC.KeepAlive(_callback);
        GC.KeepAlive(_bufferCallback);
    }
}
