using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceFileService : IWorkspaceFileService
{
    public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        var entries = new List<WorkspaceFileEntry>();

        foreach (var directory in Directory.EnumerateDirectories(directoryPath).OrderBy(static item => item, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directoryInfo = new DirectoryInfo(directory);
            var hasChildren = directoryInfo.EnumerateFileSystemInfos().Any();
            entries.Add(new WorkspaceFileEntry(directoryInfo.Name, directoryInfo.FullName, true, hasChildren));
        }

        foreach (var file in Directory.EnumerateFiles(directoryPath).OrderBy(static item => item, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileInfo = new FileInfo(file);
            entries.Add(new WorkspaceFileEntry(fileInfo.Name, fileInfo.FullName, false, false));
        }

        return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(entries);
    }

    public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return File.ReadAllTextAsync(filePath, cancellationToken);
    }

    public async Task WriteAllTextAsync(string filePath, string content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(filePath, content, cancellationToken).ConfigureAwait(false);
    }
}
