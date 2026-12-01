using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceDirectoryCreationTests
{
    [Fact]
    public async Task OnlyOneConcurrentCreateWinsAndExistingEntriesAreUntouched()
    {
        var root = Directory.CreateTempSubdirectory("psa-mkdir-");
        try
        {
            var parent = root.CreateSubdirectory("parent");
            var file = Path.Combine(parent.FullName, "file");
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(file, "preserve bytes", token);
            var service = new WorkspaceFileService();
            var outcomes = await Task.WhenAll(AttemptAsync(), AttemptAsync());
            Assert.Single(outcomes, error => error is null);
            Assert.Contains("already exists", Assert.IsType<IOException>(Assert.Single(outcomes, error => error is not null)).Message);
            var created = Path.Combine(parent.FullName, "folder");
            Assert.True(Directory.Exists(created));
            var marker = Path.Combine(created, "marker.txt");
            await File.WriteAllTextAsync(marker, "keep contents", token);
            await Assert.ThrowsAsync<IOException>(() => service.CreateNewDirectoryAsync(root.FullName, ["parent"], "folder", token));
            await Assert.ThrowsAsync<IOException>(() => service.CreateNewDirectoryAsync(root.FullName, ["parent"], "file", token));
            Assert.Equal("keep contents", await File.ReadAllTextAsync(marker, token));
            Assert.Equal("preserve bytes", await File.ReadAllTextAsync(file, token));

            async Task<Exception?> AttemptAsync() =>
                await Record.ExceptionAsync(() => service.CreateNewDirectoryAsync(root.FullName, ["parent"], "folder", token));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CreatesDotPrefixedFoldersButRejectsDotSegments()
    {
        var root = Directory.CreateTempSubdirectory("psa-mkdir-");
        try
        {
            var service = new WorkspaceFileService();
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateNewDirectoryAsync(root.FullName, [], ".", token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateNewDirectoryAsync(root.FullName, [], "..", token));
            await service.CreateNewDirectoryAsync(root.FullName, [], ".github", token);
            await service.CreateNewDirectoryAsync(root.FullName, [".github"], "workflows", token);
            Assert.True(Directory.Exists(Path.Combine(root.FullName, ".github", "workflows")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsTraversalAndMissingParentsWithoutCreatingAnything()
    {
        var root = Directory.CreateTempSubdirectory("psa-mkdir-");
        try
        {
            var service = new WorkspaceFileService();
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateNewDirectoryAsync(root.FullName, [".."], "escape", token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateNewDirectoryAsync(root.FullName, [], "one/two", token));
            await Assert.ThrowsAsync<ArgumentException>(() => service.CreateNewDirectoryAsync(root.FullName, [], "NUL.txt", token));
            await Assert.ThrowsAnyAsync<IOException>(() => service.CreateNewDirectoryAsync(root.FullName, ["missing"], "leaf", token));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsLinkedRootAndLinkedDescendantOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating Windows symbolic links is not available to all CI users.
        }

        var root = Directory.CreateTempSubdirectory("psa-mkdir-");
        var outside = Directory.CreateTempSubdirectory("psa-mkdir-outside-");
        try
        {
            var link = Directory.CreateSymbolicLink(Path.Combine(root.FullName, "link"), outside.FullName);
            var service = new WorkspaceFileService();
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<IOException>(() => service.CreateNewDirectoryAsync(link.FullName, [], "leaf", token));
            await Assert.ThrowsAsync<IOException>(() => service.CreateNewDirectoryAsync(root.FullName, ["link"], "leaf", token));
            Assert.Empty(outside.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }
}
