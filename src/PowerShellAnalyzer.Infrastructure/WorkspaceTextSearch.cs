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

    public Task<IWorkspaceFolderSearchRoot?> CaptureFolderSearchRootAsync(string root, CancellationToken cancellationToken) =>
        Task.Run<IWorkspaceFolderSearchRoot?>(() => DarwinWorkspaceSearchAnchor.Capture(root, cancellationToken) is { } anchor
            ? new AnchoredSearch(this, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), anchor) : null, cancellationToken);

    public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken) =>
        FindCoreAsync(root, query, matchCase, openBuffers, cancellationToken, null, null);

    private async Task<WorkspaceTextSearchResults> FindCoreAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, DarwinWorkspaceSearchAnchor? anchor, string? folder)
    {
        await _scanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SearchAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), query,
                matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, openBuffers, cancellationToken, anchor, folder), cancellationToken).ConfigureAwait(false);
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
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, DarwinWorkspaceSearchAnchor? anchor, string? folder)
    {
        if (query.Length > 256 || string.IsNullOrWhiteSpace(query) || query.Contains('\r') || query.Contains('\n'))
        {
            return new([], false, false, 0);
        }

        anchor?.CheckCurrent(cancellationToken);
        var indexed = anchor is null
            ? WorkspaceFileDiscovery.Scan(root, cancellationToken, directory => !IgnoredDirectories.Contains(directory), IsSupported)
            : anchor.Scan(folder!, directory => !IgnoredDirectories.Contains(directory), IsSupported, cancellationToken);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var sources = indexed.Files.ToDictionary(file => file.FullPath,
            file => (file.RelativePath, Buffer: (WorkspaceTextBuffer?)null), pathComparer);
        foreach (var open in openBuffers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fromRoot = anchor?.GetRelativePath(open.FullPath);
            var relative = anchor is null ? Path.GetRelativePath(root, open.FullPath) : RelativeToScope(folder!, fromRoot);
            if (relative is null) continue;
            // Alias-bound tabs have no saved file identity and cannot supply a scoped snapshot.
            if (anchor is not null && !string.Equals(Path.GetFullPath(open.FullPath), anchor.GetCanonicalPath(fromRoot!), StringComparison.Ordinal))
                continue;
            var segments = relative.Split(Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative) || segments[0] is "." or ".." || !IsSupported(relative) ||
                segments.SkipLast(1).Any(IgnoredDirectories.Contains))
            {
                continue;
            }

            var path = anchor is null ? open.FullPath : Path.Combine(root, fromRoot!);
            sources[path] = (relative.Replace(Path.DirectorySeparatorChar, '/'), open);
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

            var disk = openBuffer is null || anchor is not null
                ? await ReadDiskSourceAsync(root, path, buffer, cancellationToken, anchor).ConfigureAwait(false) : default;
            scannedBytes += disk.BytesRead;
            // A clean buffer can itself be stale. Check the whole saved baseline, not just the matching line.
            var eligibleBuffer = anchor is null || disk.Text is not null &&
                string.Equals(disk.Text, openBuffer?.SavedText ?? (openBuffer?.IsDirty == false ? openBuffer.Text : null), StringComparison.Ordinal)
                ? openBuffer : null;
            string? text;
            if (eligibleBuffer is not null)
            {
                text = eligibleBuffer.Text;
                if (text.Length > WorkspaceTextMatch.MaxSourceCharacters)
                {
                    skipped++;
                    continue;
                }
                scannedBytes += text.Length * sizeof(char);
            }
            else
            {
                text = disk.Text;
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
                        anchor?.CheckCurrent(cancellationToken);
                        return new(matches, true, scanLimit, skipped);
                    }

                    next = index + query.Length;
                    var previewStart = Math.Max(0, index - 35);
                    var previewEnd = Math.Min(line.Length, next + 86);
                    if (previewStart > 0 && char.IsLowSurrogate(line[previewStart])) previewStart--;
                    if (previewEnd < line.Length && char.IsLowSurrogate(line[previewEnd])) previewEnd++;
                    matches.Add(new(path, relative, lineNumber, index + 1, line,
                        (previewStart > 0 ? "\u2026" : "") + line[previewStart..index], line[index..next],
                        line[next..previewEnd] + (previewEnd < line.Length ? "\u2026" : ""), eligibleBuffer is not null,
                        eligibleBuffer?.IsDirty == true, anchor is not null ? eligibleBuffer : null));
                }
            }
        }

        anchor?.CheckCurrent(cancellationToken);
        return new(matches, false, scanLimit, skipped);
    }

    private static async Task<(string? Text, int BytesRead)> ReadDiskSourceAsync(string root, string path, byte[] buffer,
        CancellationToken cancellationToken, DarwinWorkspaceSearchAnchor? anchor = null)
    {
        var read = 0;
        try
        {
            var relative = anchor?.GetRelativePath(path);
            await using var stream = anchor is null ? OpenDiskSource(root, path, cancellationToken) :
                relative is not null ? anchor.OpenRead(relative, cancellationToken) : null;
            if (stream is null || !stream.CanSeek)
            {
                return default;
            }
            var length = stream.Length;
            if (length == 0 && anchor is null) return (string.Empty, 0);
            if (length > MaxFileBytes) return default;

            read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken).ConfigureAwait(false);
            if (read > MaxFileBytes || anchor is not null && !anchor.IsVisibleFile(stream, relative!)) return (null, read);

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

    private static string? RelativeToScope(string folder, string? relative) =>
        relative is not null && relative.Length > folder.Length + 1 && relative[folder.Length] == '/' &&
        relative.StartsWith(folder, StringComparison.Ordinal) ? relative[(folder.Length + 1)..] : null;

    private sealed class AnchoredSearch(WorkspaceTextSearch owner, string root, DarwinWorkspaceSearchAnchor anchor) : IWorkspaceFolderSearchRoot
    {
        public Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken token) =>
            owner.FindCoreAsync(root, query, matchCase, openBuffers, token, anchor, Scope(folder));

        public Task<WorkspaceFolderTextSource?> ReadSourceAsync(string folder, string path, CancellationToken token) => Task.Run(async () =>
        {
            var relative = anchor.GetRelativePath(path);
            if (RelativeToScope(Scope(folder), relative) is not { } scoped || !IsSupported(scoped) ||
                scoped.Split('/').SkipLast(1).Any(IgnoredDirectories.Contains))
                return null;
            anchor.CheckCurrent(token);
            var (text, _) = await ReadDiskSourceAsync(root, path, new byte[MaxFileBytes + 1], token, anchor).ConfigureAwait(false);
            anchor.CheckCurrent(token);
            return text is null ? null : new WorkspaceFolderTextSource(anchor.GetCanonicalPath(relative!), text);
        }, token);

        private string Scope(string folder) =>
            anchor.GetRelativePath(Path.TrimEndingDirectorySeparator(folder)) is { } relative &&
            !relative.Split('/').Any(IgnoredDirectories.Contains) ? relative :
            throw new IOException("The selected folder is outside the workspace or excluded from workspace search.");

        public void Dispose() => anchor.Dispose();
    }
}
