using System.Text.Json;
using KeepPC.Cli;
using KeepPC.Cli.Formatting;
using KeepPC.Windows;

namespace KeepPC.Tests;

public sealed class ProcessorCommandTests
{
    [Test]
    [Arguments("--number 0", 0)]
    [Arguments("-j --number 12", 12)]
    [Arguments("--number 2 --json", 2)]
    public async Task NumberIsZeroBased(string options, int expected)
    {
        await Assert.That(ProcessorCommand.Number(("cpu " + options).Split(' '))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("cpu")]
    [Arguments("cpu --number")]
    [Arguments("cpu --number -1")]
    [Arguments("cpu --number 2 --number 3")]
    [Arguments("cpu --seconds 2")]
    public async Task InvalidInputDoesNotStartMeasurement(string command)
    {
        await Assert.That(() => ProcessorCommand.Number(command.Split(' '))).Throws<ArgumentException>();
    }

    [Test]
    public async Task UnavailableProcessorDoesNotReportZeroLoad()
    {
        var result = await ProcessorTrace.MeasureAsync(0, int.MaxValue, CancellationToken.None);
        await Assert.That(result.Unavailable).IsNotNull();
        await Assert.That(result.StartedAtUtc).IsNull();
        await Assert.That(result.Rows.Length).IsEqualTo(0);
    }

    [Test]
    public async Task JsonPreservesTheIntervalAndProcessTime()
    {
        var start = DateTimeOffset.UtcNow;
        var sample = new ProcessorMeasurement(0, 3, start, null, [new("Test", 81, 5.25)]);
        using var document = JsonDocument.Parse(ConsoleFormatter.ToJson(sample));
        var root = document.RootElement;
        await Assert.That(root.GetProperty("Rows")[0].GetProperty("Milliseconds").GetDouble()).IsEqualTo(5.25);
        await Assert.That(root.GetProperty("StartedAtUtc").GetDateTimeOffset()).IsEqualTo(start);
        await Assert.That(root.GetProperty("Duration").GetString()).IsEqualTo("00:00:01");
    }
}
