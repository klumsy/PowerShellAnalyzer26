using System.Text;
using System.Runtime.InteropServices;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceTextSearch : IWorkspaceTextSearch
{
    private const int MaxMatches = 250;
    private const int MaxFileBytes = 512 * 1024;
    private const int MaxLineLength = 8192;
    private const int MaxScannedBytes = 32 * 1024 * 1024;
    private static readonly HashSet<string> SearchExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".psm1", ".psd1", ".ps1xml", ".xml", ".json", ".md", ".txt"
    };
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".idea", ".repoql", ".vs", "Agentworking", "bin", "node_modules", "obj"
    };
    private readonly SemaphoreSlim _scanSlots = new(2, 2);

    public async Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, string? folder = null)
    {
        await _scanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SearchAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), query,
                matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, openBuffers, cancellationToken, folder), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanSlots.Release();
        }
    }

    public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) => Task.Run(async () =>
        IsSupported(filePath)
            ? (await ReadDiskSourceAsync(root, filePath, new byte[MaxFileBytes + 1], cancellationToken).ConfigureAwait(false)).Text
            : null, cancellationToken);

    private static async Task<WorkspaceTextSearchResults> SearchAsync(string root, string query, StringComparison comparison,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, string? folder)
    {
        if (query.Length > 256 || string.IsNullOrWhiteSpace(query) || query.Contains('\r') || query.Contains('\n'))
        {
            return new([], false, false, 0);
        }

        if (folder is not null)
        {
            if (!Path.IsPathFullyQualified(folder))
            {
                throw new ArgumentException("A search folder must be an absolute path.", nameof(folder));
            }
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (WorkspaceFileDiscovery.GetDescendantRelativePath(root, folder) is not { } relative ||
                relative.Split(Path.DirectorySeparatorChar).Any(IgnoredDirectories.Contains))
            {
                throw new IOException("The selected folder is outside the workspace or excluded from workspace search.");
            }
        }

        var indexed = WorkspaceFileDiscovery.Scan(root, cancellationToken,
            directory => !IgnoredDirectories.Contains(directory), IsSupported, folderScope: folder);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var sources = indexed.Files.ToDictionary(file => file.FullPath,
            file => (file.RelativePath, Buffer: (WorkspaceTextBuffer?)null), pathComparer);
        foreach (var open in openBuffers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = folder is null ? Path.GetRelativePath(root, open.FullPath) :
                WorkspaceFileDiscovery.GetDescendantRelativePath(folder, open.FullPath);
            if (relative is null) continue;
            var segments = relative.Split(Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative) || segments[0] is "." or ".." || !IsSupported(relative) ||
                segments.SkipLast(1).Any(IgnoredDirectories.Contains) ||
                folder is not null && !WorkspaceFileDiscovery.CanOpen(root, open.FullPath, cancellationToken))
            {
                continue;
            }

            sources[open.FullPath] = (relative.Replace(Path.DirectorySeparatorChar, '/'), open);
        }

        var matches = new List<WorkspaceTextMatch>();
        var buffer = new byte[MaxFileBytes + 1];
        var skipped = indexed.UnreadableFolders;
        var scannedBytes = 0;
        var scanLimit = indexed.LimitReached;
        foreach (var (path, (relative, openBuffer)) in sources.OrderBy(entry => entry.Value.RelativePath, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(entry => entry.Value.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scannedBytes >= MaxScannedBytes)
            {
                scanLimit = true;
                break;
            }

            string? text;
            if (openBuffer is not null)
            {
                text = openBuffer.Text;
                if (text.Length > WorkspaceTextMatch.MaxSourceCharacters)
                {
                    skipped++;
                    continue;
                }
                scannedBytes += text.Length * sizeof(char);
            }
            else
            {
                var candidate = await ReadDiskSourceAsync(root, path, buffer, cancellationToken).ConfigureAwait(false);
                text = candidate.Text;
                scannedBytes += candidate.BytesRead;
            }

            if (text is null || text.Contains('\0'))
            {
                skipped++;
                continue;
            }

            using var lines = new StringReader(text);
            var lineNumber = 0;
            while (lines.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (line.Length > MaxLineLength)
                {
                    scanLimit = true;
                    continue;
                }

                var next = 0;
                while (line.IndexOf(query, next, comparison) is var index && index >= 0)
                {
                    if (matches.Count == MaxMatches)
                    {
                        return new(matches, true, scanLimit, skipped);
                    }

                    next = index + query.Length;
                    var previewStart = Math.Max(0, index - 35);
                    var previewEnd = Math.Min(line.Length, next + 86);
                    if (previewStart > 0 && char.IsLowSurrogate(line[previewStart])) previewStart--;
                    if (previewEnd < line.Length && char.IsLowSurrogate(line[previewEnd])) previewEnd++;
                    matches.Add(new(path, relative, lineNumber, index + 1, line,
                        (previewStart > 0 ? "\u2026" : "") + line[previewStart..index], line[index..next],
                        line[next..previewEnd] + (previewEnd < line.Length ? "\u2026" : ""), openBuffer is not null, openBuffer?.IsDirty == true));
                }
            }
        }

        return new(matches, false, scanLimit, skipped);
    }

    private static async Task<(string? Text, int BytesRead)> ReadDiskSourceAsync(string root, string path, byte[] buffer,
        CancellationToken cancellationToken)
    {
        var read = 0;
        try
        {
            await using var stream = OpenDiskSource(root, path, cancellationToken);
            if (stream is null || !stream.CanSeek)
            {
                return default;
            }
            var length = stream.Length;
            if (length == 0) return (string.Empty, 0);
            if (length > MaxFileBytes) return default;

            read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken).ConfigureAwait(false);
            if (read > MaxFileBytes) return (null, read);

            using var reader = new StreamReader(new MemoryStream(buffer, 0, read), new UTF8Encoding(false, true));
            var text = reader.ReadToEnd();
            return (text.Contains('\0') ? null : text, read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return (null, read);
        }
    }

    private static FileStream? OpenDiskSource(string root, string path, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() &&
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            return UnixWorkspaceRead.Open(root, path, cancellationToken);
        }

        return WorkspaceFileDiscovery.CanOpen(root, path, cancellationToken)
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan)
            : null;
    }

    private static bool IsSupported(string path) => SearchExtensions.Contains(Path.GetExtension(path));
}
