using KeepShell.Updates;

namespace KeepPC.Tests;

internal sealed class LocalArchive : IReleaseSource
{
    internal string? Target { get; private set; }

    public Task DownloadFileAsync(string url, string destinationPath, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        Target = destinationPath;
        File.Copy(url, destinationPath);
        return Task.CompletedTask;
    }

    public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IReadOnlyList<ReleaseInfo>> GetReleasesAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> DownloadTextAsync(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
}
