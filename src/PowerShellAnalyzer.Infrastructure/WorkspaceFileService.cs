using System.Text;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceFileService : IWorkspaceFileService
{
    private readonly WorkspaceDocumentAccess _documentAccess;

    public WorkspaceFileService() : this(new()) { }

    internal WorkspaceFileService(WorkspaceDocumentAccess documentAccess) => _documentAccess = documentAccess;

    public Task<IDisposable?> WatchDirectoryEntriesAsync(string workspaceRoot, string directoryPath, Action changed,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WorkspaceDirectoryWatcher.Open(workspaceRoot, directoryPath, changed, cancellationToken), cancellationToken);

    public Task<IDisposable?> WatchOpenDocumentDirectoryAsync(string directoryPath, Action<string?> changed,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => OpenDocumentDiskMonitor.Watch(directoryPath, changed, cancellationToken), cancellationToken);

    public Task<OpenDocumentDiskState> ReadOpenDocumentDiskStateAsync(string filePath, string committedText,
        CancellationToken cancellationToken = default) =>
        ReadOpenDocumentDiskStateAsync(filePath, new WorkspaceDocumentText(committedText), cancellationToken);

    public Task<OpenDocumentDiskState> ReadOpenDocumentDiskStateAsync(string filePath, WorkspaceDocumentText committed,
        CancellationToken cancellationToken = default) =>
        Path.IsPathFullyQualified(filePath)
            ? WithDocumentAccessAsync(filePath, path => OpenDocumentDiskMonitor.ReadAsync(path, committed, cancellationToken), cancellationToken)
            : Task.FromResult(OpenDocumentDiskState.Unchecked);

    public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        return Task.Run(() => GetEntries(directoryPath, maximumEntries: int.MaxValue, cancellationToken)!, cancellationToken);
    }

    public Task<IReadOnlyList<WorkspaceFileEntry>?> ReadExplorerRestoreEntriesAsync(string workspaceRoot, string directoryPath, int maximumEntries,
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<WorkspaceFileEntry>?>(() =>
    {
        if (maximumEntries <= 0 || !WorkspaceDirectoryWatcher.IsUnlinkedWorkspaceDirectory(workspaceRoot, directoryPath, cancellationToken)) return null;
        var entries = GetEntries(directoryPath, maximumEntries, cancellationToken);
        return entries is not null && WorkspaceDirectoryWatcher.IsUnlinkedWorkspaceDirectory(workspaceRoot, directoryPath, cancellationToken)
            ? entries : null;
    }, cancellationToken);

    private static IReadOnlyList<WorkspaceFileEntry>? GetEntries(string directoryPath, int maximumEntries, CancellationToken cancellationToken)
    {
        var entries = new List<WorkspaceFileEntry>();
        foreach (var child in new DirectoryInfo(directoryPath).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (WorkspaceEntryMutation.IsTransferStagingName(child.Name)) continue;
            if (entries.Count == maximumEntries) return null;
            entries.Add(new WorkspaceFileEntry(child.Name, child.FullName, child is DirectoryInfo,
                child is DirectoryInfo directory && MightContainChildren(directory))
            {
                HiddenAttribute = HasHiddenAttribute(child)
            });
        }

        return entries.OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }

    private static bool MightContainChildren(DirectoryInfo directory)
    {
        try
        {
            return directory.EnumerateFileSystemInfos().Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Keep the parent usable, and let expanding this row surface its own error.
            return true;
        }
    }

    private static bool HasHiddenAttribute(FileSystemInfo entry)
    {
        // Unix reports dot names as hidden; track that separately so a rename
        // to a visible name does not carry the old dot-name classification.
        if (!OperatingSystem.IsWindows() && entry.Name.StartsWith('.')) return false;
        try
        {
            var attributes = entry.Attributes;
            return attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.Hidden);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) =>
        WithDocumentAccessAsync(filePath, path => File.ReadAllTextAsync(path, cancellationToken), cancellationToken);

    public Task<WorkspaceDocumentText> ReadDocumentTextAsync(string filePath, CancellationToken cancellationToken = default) =>
        WithDocumentAccessAsync(filePath, async path =>
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            var (reader, encoding) = await WorkspaceDocumentCodec.OpenReaderAsync(stream, cancellationToken).ConfigureAwait(false);
            using (reader) return new WorkspaceDocumentText(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false), encoding);
        }, cancellationToken);

    public async Task<string?> ReadTextWithinLimitAsync(string filePath, int maxCharacters, CancellationToken cancellationToken = default) =>
        (await ReadDocumentTextWithinLimitAsync(filePath, maxCharacters, cancellationToken).ConfigureAwait(false))?.Text;

    public Task<WorkspaceDocumentText?> ReadDocumentTextWithinLimitAsync(string filePath, int maxCharacters,
        CancellationToken cancellationToken = default) =>
        WithDocumentAccessAsync(filePath, path => ReadDocumentTextWithinLimitCoreAsync(path, maxCharacters, cancellationToken), cancellationToken);

    private static async Task<WorkspaceDocumentText?> ReadDocumentTextWithinLimitCoreAsync(string filePath, int maxCharacters, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCharacters);
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
            ? UnixWorkspaceRead.OpenOrdinaryDocument(filePath)
            : new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var (reader, encoding) = await WorkspaceDocumentCodec.OpenReaderAsync(stream, cancellationToken).ConfigureAwait(false);
        using (reader)
        {
            var buffer = new char[checked(maxCharacters + 1)];
            var count = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            return count > maxCharacters ? null : new(new string(buffer, 0, count), encoding);
        }
    }

    public Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
        WriteDocumentTextAsync(filePath, new(content), createNew: false, cancellationToken);

    public Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default) =>
        WriteDocumentTextAsync(filePath, new(content), createNew: true, cancellationToken);

    public Task WriteDocumentTextAsync(string filePath, WorkspaceDocumentText document, bool createNew,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var path = Path.GetFullPath(filePath);
        using var lease = await _documentAccess.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        var encoding = WorkspaceDocumentCodec.ValidateForWrite(document);
        if (!createNew && Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, createNew ? FileMode.CreateNew : FileMode.Create,
            FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        // Once the destination has been created/truncated, complete the write.
        await using var writer = new StreamWriter(stream, encoding, leaveOpen: true);
        await writer.WriteAsync(document.Text).ConfigureAwait(false);
    }, cancellationToken);

    public async Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
        CancellationToken cancellationToken = default) =>
        (await WriteExistingDocumentIfUnchangedAsync(filePath, new(expectedText), content, cancellationToken).ConfigureAwait(false)).Result;

    public Task<WorkspaceDocumentWriteResult> WriteExistingDocumentIfUnchangedAsync(string filePath, WorkspaceDocumentText expected,
        string content, CancellationToken cancellationToken = default) =>
        WithDocumentAccessAsync(filePath, path => WriteExistingTextCoreAsync(path, expected, content, cancellationToken), cancellationToken);

    private Task<T> WithDocumentAccessAsync<T>(string filePath, Func<string, Task<T>> operation, CancellationToken token) => Task.Run(async () =>
    {
        var path = Path.GetFullPath(filePath);
        using var lease = await _documentAccess.AcquireAsync(path, token).ConfigureAwait(false);
        return await operation(path).ConfigureAwait(false);
    }, token);

    private static async Task<WorkspaceDocumentWriteResult> WriteExistingTextCoreAsync(string path, WorkspaceDocumentText expected, string content,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var commitStarted = false;
        try
        {
            WorkspaceDocumentText written;
            // Keep the encoding, comparison and write on one handle. Unix sharing is advisory, not a compare-and-swap.
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                if (await WorkspaceDocumentCodec.MatchAsync(stream, expected, cancellationToken).ConfigureAwait(false) is not { } originalEncoding)
                    return new(WorkspaceFileWriteResult.Changed);

                written = new(content, new WorkspaceDocumentText(content, originalEncoding).EncodingForWrite);
                var encoding = WorkspaceDocumentCodec.ValidateForWrite(written);

                stream.Position = 0;
                cancellationToken.ThrowIfCancellationRequested();
                commitStarted = true;
                // Finish a started commit rather than cancel mid-write and leave a partial file.
                await using (var writer = new StreamWriter(stream, encoding, leaveOpen: true))
                {
                    await writer.WriteAsync(content).ConfigureAwait(false);
                }
                stream.SetLength(stream.Position);
            }

            // A rename or unlink can detach an open handle. Verify the path before marking the draft saved.
            await using var visible = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            return await WorkspaceDocumentCodec.MatchAsync(visible, written, CancellationToken.None).ConfigureAwait(false) is not null
                ? new(WorkspaceFileWriteResult.Saved, written.Encoding)
                : new(WorkspaceFileWriteResult.Changed);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!commitStarted)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            return new(WorkspaceFileWriteResult.Missing);
        }
        catch (DecoderFallbackException)
        {
            return new(WorkspaceFileWriteResult.Changed);
        }
    }

    public Task CreateNewDirectoryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string name,
        CancellationToken cancellationToken = default)
    {
        var segments = parentSegments.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.CreateDirectory(workspaceRoot, segments, name, cancellationToken), cancellationToken);
    }

    public Task RenameWorkspaceEntryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string oldName, string newName,
        bool isDirectory, CancellationToken cancellationToken = default)
    {
        var segments = parentSegments.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.Rename(workspaceRoot, segments, oldName, newName, isDirectory,
            cancellationToken), cancellationToken);
    }

    public Task MoveWorkspaceEntryAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string name, bool isDirectory, CancellationToken cancellationToken = default)
    {
        var from = sourceParent.ToArray();
        var to = destinationParent.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.Move(workspaceRoot, from, to, name, isDirectory, cancellationToken), cancellationToken);
    }

    public Task WriteNewResultsCsvAsync(string path, IReadOnlyList<string> columns, IReadOnlyList<ResultTableRow> rows,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WriteNewResultsCsv(path, columns, rows, cancellationToken), cancellationToken);

    public Task DuplicateWorkspaceFileAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string sourceName, string copyName,
        CancellationToken cancellationToken = default) =>
        CopyWorkspaceFileAsync(workspaceRoot, parentSegments, parentSegments, sourceName, copyName, cancellationToken);

    public Task CopyWorkspaceFileAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string sourceName, string copyName, CancellationToken cancellationToken = default)
    {
        var from = sourceParent.ToArray();
        var to = destinationParent.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.CopyFile(workspaceRoot, from, to, sourceName, copyName,
            cancellationToken), cancellationToken);
    }

    public Task CopyWorkspaceDirectoryAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string sourceName, string copyName, CancellationToken cancellationToken = default)
    {
        var from = sourceParent.ToArray();
        var to = destinationParent.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.CopyDirectory(workspaceRoot, from, to, sourceName, copyName,
            cancellationToken), cancellationToken);
    }

    public Task ImportLocalEntryAsync(string sourcePath, bool isDirectory, string workspaceRoot, IReadOnlyList<string> destinationParent,
        string name, CancellationToken cancellationToken = default)
    {
        var to = destinationParent.ToArray();
        return Task.Run(() => WorkspaceEntryMutation.Import(sourcePath, isDirectory, workspaceRoot, to, name, cancellationToken),
            cancellationToken);
    }

    private static void WriteNewResultsCsv(string path, IReadOnlyList<string> columns, IReadOnlyList<ResultTableRow> rows,
        CancellationToken token)
    {
        var destination = Path.GetFullPath(path);
        var staging = Path.Combine(Path.GetDirectoryName(destination)!, $".psa-results-{Guid.NewGuid():N}.tmp");
        var ownsStaging = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsStaging = true;
                using var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true));
                ResultsCsvWriter.Write(writer, columns, rows, token);
            }
            // Publish only a complete file, without replacing even a newly created destination.
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: false);
            ownsStaging = false;
        }
        finally
        {
            if (ownsStaging)
            {
                try
                {
                    File.Delete(staging);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Preserve the original error if the destination directory has become unavailable.
                }
            }
        }
    }

}
