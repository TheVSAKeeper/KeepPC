using System.ComponentModel;
using System.Diagnostics;
using KeepPC.Core;

namespace KeepPC.Windows;

internal sealed class NetworkCapture : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Mutex? _owner;
    private readonly string? _name;
    private RealtimeTrace? _trace;
    private readonly NetworkSource _source;
    private NetworkEvents _active = new(), _next = new();
    private long _origin, _start, _end = long.MaxValue;
    private bool _late;

    internal NetworkCapture(string kind)
    {
        if (!RealtimeTrace.Elevated)
        {
            _source = NetworkSource.AdministratorRequired;
            return;
        }
        _source = NetworkSource.TraceUnavailable;
        try
        {
            var name = RealtimeTrace.Name(kind);
            _owner = new Mutex(false, name, out bool created);
            if (!created)
            {
                _owner.Dispose();
                _owner = null;
                return;
            }
            _name = name;
            _trace = Open();
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Trace.TraceWarning("Network trace: {0}", ex.Message);
        }
    }

    private RealtimeTrace? Open()
    {
        if (_name == null) return null;
        try { return new RealtimeTrace(_name, Read, provider: NetworkEvents.Provider, keywords: 0x30); }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Trace.TraceWarning("Network trace: {0}", ex.Message);
            return null;
        }
    }

    private long Restart()
    {
        _trace?.Dispose();
        _trace = null;
        _start = 0;
        _end = long.MaxValue;
        _active.Clear();
        _next.Clear();
        _late = false;
        _trace = Open();
        return Begin();
    }

    private void Read(in RealtimeTrace.Event record, ReadOnlySpan<byte> payload)
    {
        if (record.Provider != NetworkEvents.Provider) return;
        lock (_gate)
        {
            if (_start == 0 || record.Timestamp < _origin) return;
            if (record.Timestamp < _start)
            {
                _late = true;
                return;
            }
            var window = record.Timestamp < _end ? _active : _next;
            window.Read(record.Id, record.Version, payload);
        }
    }

    internal long Begin()
    {
        lock (_gate) return _origin = _start = Stopwatch.GetTimestamp();
    }

    internal (long Timestamp, NetworkSource Source, NetworkEvents Events) Cut(CancellationToken token)
    {
        if (_trace == null)
            return (_name == null || token.IsCancellationRequested ? Stopwatch.GetTimestamp() : Restart(), _source, _active);
        lock (_gate)
        {
            _next.Clear();
            _end = Stopwatch.GetTimestamp();
        }
        bool complete = _trace.Flush(token);
        if (_trace.Failed && !token.IsCancellationRequested)
            return (Restart(), NetworkSource.EventsLost, _next);
        lock (_gate)
        {
            complete &= _active.Complete && !_late;
            _late = false;
            (_active, _next) = (_next, _active);
            _start = _end;
            _end = long.MaxValue;
            return (_start, complete ? NetworkSource.Events : NetworkSource.EventsLost, _next);
        }
    }

    public void Dispose()
    {
        _trace?.Dispose();
        _owner?.Dispose();
    }
}
