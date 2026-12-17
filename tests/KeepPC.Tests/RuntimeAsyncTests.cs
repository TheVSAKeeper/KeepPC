using System.Reflection;
using KeepPC.Monitor;

namespace KeepPC.Tests;

public sealed class RuntimeAsyncTests
{
    [Test]
    [Arguments(typeof(KeepPC.Cli.Program), nameof(KeepPC.Cli.Program.Main))]
    [Arguments(typeof(MonitorSession), nameof(MonitorSession.ReadAsync))]
    [Arguments(typeof(KeepPC.Wpf.MonitorFeed), nameof(KeepPC.Wpf.MonitorFeed.WatchAsync))]
    public async Task UsesRuntimeAsync(Type owner, string name)
    {
        var method = owner.GetMethod(name)!;
        await Assert.That(method.MethodImplementationFlags.HasFlag(MethodImplAttributes.Async)).IsTrue();
    }
}
