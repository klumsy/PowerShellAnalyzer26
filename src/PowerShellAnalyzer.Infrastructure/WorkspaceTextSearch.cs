using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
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
        Task.Run<IWorkspaceFolderSearchRoot?>(() => UnixWorkspaceSearchAnchor.Capture(root, cancellationToken) is { } anchor
            ? new AnchoredSearch(this, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), anchor) : null, cancellationToken);

    public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchPathFilter? files = null) =>
        FindCoreAsync(root, query, matchCase, openBuffers, cancellationToken, null, null, files);

    private async Task<WorkspaceTextSearchResults> FindCoreAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, UnixWorkspaceSearchAnchor? anchor, string? folder,
        WorkspaceSearchPathFilter? files)
    {
        await _scanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SearchAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), query,
                matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase, openBuffers, cancellationToken, anchor, folder, files), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _scanSlots.Release();
        }
    }

    public Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (!IsSupported(filePath)) return null;
        var buffer = ArrayPool<byte>.Shared.Rent(MaxFileBytes + 1);
        try
        {
            return (await ReadDiskSourceAsync(root, filePath, buffer, cancellationToken).ConfigureAwait(false)).Text;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }, cancellationToken);

    private static async Task<WorkspaceTextSearchResults> SearchAsync(string root, string query, StringComparison comparison,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, UnixWorkspaceSearchAnchor? anchor, string? folder,
        WorkspaceSearchPathFilter? files)
    {
        if (query.Length > 256 || string.IsNullOrWhiteSpace(query) || query.Contains('\r') || query.Contains('\n'))
        {
            return new([], false, false, 0);
        }

        anchor?.CheckCurrent(cancellationToken);
        var indexed = anchor is null
            ? WorkspaceFileDiscovery.Scan(root, cancellationToken, directory => !IgnoredDirectories.Contains(directory), IsSupported,
                files is null ? null : (path, directory) => Includes(RelativePath(root, path), directory))
            : anchor.Scan(folder!, directory => !IgnoredDirectories.Contains(directory), IsSupported, cancellationToken,
                files is null ? null : Includes);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var sources = indexed.Files.ToDictionary(file => file.FullPath,
            file => (file.RelativePath, Buffer: (WorkspaceTextBuffer?)null), pathComparer);
        var scopedBuffers = new Dictionary<string, List<ScopedBuffer>>(StringComparer.OrdinalIgnoreCase);
        foreach (var open in openBuffers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fromRoot = anchor?.GetRelativePath(open.FullPath);
            var relative = anchor is null ? Path.GetRelativePath(root, open.FullPath) :
                RelativeToScope(folder!, fromRoot, StringComparison.OrdinalIgnoreCase);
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

            if (anchor is null)
            {
                var path = relative.Replace(Path.DirectorySeparatorChar, '/');
                if (files?.IncludesFile(path) != false)
                    sources[open.FullPath] = (path, open);
            }
            else
            {
                // A folded name only locates candidates. Open buffers never add a second scoped source.
                if (!scopedBuffers.TryGetValue(fromRoot!, out var candidates))
                    scopedBuffers.Add(fromRoot!, candidates = []);
                candidates.Add(new(fromRoot!, open));
            }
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

            var hints = anchor?.GetRelativePath(path) is { } key ? scopedBuffers.GetValueOrDefault(key) : null;
            var disk = openBuffer is null || anchor is not null
                ? await ReadDiskSourceAsync(root, path, buffer, cancellationToken, anchor, hints).ConfigureAwait(false) : default;
            scannedBytes += disk.BytesRead;
            var candidate = anchor is null ? openBuffer : disk.Buffer;
            // A clean buffer can itself be stale. Check the whole saved baseline, not just the matching line.
            var eligibleBuffer = anchor is null || disk.Text is not null &&
                string.Equals(disk.Text, candidate?.SavedText ?? (candidate?.IsDirty == false ? candidate.Text : null), StringComparison.Ordinal)
                ? candidate : null;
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
            string? sourceFingerprint = null;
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
                        eligibleBuffer?.IsDirty == true, anchor is not null ? eligibleBuffer : null, disk.Witness?.Identity)
                    {
                        SourceFingerprint = anchor is null ? sourceFingerprint ??= WorkspaceTextMatch.Fingerprint(text) : null
                    });
                }
            }
        }

        anchor?.CheckCurrent(cancellationToken);
        return new(matches, false, scanLimit, skipped);

        bool Includes(string path, bool directory) =>
            (directory ? files?.IncludesDirectory(path) : files?.IncludesFile(path)) != false;

        static string RelativePath(string root, string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
    }

    private readonly record struct DiskSource(string? Text, int BytesRead,
        UnixWorkspaceSearchAnchor.FileWitness? Witness = null, WorkspaceTextBuffer? Buffer = null);
    private sealed record ScopedBuffer(string Relative, WorkspaceTextBuffer Buffer);

    private static async Task<DiskSource> ReadDiskSourceAsync(string root, string path, byte[] buffer,
        CancellationToken cancellationToken, UnixWorkspaceSearchAnchor? anchor = null, List<ScopedBuffer>? hints = null)
    {
        var read = 0;
        try
        {
            var relative = anchor?.GetRelativePath(path);
            UnixWorkspaceSearchAnchor.FileWitness witness = default;
            SafeFileHandle? retainedParent = null;
            await using var stream = anchor is null ? OpenDiskSource(root, path, cancellationToken) :
                relative is not null ? anchor.OpenRead(relative, cancellationToken, out witness, out retainedParent) : null;
            using var parent = retainedParent;
            if (stream is null || !stream.CanSeek)
            {
                return default;
            }
            var length = stream.Length;
            if (length == 0 && anchor is null) return new(string.Empty, 0);
            if (length > MaxFileBytes) return default;

            read = await stream.ReadAtLeastAsync(buffer.AsMemory(0, MaxFileBytes + 1), MaxFileBytes + 1, false, cancellationToken)
                .ConfigureAwait(false);
            if (read > MaxFileBytes || anchor is not null && !anchor.IsVisibleFile(relative!, witness)) return new(null, read);

            using var reader = new StreamReader(new MemoryStream(buffer, 0, read), new UTF8Encoding(false, true));
            var text = reader.ReadToEnd();
            if (text.Contains('\0')) return new(null, read);
            // Resolve candidate names while the enumerated file and its parent are still pinned.
            var openBuffer = anchor is not null && hints is not null
                ? ResolveScopedBuffer(anchor, relative!, witness, hints, cancellationToken) : null;
            return new(text, read, anchor is null ? null : witness, openBuffer);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new(null, read);
        }
    }

    private static WorkspaceTextBuffer? ResolveScopedBuffer(UnixWorkspaceSearchAnchor anchor, string relative,
        UnixWorkspaceSearchAnchor.FileWitness disk, List<ScopedBuffer> candidates, CancellationToken token)
    {
        WorkspaceTextBuffer? match = null;
        foreach (var candidate in candidates)
        {
            if (candidate.Relative != relative && !disk.CaseInsensitive) continue;
            if (anchor.ProbeFile(candidate.Relative, token) is not { } resolved || resolved.Identity != disk.Identity ||
                (candidate.Relative != relative && !resolved.CaseInsensitive)) continue;
            if (match is not null) return null; // No precedence between two buffers for the same file.
            match = candidate.Buffer;
        }
        return match;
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

    private static string? RelativeToScope(string folder, string? relative, StringComparison comparison = StringComparison.Ordinal) =>
        relative is not null && relative.Length > folder.Length + 1 && relative[folder.Length] == '/' &&
        relative.StartsWith(folder, comparison) ? relative[(folder.Length + 1)..] : null;

    private sealed class AnchoredSearch(WorkspaceTextSearch owner, string root, UnixWorkspaceSearchAnchor anchor) : IWorkspaceFolderSearchRoot
    {
        public Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken token, WorkspaceSearchPathFilter? files = null) =>
            owner.FindCoreAsync(root, query, matchCase, openBuffers, token, anchor, Scope(folder), files);

        public Task<WorkspaceFolderTextSource?> ReadSourceAsync(string folder, string path, CancellationToken token) => Task.Run(async () =>
        {
            var relative = anchor.GetRelativePath(path);
            if (RelativeToScope(Scope(folder), relative) is not { } scoped || !IsSupported(scoped) ||
                scoped.Split('/').SkipLast(1).Any(IgnoredDirectories.Contains))
                return null;
            anchor.CheckCurrent(token);
            var source = await ReadDiskSourceAsync(root, path, new byte[MaxFileBytes + 1], token, anchor).ConfigureAwait(false);
            anchor.CheckCurrent(token);
            return source is { Text: { } text, Witness: { } witness } ? new WorkspaceFolderTextSource(text, witness.Identity) : null;
        }, token);

        private string Scope(string folder) =>
            anchor.GetRelativePath(Path.TrimEndingDirectorySeparator(folder)) is { } relative &&
            !relative.Split('/').Any(IgnoredDirectories.Contains) ? relative :
            throw new IOException("The selected folder is outside the workspace or excluded from workspace search.");

        public void Dispose() => anchor.Dispose();
    }
}
