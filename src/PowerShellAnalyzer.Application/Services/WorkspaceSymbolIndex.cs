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

    public Task<WorkspaceSymbolSnapshot> BuildAsync(string? root, IReadOnlyList<WorkspaceSymbolBuffer> buffers,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var entries = new List<WorkspaceSymbolEntry>();
        var limitReached = false;
        var skipped = 0;
        var totalLength = 0;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var openPaths = new HashSet<string>(comparer);
        foreach (var buffer in buffers.OrderByDescending(buffer => buffer.IsCurrent))
        {
            if (buffer.Path is { } path && (!IsScript(path) || !openPaths.Add(path)))
                continue;
            AddSymbols(buffer.Path, buffer.Path is { } fullPath && root is not null
                ? Path.GetRelativePath(root, fullPath) : buffer.Path ?? buffer.Title, buffer.Text, buffer);
        }

        if (root is not null && entries.Count < MaxSymbols && totalLength < MaxTotalLength)
        {
            var snapshot = await files.ScanAsync(root, cancellationToken, name => !ExcludedDirectories.Contains(name), IsScript)
                .ConfigureAwait(false);
            limitReached |= snapshot.LimitReached;
            skipped += snapshot.UnreadableFolders;
            var candidates = snapshot.Files.Where(file => !openPaths.Contains(file.FullPath))
                .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file.RelativePath, StringComparer.Ordinal);
            var visited = 0;
            foreach (var file in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++visited > MaxDiskFiles || entries.Count >= MaxSymbols || totalLength >= MaxTotalLength)
                {
                    limitReached = true;
                    break;
                }

                var source = await sources.ReadSourceAsync(root, file.FullPath, cancellationToken).ConfigureAwait(false);
                if (source is null)
                    skipped++;
                else
                    AddSymbols(file.FullPath, file.RelativePath, source, null);
            }
        }
        else if (root is not null)
        {
            limitReached = true;
        }

        return new WorkspaceSymbolSnapshot(entries.OrderBy(entry => entry.Symbol.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.DisplayPath, StringComparer.Ordinal)
            .ThenBy(entry => entry.Symbol.Offset).ToArray(), skipped, limitReached);

        void AddSymbols(string? path, string displayPath, string source, WorkspaceSymbolBuffer? buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length > MaxSourceLength || source.Length > MaxTotalLength - totalLength || entries.Count >= MaxSymbols)
            {
                limitReached = true;
                return;
            }
            totalLength += source.Length;
            if (parser.Parse(source, cancellationToken) is not { } symbols)
            {
                skipped++;
                return;
            }
            var available = MaxSymbols - entries.Count;
            limitReached |= symbols.Count > available;
            foreach (var symbol in symbols.Take(available))
                entries.Add(new(symbol, path, displayPath, source, buffer));
        }
    }, cancellationToken);

    private static bool IsScript(string path) =>
        Path.GetExtension(path) is { } extension && (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase));

}
