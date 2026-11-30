using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceFileService
{
    Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default);

    Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default);

    Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default);

    // Compare decoded text at the write boundary; never create a missing original.
    Task<WorkspaceFileWriteResult> WriteExistingTextIfUnchangedAsync(string filePath, string expectedText, string content,
        CancellationToken cancellationToken = default);

    Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default);
}
