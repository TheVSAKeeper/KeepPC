using KeepPC.Monitor;
using KeepPC.Wpf.ViewModels;

namespace KeepPC.Tests;

public sealed class ArchiveViewTests
{
    [Test]
    public async Task ArchiveViewSelectsRealPeakAndKeepsCursorAndSearchOnRefresh()
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var archive = new HistoryArchive(path.FullName, new ArchiveTests.ArchiveClock(ArchiveTests.Start));
            var view = new ArchiveViewModel(archive, true);
            await view.LoadAsync();
            await Assert.That(view.HasData).IsFalse();
            var history = new SampleHistory(TimeSpan.FromSeconds(1), null, TimeProvider.System);
            await using (var writer = archive.Start(history.SessionId))
                foreach (var second in new[] { 0, 1, 2 }) writer.Append(history.Append(ArchiveTests.Sample(second)));
            await view.LoadAsync();
            await Assert.That(view.Cursor).IsEqualTo(1);
            await Assert.That(view.Rows.Length).IsEqualTo(2);
            view.Search = "1234";
            await Assert.That(view.Rows.Single().Reading).IsNull();
            view.Cursor = 2;
            await view.LoadAsync();
            await Assert.That(view.Cursor).IsEqualTo(2);
            await Assert.That(view.Rows.Single().Name).IsEqualTo("Редактор");
            view.SeekPeakCommand.Execute(null);
            await Assert.That(view.Cursor).IsEqualTo(1);
            view.Measure = view.Measures.Single(m => m.Key == ProcessMetric.Gpu);
            await Assert.That(view.Rows.Single().Reading).IsEqualTo(0d);
        }
        finally { path.Delete(true); }
    }
}
