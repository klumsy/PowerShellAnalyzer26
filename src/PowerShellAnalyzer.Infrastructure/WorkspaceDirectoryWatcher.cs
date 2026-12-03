namespace PowerShellAnalyzer.Infrastructure;

internal static class WorkspaceDirectoryWatcher
{
    internal static IDisposable? Open(string workspaceRoot, string directoryPath, Action changed, CancellationToken token)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            if (!IsUnlinkedWorkspaceDirectory(workspaceRoot, directoryPath, token))
            {
                return null;
            }

            watcher = new FileSystemWatcher(directoryPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
            };
            watcher.Created += (_, _) => changed();
            watcher.Deleted += (_, _) => changed();
            watcher.Renamed += (_, _) => changed();
            // Native buffers can overflow. The notification is a reason to reread, not a list of mutations to replay.
            watcher.Error += (_, _) => changed();
            token.ThrowIfCancellationRequested();
            watcher.EnableRaisingEvents = true;
            var result = watcher;
            watcher = null;
            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            watcher?.Dispose();
        }
    }

    internal static bool IsUnlinkedWorkspaceDirectory(string workspaceRoot, string directoryPath, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(workspaceRoot) || !Path.IsPathFullyQualified(directoryPath))
        {
            return false;
        }

        var relative = Path.GetRelativePath(workspaceRoot, directoryPath);
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relative) || segments.Any(part => part == ".."))
        {
            return false;
        }
        var directory = workspaceRoot;
        if (!IsPlainDirectory(directory))
        {
            return false;
        }
        foreach (var segment in segments.Where(part => part != "."))
        {
            token.ThrowIfCancellationRequested();
            directory = Path.Combine(directory, segment);
            if (!IsPlainDirectory(directory))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsPlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
}
