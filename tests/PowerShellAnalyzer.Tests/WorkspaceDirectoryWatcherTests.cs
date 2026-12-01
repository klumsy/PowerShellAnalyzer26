using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceDirectoryWatcherTests
{
    [Fact]
    public async Task DoesNotWatchAnOutsideDirectoryOrFollowLinkedWorkspaceBranches()
    {
        var root = Directory.CreateTempSubdirectory("psa-watch-root-");
        var outside = Directory.CreateTempSubdirectory("psa-watch-outside-");
        try
        {
            var service = new WorkspaceFileService();
            var token = TestContext.Current.CancellationToken;
            Assert.Null(await service.WatchDirectoryEntriesAsync(root.FullName, outside.FullName, () => { }, token));
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            {
                var outsideChild = outside.CreateSubdirectory("child");
                var link = Path.Combine(root.FullName, "linked");
                Directory.CreateSymbolicLink(link, outside.FullName);
                Assert.True(outsideChild.Exists);
                Assert.Null(await service.WatchDirectoryEntriesAsync(root.FullName, link, () => { }, token));
                Assert.Null(await service.WatchDirectoryEntriesAsync(root.FullName, Path.Combine(link, "child"), () => { }, token));
            }
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }
}
