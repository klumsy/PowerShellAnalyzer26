using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class WorkspaceSymbolIndex(IWorkspaceFileDiscovery files, IWorkspaceTextSearch sources, IWorkspaceSymbolParser parser)
{
    private const int MaxDiskFiles = 512;
    private const int MaxSourceLength = 512 * 1024;
    private const int MaxTotalLength = 4 * 1024 * 1024;
    private const int MaxSymbols = 5_000;
    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "node_modules", "Agentworking", ".repoql", ".vs" };

    public Task<DocumentMapSnapshot> BuildDocumentMapAsync(string? path, string source, CancellationToken token) => Task.Run(() =>
    {
        if (path is not null && !IsScript(path))
            return new DocumentMapSnapshot([], "Outline is available for PowerShell scripts and modules.");
        if (source.Length > MaxSourceLength)
            return new DocumentMapSnapshot([], "This document exceeds the outline size limit.");
        if (parser.Parse(source, token) is not { } symbols)
            return new DocumentMapSnapshot([], "Cannot outline this source without resolving dependencies.");

        var entries = new List<DocumentMapEntry>();
        var scopes = new Stack<SourceSymbol>();
        foreach (var symbol in symbols.OrderBy(symbol => symbol.ScopeStart).ThenBy(symbol => symbol.Offset).Take(MaxSymbols))
        {
            token.ThrowIfCancellationRequested();
            while (scopes.TryPeek(out var parent) && symbol.ScopeStart >= parent.ScopeEnd)
                scopes.Pop();
            // A region can cross a declaration boundary. Count only the scopes containing the complete symbol.
            entries.Add(new(symbol, scopes.Count(parent => symbol.ScopeEnd <= parent.ScopeEnd)));
            scopes.Push(symbol);
        }
        var notice = symbols.Count > MaxSymbols ? $"Showing the first {MaxSymbols:N0} symbols." : null;
        return new(entries, notice);
    }, token);

    public Task<WorkspaceSymbolSnapshot> BuildAsync(string? root, IReadOnlyList<WorkspaceSymbolBuffer> buffers,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var catalog = await ReadSourcesAsync(root, buffers, cancellationToken).ConfigureAwait(false);
        var entries = new List<WorkspaceSymbolEntry>();
        var limitReached = catalog.LimitReached;
        var skipped = catalog.SkippedSources;
        foreach (var source in catalog.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= MaxSymbols)
            {
                limitReached = true;
                break;
            }
            if (parser.Parse(source.Text, cancellationToken) is not { } symbols)
            {
                skipped++;
                continue;
            }
            var available = MaxSymbols - entries.Count;
            limitReached |= symbols.Count > available;
            foreach (var symbol in symbols.Take(available))
                entries.Add(new(symbol, source.Path, source.DisplayPath, source.Text, source.Buffer));
        }
        return new WorkspaceSymbolSnapshot(entries.OrderBy(entry => entry.Symbol.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.DisplayPath, StringComparer.Ordinal)
            .ThenBy(entry => entry.Symbol.Offset).ToArray(), skipped, limitReached);
    }, cancellationToken);

    public Task<WorkspaceSources> ReadSourcesAsync(string? root, IReadOnlyList<WorkspaceSymbolBuffer> buffers,
        CancellationToken cancellationToken, bool includeManifests = false, WorkspaceDiagnosticTarget? target = null) => Task.Run(async () =>
    {
        var entries = new List<WorkspaceSource>();
        var limitReached = false;
        var skipped = 0;
        var totalLength = 0;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var openPaths = new HashSet<string>(comparer);
        foreach (var buffer in buffers.OrderByDescending(buffer => buffer.IsCurrent))
        {
            if (target is not null && !target.Contains(buffer.Path))
                continue;
            if (buffer.Path is { } path && (!IsCandidate(path) || !openPaths.Add(path)))
                continue;
            AddSource(buffer.Path, buffer.Path is { } fullPath && root is not null
                ? Path.GetRelativePath(root, fullPath) : buffer.Path ?? buffer.Title, buffer.Text, buffer);
        }

        if (root is not null && target is { IsFolder: false } fileTarget)
        {
            if (IsCandidate(fileTarget.Path) && !openPaths.Contains(fileTarget.Path))
            {
                var source = await sources.ReadSourceAsync(root, fileTarget.Path, cancellationToken).ConfigureAwait(false);
                if (source is null) skipped++;
                else AddSource(fileTarget.Path, fileTarget.RelativePath, source, null);
            }
        }
        else if (root is not null && totalLength < MaxTotalLength)
        {
            var snapshot = await files.ScanAsync(root, cancellationToken, name => !ExcludedDirectories.Contains(name), IsCandidate,
                target is null ? null : target.ShouldVisit).ConfigureAwait(false);
            limitReached |= snapshot.LimitReached;
            skipped += snapshot.UnreadableFolders;
            var candidates = snapshot.Files.Where(file => !openPaths.Contains(file.FullPath) && target?.Contains(file.FullPath) != false)
                .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.RelativePath, StringComparer.Ordinal);
            var visited = 0;
            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > MaxDiskFiles || totalLength >= MaxTotalLength)
                {
                    limitReached = true;
                    break;
                }

                var source = await sources.ReadSourceAsync(root, file.FullPath, cancellationToken).ConfigureAwait(false);
                if (source is null)
                    skipped++;
                else
                    AddSource(file.FullPath, file.RelativePath, source, null);
            }
        }
        else if (root is not null)
        {
            limitReached = true;
        }

        return new WorkspaceSources(entries.ToArray(), skipped, limitReached);

        bool IsCandidate(string path) => IsScript(path) ||
            includeManifests && Path.GetExtension(path).Equals(".psd1", StringComparison.OrdinalIgnoreCase);

        void AddSource(string? path, string displayPath, string source, WorkspaceSymbolBuffer? buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length > MaxSourceLength || source.Length > MaxTotalLength - totalLength)
            {
                limitReached = true;
                return;
            }
            totalLength += source.Length;
            entries.Add(new(path, displayPath, source, buffer));
        }
    }, cancellationToken);

    private static bool IsScript(string path) =>
        Path.GetExtension(path) is { } extension && (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase));

}
