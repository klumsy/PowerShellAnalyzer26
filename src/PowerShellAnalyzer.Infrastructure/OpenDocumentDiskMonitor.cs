using System.Buffers;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static class OpenDocumentDiskMonitor
{
    internal static IDisposable? Watch(string directory, Action<string?> changed, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(directory)) return null;
        FileSystemWatcher? watcher = null;
        try
        {
            token.ThrowIfCancellationRequested();
            watcher = new(directory)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            watcher.Changed += (_, e) => changed(e.FullPath);
            watcher.Created += (_, e) => changed(e.FullPath);
            watcher.Deleted += (_, e) => changed(e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                changed(e.OldFullPath);
                changed(e.FullPath);
            };
            watcher.Error += (_, _) => changed(null);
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

    internal static async Task<OpenDocumentDiskState> ReadAsync(string path, string committedText, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path)) return OpenDocumentDiskState.Unchecked;
        token.ThrowIfCancellationRequested();
        var buffer = ArrayPool<char>.Shared.Rent(4096);
        try
        {
            if (OperatingSystem.IsWindows() && (File.GetAttributes(path) &
                    (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
                return OpenDocumentDiskState.Unreadable;
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            var offset = 0;
            while (true)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(0, 4096), token).ConfigureAwait(false);
                if (count == 0) return offset == committedText.Length ? OpenDocumentDiskState.Matches : OpenDocumentDiskState.Changed;
                if (count > committedText.Length - offset || !committedText.AsSpan(offset, count).SequenceEqual(buffer.AsSpan(0, count)))
                    return OpenDocumentDiskState.Changed;
                offset += count;
            }
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return OpenDocumentDiskState.Missing;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return OpenDocumentDiskState.Unreadable;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer, clearArray: true);
        }
    }
}
