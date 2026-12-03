using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceConditionalSaveTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-conditional-save-");
    private readonly WorkspaceFileService _files = new();

    [Fact]
    public async Task AQueuedSaveRechecksDiskAfterAnInternalReaderAndDoesNotBlockAnotherFile()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root.FullName, "survey.ps1");
        var equivalentPath = Path.Combine(_root.FullName, ".", "survey.ps1");
        var neighbor = Path.Combine(_root.FullName, "other.ps1");
        const string baseline = "# original\r\n";
        const string external = "# external editor\r\n";
        await File.WriteAllTextAsync(path, baseline, Encoding.Unicode, token);
        await File.WriteAllTextAsync(neighbor, "# other", token);
        var access = new WorkspaceDocumentAccess();
        var files = new WorkspaceFileService(access);
        Task<WorkspaceFileWriteResult> save;
        using (await access.AcquireAsync(path, token))
        {
            save = files.WriteExistingTextIfUnchangedAsync(equivalentPath, baseline, "# local", token);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var check = files.ReadOpenDocumentDiskStateAsync(equivalentPath, baseline, cancel.Token);
            Assert.Equal(WorkspaceFileWriteResult.Saved, await files.WriteExistingTextIfUnchangedAsync(neighbor,
                "# other", "# independent", token).WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.False(save.IsCompleted);
            Assert.False(check.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
            await File.WriteAllTextAsync(path, external, Encoding.Unicode, token);
        }
        Assert.Equal(WorkspaceFileWriteResult.Changed, await save);
        Assert.Equal(external, (await files.ReadDocumentTextAsync(path, token)).Text);
        Assert.Equal(WorkspaceFileWriteResult.Saved,
            await files.WriteExistingTextIfUnchangedAsync(equivalentPath, external, "# next", token));
    }

    [Fact]
    public async Task EqualSizeAndTimestampDoNotHideAChangePastTheFirstReadBuffer()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root.FullName, "document.ps1");
        var prefix = new string('x', 9_000);
        var original = prefix + "# one\n";
        var external = prefix + "# two\n";
        await File.WriteAllTextAsync(path, original, token);
        var timestamp = File.GetLastWriteTimeUtc(path);
        var size = new FileInfo(path).Length;
        var replacement = Path.Combine(_root.FullName, "replacement.ps1");
        await File.WriteAllTextAsync(replacement, external, token);
        File.SetLastWriteTimeUtc(replacement, timestamp);
        File.Move(replacement, path, overwrite: true);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(path));
        Assert.Equal(size, new FileInfo(path).Length);

        Assert.Equal(WorkspaceFileWriteResult.Changed,
            await _files.WriteExistingTextIfUnchangedAsync(path, original, "# local", token));
        Assert.Equal(external, await _files.ReadAllTextAsync(path, token));

        await File.AppendAllTextAsync(path, "# appended", token);
        Assert.Equal(WorkspaceFileWriteResult.Changed,
            await _files.WriteExistingTextIfUnchangedAsync(path, external, "# local", token));
        Assert.Equal(external + "# appended", await _files.ReadAllTextAsync(path, token));
    }

    [Fact]
    public async Task OpenAndSaveUseTheSameDecodedTextAndCanWriteAShorterOrEmptyDraft()
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root.FullName, "unicode.ps1");
        var original = "# original\r\n" + new string('\u00E9', 5_000);
        await File.WriteAllTextAsync(path, original, Encoding.Unicode, token);
        var baseline = await _files.ReadAllTextAsync(path, token);
        Assert.Equal(original, baseline);

        const string shortDraft = "\uFEFF# edit \u00E9\n";
        Assert.Equal(WorkspaceFileWriteResult.Saved,
            await _files.WriteExistingTextIfUnchangedAsync(path, baseline, shortDraft, token));
        Assert.Equal(shortDraft, await _files.ReadAllTextAsync(path, token));
        Assert.Equal(WorkspaceFileWriteResult.Saved,
            await _files.WriteExistingTextIfUnchangedAsync(path, shortDraft, string.Empty, token));
        Assert.Equal(Encoding.Unicode.GetPreamble(), await File.ReadAllBytesAsync(path, token));
        Assert.Equal(WorkspaceFileWriteResult.Saved,
            await _files.WriteExistingTextIfUnchangedAsync(path, string.Empty, "# starting again", token));
    }

    [Fact]
    public async Task MissingFileOrDirectoryIsNeverRecreatedAndCancelledSaveLeavesBytesAlone()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = _root.CreateSubdirectory("scripts");
        var path = Path.Combine(folder.FullName, "deleted.ps1");
        const string text = "# on disk\n";
        await File.WriteAllTextAsync(path, text, token);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _files.WriteExistingTextIfUnchangedAsync(path, text, "# local", cancelled.Token));
        Assert.Equal(text, await _files.ReadAllTextAsync(path, token));

        File.Delete(path);
        Assert.Equal(WorkspaceFileWriteResult.Missing,
            await _files.WriteExistingTextIfUnchangedAsync(path, text, "# local", token));
        Assert.False(File.Exists(path));
        folder.Delete();
        Assert.Equal(WorkspaceFileWriteResult.Missing,
            await _files.WriteExistingTextIfUnchangedAsync(path, text, "# local", token));
        Assert.False(Directory.Exists(folder.FullName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewlySavedTextIsAValidBaselineForTheNextOriginalPathSave(bool createNew)
    {
        var token = TestContext.Current.CancellationToken;
        var path = Path.Combine(_root.FullName, "saved-as.ps1");
        const string firstDraft = "\uFEFF# literal BOM";
        if (createNew)
        {
            await _files.CreateNewTextAsync(path, firstDraft, token);
        }
        else
        {
            await _files.WriteAllTextAsync(path, firstDraft, token);
        }
        Assert.Equal(firstDraft, await _files.ReadAllTextAsync(path, token));
        Assert.Equal(WorkspaceFileWriteResult.Saved,
            await _files.WriteExistingTextIfUnchangedAsync(path, firstDraft, "# next", token));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
