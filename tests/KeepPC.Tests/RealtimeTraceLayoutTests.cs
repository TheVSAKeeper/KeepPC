using System.Runtime.InteropServices;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class RealtimeTraceLayoutTests
{
    [Test]
    [Arguments(nameof(RealtimeTrace.Event.Timestamp), 16)]
    [Arguments(nameof(RealtimeTrace.Event.Provider), 24)]
    [Arguments(nameof(RealtimeTrace.Event.Id), 40)]
    [Arguments(nameof(RealtimeTrace.Event.Opcode), 45)]
    [Arguments(nameof(RealtimeTrace.Event.Processor), 80)]
    [Arguments(nameof(RealtimeTrace.Event.Length), 86)]
    [Arguments(nameof(RealtimeTrace.Event.Data), 96)]
    public async Task EventRecordMatchesWindowsSdkX64(string field, int offset)
    {
        await Assert.That(Marshal.OffsetOf<RealtimeTrace.Event>(field).ToInt32()).IsEqualTo(offset);
        await Assert.That(Marshal.SizeOf<RealtimeTrace.Event>()).IsEqualTo(112);
    }
}
