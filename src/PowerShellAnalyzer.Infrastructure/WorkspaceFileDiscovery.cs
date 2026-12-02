using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceFileDiscovery : IWorkspaceFileDiscovery
{
    internal const int MaxFolders = 512;
    internal const int MaxEntries = 20_000;
    internal const int MaxFiles = 4_000;

    public Task<WorkspaceFileSnapshot> ScanAsync(string root, CancellationToken cancellationToken,
        Func<string, bool>? includeDirectory = null, Func<string, bool>? includeFile = null,
        Func<string, bool, bool>? includePath = null) =>
        Task.Run(() => Scan(Path.GetFullPath(root), cancellationToken, includeDirectory, includeFile, includePath), cancellationToken);

    public Task<bool> CanOpenAsync(string root, string filePath, CancellationToken cancellationToken) =>
        Task.Run(() => CanOpen(Path.GetFullPath(root), filePath, cancellationToken), cancellationToken);

    internal static WorkspaceFileSnapshot Scan(string root, CancellationToken cancellationToken,
        Func<string, bool>? includeDirectory = null, Func<string, bool>? includeFile = null,
        Func<string, bool, bool>? includePath = null)
    {
        var files = new List<WorkspaceFileMatch>();
        var pending = new Queue<DirectoryInfo>();
        var rootFolder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(root));
        pending.Enqueue(rootFolder);
        var unreadableFolders = 0;
        var queuedFolders = 1;
        var inspectedEntries = 0;
        var limitReached = false;
        while (pending.TryDequeue(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Recheck queued folders before enumerating; a directory may have changed since it was found.
                if (IsLink(File.GetAttributes(folder.FullName)))
                {
                    if (ReferenceEquals(folder, rootFolder))
                    {
                        throw new IOException("Workspace search does not scan linked workspace folders.");
                    }

                    continue;
                }

                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++inspectedEntries > MaxEntries || files.Count == MaxFiles)
                    {
                        return new WorkspaceFileSnapshot(files, true, unreadableFolders);
                    }

                    if (includePath?.Invoke(entry.FullName, entry is DirectoryInfo) == false || IsLink(entry.Attributes))
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo subfolder)
                    {
                        if (string.Equals(subfolder.Name, ".git", StringComparison.OrdinalIgnoreCase) ||
                            includeDirectory?.Invoke(subfolder.Name) == false)
                        {
                            continue;
                        }

                        if (queuedFolders < MaxFolders)
                        {
                            pending.Enqueue(subfolder);
                            queuedFolders++;
                        }
                        else
                        {
                            limitReached = true;
                        }
                    }
                    else if (includeFile?.Invoke(entry.Name) != false)
                    {
                        var relative = Path.GetRelativePath(rootFolder.FullName, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                        files.Add(new WorkspaceFileMatch(entry.FullName, relative));
                    }
                }
            }
            catch (Exception error) when (!ReferenceEquals(folder, rootFolder) && error is IOException or UnauthorizedAccessException)
            {
                unreadableFolders++;
            }
        }

        return new WorkspaceFileSnapshot(files, limitReached, unreadableFolders);
    }

    internal static string? GetDescendantRelativePath(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return null;
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, fullPath);
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        // Don't let GetRelativePath fold a case-distinct sibling on a case-sensitive macOS volume.
        return !Path.IsPathRooted(relative) && segments.Length > 0 && segments[0] is not ("." or "..") &&
            string.Equals(Path.GetFullPath(relative, root), fullPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? relative : null;
    }

    internal static bool CanOpen(string root, string path, CancellationToken cancellationToken)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        if (GetDescendantRelativePath(root, path) is not { } relative)
        {
            return false;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        try
        {
            var current = root;
            for (var index = 0; index <= segments.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(current);
                var shouldBeDirectory = index < segments.Length;
                if (IsLink(attributes) || attributes.HasFlag(FileAttributes.Directory) != shouldBeDirectory)
                {
                    return false;
                }

                if (index < segments.Length)
                {
                    current = Path.Combine(current, segments[index]);
                }
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLink(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;
}
