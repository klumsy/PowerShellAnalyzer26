using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceFileService : IWorkspaceFileService
{
    public Task<IReadOnlyList<WorkspaceFileEntry>> GetEntriesAsync(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        return Task.Run(() => GetEntries(directoryPath, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<WorkspaceFileEntry> GetEntries(string directoryPath, CancellationToken cancellationToken)
    {
        var entries = new List<WorkspaceFileEntry>();
        foreach (var child in new DirectoryInfo(directoryPath).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(new WorkspaceFileEntry(child.Name, child.FullName, child is DirectoryInfo,
                child is DirectoryInfo directory && MightContainChildren(directory)));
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

    public async Task CreateNewTextAsync(string filePath, string content, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
