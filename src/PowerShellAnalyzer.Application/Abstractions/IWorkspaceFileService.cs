using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceFileService
{
    Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default);

    // Treat a large or linked branch as unrestored, never a truncated live listing.
    Task<IReadOnlyList<WorkspaceFileEntry>?> ReadExplorerRestoreEntriesAsync(string workspaceRoot, string directoryPath, int maximumEntries,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<WorkspaceFileEntry>?>(null);

    Task<IDisposable?> WatchDirectoryEntriesAsync(string workspaceRoot, string directoryPath, Action changed,
        CancellationToken cancellationToken = default) => Task.FromResult<IDisposable?>(null);

    // A null path requests a rescan after the native watcher loses events.
    Task<IDisposable?> WatchOpenDocumentDirectoryAsync(string directoryPath, Action<string?> changed,
        CancellationToken cancellationToken = default) => Task.FromResult<IDisposable?>(null);

    Task<OpenDocumentDiskState> ReadOpenDocumentDiskStateAsync(string filePath, string committedText,
        CancellationToken cancellationToken = default) => Task.FromResult(OpenDocumentDiskState.Unchecked);

    Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default);

    async Task<WorkspaceDocumentText> ReadDocumentTextAsync(string filePath, CancellationToken cancellationToken = default) =>
        new(await ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false));

    // Return null rather than a partial file if the decoded text exceeds the limit.
    Task<string?> ReadTextWithinLimitAsync(string filePath, int maxCharacters, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Bounded file reading is unavailable.");

    async Task<WorkspaceDocumentText?> ReadDocumentTextWithinLimitAsync(string filePath, int maxCharacters,
        CancellationToken cancellationToken = default) =>
        await ReadTextWithinLimitAsync(filePath, maxCharacters, cancellationToken).ConfigureAwait(false) is { } text ? new(text) : null;

    Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default);

    // Compare decoded text at the write boundary; never create a missing original.
    Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
        CancellationToken cancellationToken = default);

    async Task<WorkspaceDocumentWriteResult> WriteExistingDocumentIfUnchangedAsync(string filePath, WorkspaceDocumentText expected,
        string content, CancellationToken cancellationToken = default) =>
        new(await WriteExistingTextIfUnchangedAsync(filePath, expected.Text, content, cancellationToken).ConfigureAwait(false));

    Task<OpenDocumentDiskState> ReadOpenDocumentDiskStateAsync(string filePath, WorkspaceDocumentText committed,
        CancellationToken cancellationToken = default) => ReadOpenDocumentDiskStateAsync(filePath, committed.Text, cancellationToken);

    Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default);

    Task WriteDocumentTextAsync(string filePath, WorkspaceDocumentText document, bool createNew,
        CancellationToken cancellationToken = default) => createNew
        ? CreateNewTextAsync(filePath, document.Text, cancellationToken)
        : WriteAllTextAsync(filePath, document.Text, cancellationToken);

    // Create only the last component, and fail if it already exists.
    Task CreateNewDirectoryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string name,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("Folder creation is unavailable.");

    Task RenameWorkspaceEntryAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string oldName, string newName,
        bool isDirectory, CancellationToken cancellationToken = default) => throw new NotSupportedException("Workspace rename is unavailable.");

    Task MoveWorkspaceEntryAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string name, bool isDirectory, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Workspace move is unavailable.");

    Task DuplicateWorkspaceFileAsync(string workspaceRoot, IReadOnlyList<string> parentSegments, string sourceName, string copyName,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("Workspace file duplication is unavailable.");

    Task CopyWorkspaceFileAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string sourceName, string copyName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Workspace file copying is unavailable.");

    Task CopyWorkspaceDirectoryAsync(string workspaceRoot, IReadOnlyList<string> sourceParent, IReadOnlyList<string> destinationParent,
        string sourceName, string copyName, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Workspace folder copying is unavailable.");

    Task ImportLocalEntryAsync(string sourcePath, bool isDirectory, string workspaceRoot, IReadOnlyList<string> destinationParent,
        string name, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Clipboard file import is unavailable.");

    Task WriteNewResultsCsvAsync(string path, IReadOnlyList<string> columns, IReadOnlyList<ResultTableRow> rows,
        CancellationToken cancellationToken = default) => throw new NotSupportedException("Results export is unavailable.");
}
