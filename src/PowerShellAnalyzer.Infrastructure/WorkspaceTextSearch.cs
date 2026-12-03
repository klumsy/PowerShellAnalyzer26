using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class WorkspaceTextSearch : IWorkspaceTextSearch
{
    private const int MaxMatches = 250;
    private const int MaxFileBytes = 512 * 1024;
    private const int MaxLineLength = 8192;
    private const int MaxScannedBytes = 32 * 1024 * 1024;
    private const string RegexScanLimitMessage = "The regular expression reached the scan time limit. Narrow the search and try again.";
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan RegexScanBudget = TimeSpan.FromSeconds(2);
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
        Task.Run<IWorkspaceFolderSearchRoot?>(() => CaptureAnchor(root, cancellationToken) is { } anchor
            ? new AnchoredSearch(this, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), anchor) : null, cancellationToken);

    private static WorkspaceSearchAnchor? CaptureAnchor(string root, CancellationToken token) => OperatingSystem.IsWindows()
        ? WindowsWorkspaceSearchAnchor.Capture(root, token) : UnixWorkspaceSearchAnchor.Capture(root, token);

    public Task<WorkspaceTextSearchResults> FindAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken,
        WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
        FindCoreAsync(root, query, matchCase, openBuffers, cancellationToken, null, null, files, regex);

    private async Task<WorkspaceTextSearchResults> FindCoreAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchAnchor? anchor, string? folder,
        WorkspaceSearchPathFilter? files, WorkspaceRegexOptions? regex)
    {
        await _scanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => SearchAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), query, matchCase,
                openBuffers, cancellationToken, anchor, folder, files, regex), cancellationToken).ConfigureAwait(false);
        }
        catch (RegexMatchTimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return InvalidPattern("The regular expression timed out. Simplify the pattern or narrow the file filter.");
        }
        finally
        {
            _scanSlots.Release();
        }
    }

    public async Task<string?> ReadSourceAsync(string root, string filePath, CancellationToken cancellationToken) =>
        (await ReadDocumentSourceAsync(root, filePath, cancellationToken).ConfigureAwait(false))?.Text;

    public Task<WorkspaceDocumentText?> ReadDocumentSourceAsync(string root, string filePath, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        if (!IsSupported(filePath)) return null;
        var buffer = ArrayPool<byte>.Shared.Rent(MaxFileBytes + 1);
        try
        {
            var disk = await ReadDiskSourceAsync(root, filePath, buffer, cancellationToken).ConfigureAwait(false);
            return disk.Text is { } text ? new WorkspaceDocumentText(text, disk.Encoding) : null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }, cancellationToken);

    private static async Task<WorkspaceTextSearchResults> SearchAsync(string root, string query, bool matchCase,
        IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken cancellationToken, WorkspaceSearchAnchor? anchor, string? folder,
        WorkspaceSearchPathFilter? files, WorkspaceRegexOptions? regex)
    {
        if (query.Length > 256 || string.IsNullOrWhiteSpace(query) || query.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
        {
            return new([], false, false, 0);
        }

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Regex? pattern = null;
        Stopwatch? regexClock = null;
        if (regex is not null)
        {
            if (regex.ReplacementPattern is { } replacement && !WorkspaceReplacement.IsValidReplacement(replacement))
                return InvalidPattern("The replacement must fit on one line and be at most 1,024 characters.");
            try
            {
                pattern = new Regex(query, RegexOptions.CultureInvariant |
                    (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase), RegexMatchTimeout);
            }
            catch (RegexParseException error)
            {
                return InvalidPattern($"Invalid regular expression near character {error.Offset} ({error.Error}).");
            }
            regexClock = new Stopwatch();
        }

        anchor?.CheckCurrent(cancellationToken);
        var indexed = anchor is null
            ? WorkspaceFileDiscovery.Scan(root, cancellationToken, directory => !IgnoredDirectories.Contains(directory), IsSupported,
                files is null ? null : (path, directory) => Includes(RelativePath(root, path), directory))
            : anchor.Scan(folder!, directory => !IgnoredDirectories.Contains(directory), IsSupported, cancellationToken,
                files is null ? null : Includes);
        var pathComparer = anchor is null && OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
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

            string? sourceFingerprint = null;
            var lineNumber = 0;
            foreach (var line in ReadSearchLines(text, pattern is not null))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (line.Length > MaxLineLength)
                {
                    scanLimit = true;
                    continue;
                }

                regexClock?.Start();
                foreach (var (index, length, hit) in FindLineMatches(line, query, comparison, pattern))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (regexClock?.Elapsed >= RegexScanBudget) return InvalidPattern(RegexScanLimitMessage);
                    if (matches.Count == MaxMatches)
                    {
                        anchor?.CheckCurrent(cancellationToken);
                        return new(matches, true, scanLimit, skipped);
                    }

                    var next = index + length;
                    string? expanded = null;
                    if (hit is not null && regex!.ReplacementPattern is { } replacement)
                    {
                        if (SplitsSurrogatePair(line, index) || SplitsSurrogatePair(line, next))
                            return InvalidPattern("A match splits a Unicode character. Narrow the pattern before replacing.");
                        try { expanded = hit.Result(replacement); }
                        catch (RegexParseException) { return InvalidPattern("Invalid regular expression replacement."); }
                        if (!WorkspaceReplacement.IsValidReplacement(expanded) || !HasWellFormedUtf16(expanded))
                            return InvalidPattern("An expanded replacement exceeds 1,024 characters or is not valid single-line text.");
                    }
                    var previewStart = Math.Max(0, index - 35);
                    var previewEnd = Math.Min(line.Length, next + 86);
                    if (previewStart > 0 && char.IsLowSurrogate(line[previewStart])) previewStart--;
                    if (previewEnd < line.Length && char.IsLowSurrogate(line[previewEnd])) previewEnd++;
                    matches.Add(new(path, relative, lineNumber, index + 1, line,
                        (previewStart > 0 ? "\u2026" : "") + line[previewStart..index], line[index..next],
                        line[next..previewEnd] + (previewEnd < line.Length ? "\u2026" : ""), eligibleBuffer is not null,
                        eligibleBuffer?.IsDirty == true, anchor is not null ? eligibleBuffer : null, disk.Witness?.Identity)
                    {
                        SourceFingerprint = anchor is null ? sourceFingerprint ??= WorkspaceTextMatch.Fingerprint(text) : null,
                        ExpandedReplacement = expanded
                    });
                }
                regexClock?.Stop();
                if (regexClock?.Elapsed >= RegexScanBudget) return InvalidPattern(RegexScanLimitMessage);
            }
        }

        anchor?.CheckCurrent(cancellationToken);
        return new(matches, false, scanLimit, skipped);

        bool Includes(string path, bool directory) =>
            (directory ? files?.IncludesDirectory(path) : files?.IncludesFile(path)) != false;

        static string RelativePath(string root, string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static WorkspaceTextSearchResults InvalidPattern(string error) => new([], false, false, 0) { Error = error };

    private static IEnumerable<string> ReadSearchLines(string text, bool includeFinalEmpty)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) yield return line;
        if (includeFinalEmpty && (text.Length == 0 || text[^1] is '\r' or '\n')) yield return string.Empty;
    }

    private static IEnumerable<(int Index, int Length, Match? PatternMatch)> FindLineMatches(
        string line, string query, StringComparison comparison, Regex? pattern)
    {
        if (pattern is not null)
        {
            for (var hit = pattern.Match(line); hit.Success; hit = hit.NextMatch())
                yield return (hit.Index, hit.Length, hit);
            yield break;
        }

        for (var next = 0; line.IndexOf(query, next, comparison) is var index && index >= 0; next = index + query.Length)
            yield return (index, query.Length, null);
    }

    private static bool SplitsSurrogatePair(string text, int offset) => offset > 0 && offset < text.Length &&
        char.IsSurrogatePair(text[offset - 1], text[offset]);

    private static bool HasWellFormedUtf16(string text)
    {
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var width) != OperationStatus.Done) return false;
            remaining = remaining[width..];
        }
        return true;
    }

    private readonly record struct DiskSource(string? Text, int BytesRead,
        WorkspaceSearchAnchor.FileWitness? Witness = null, WorkspaceTextBuffer? Buffer = null, WorkspaceTextEncoding? Encoding = null);
    private sealed record ScopedBuffer(string Relative, WorkspaceTextBuffer Buffer);

    private static async Task<DiskSource> ReadDiskSourceAsync(string root, string path, byte[] buffer,
        CancellationToken cancellationToken, WorkspaceSearchAnchor? anchor = null, List<ScopedBuffer>? hints = null)
    {
        var read = 0;
        try
        {
            var relative = anchor?.GetRelativePath(path);
            WorkspaceSearchAnchor.FileWitness witness = default;
            IDisposable? retainedParent = null;
            await using var stream = anchor is null ? OpenDiskSource(root, path, cancellationToken) :
                relative is not null ? anchor.OpenRead(relative, cancellationToken, out witness, out retainedParent) : null;
            using var parent = retainedParent;
            if (stream is null || !stream.CanSeek)
            {
                return default;
            }
            var length = stream.Length;
            if (length == 0 && anchor is null) return new(string.Empty, 0, Encoding: WorkspaceTextEncoding.Utf8);
            if (length > MaxFileBytes) return default;

            read = await stream.ReadAtLeastAsync(buffer.AsMemory(0, MaxFileBytes + 1), MaxFileBytes + 1, false, cancellationToken)
                .ConfigureAwait(false);
            if (read > MaxFileBytes || anchor is not null && !anchor.IsVisibleFile(relative!, witness)) return new(null, read);

            var decoded = WorkspaceDocumentCodec.Decode(buffer.AsSpan(0, read));
            if (decoded.Text.Contains('\0')) return new(null, read);
            // Resolve candidate names while the enumerated file and its parent are still pinned.
            var openBuffer = anchor is not null && hints is not null
                ? ResolveScopedBuffer(anchor, relative!, witness, hints, cancellationToken) : null;
            return new(decoded.Text, read, anchor is null ? null : witness, openBuffer, decoded.Encoding);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new(null, read);
        }
    }

    private static WorkspaceTextBuffer? ResolveScopedBuffer(WorkspaceSearchAnchor anchor, string relative,
        WorkspaceSearchAnchor.FileWitness disk, List<ScopedBuffer> candidates, CancellationToken token)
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

    private sealed class AnchoredSearch(WorkspaceTextSearch owner, string root, WorkspaceSearchAnchor anchor) : IWorkspaceFolderSearchRoot
    {
        public Task<WorkspaceTextSearchResults> FindAsync(string folder, string query, bool matchCase,
            IReadOnlyList<WorkspaceTextBuffer> openBuffers, CancellationToken token,
            WorkspaceSearchPathFilter? files = null, WorkspaceRegexOptions? regex = null) =>
            owner.FindCoreAsync(root, query, matchCase, openBuffers, token, anchor, Scope(folder), files, regex);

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

        public Task<WorkspaceDocumentText?> ReadExplicitFileAsync(string path, CancellationToken token) => Task.Run(async () =>
        {
            if (string.IsNullOrEmpty(anchor.GetRelativePath(path))) return null;
            anchor.CheckCurrent(token);
            var source = await ReadDiskSourceAsync(root, path, new byte[MaxFileBytes + 1], token, anchor).ConfigureAwait(false);
            anchor.CheckCurrent(token);
            return source is { Text: { } text, Witness: not null } &&
                !text.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t' or '\f'))
                ? new WorkspaceDocumentText(text, source.Encoding) : null;
        }, token);

        private string Scope(string folder) =>
            anchor.GetRelativePath(Path.TrimEndingDirectorySeparator(folder)) is { } relative &&
            !relative.Split('/').Any(IgnoredDirectories.Contains) ? relative :
            throw new IOException("The selected folder is outside the workspace or excluded from workspace search.");

        public void Dispose() => anchor.Dispose();
    }
}
