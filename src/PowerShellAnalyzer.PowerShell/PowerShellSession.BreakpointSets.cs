using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<BreakpointSetExport?> TryExportBreakpointSetAsync(string? workspace, IReadOnlyList<BreakpointSetExportTarget> targets,
        BreakpointEditContext context, CancellationToken cancellationToken) => context is BreakpointEditAdmission { StopId: null }
        ? TryEditBreakpointAsync<BreakpointSetExport?>(() => ExportBreakpointSet(workspace, targets, cancellationToken), context, cancellationToken)
        : Task.FromResult<BreakpointSetExport?>(null);

    public Task<IReadOnlyList<BreakpointSetReviewRow>?> TryReviewBreakpointSetAsync(string? workspace,
        IReadOnlyList<PortableBreakpointEntry> entries, BreakpointEditContext context, CancellationToken cancellationToken) =>
        context is BreakpointEditAdmission { StopId: null } && entries.Count is > 0 and <= PortableBreakpointEntry.MaximumEntries
            ? TryEditBreakpointAsync<IReadOnlyList<BreakpointSetReviewRow>?>(() => PrepareBreakpointSet(workspace, entries, cancellationToken)
                .Select(row => new BreakpointSetReviewRow(row.Entry, row.Reason)).ToArray(), context, cancellationToken)
            : Task.FromResult<IReadOnlyList<BreakpointSetReviewRow>?>(null);

    public Task<IReadOnlyList<ImportedBreakpoint>?> TryImportBreakpointSetAsync(string? workspace,
        IReadOnlyList<PortableBreakpointEntry> entries, BreakpointEditContext context, CancellationToken cancellationToken) =>
        context is BreakpointEditAdmission { StopId: null } && entries.Count is > 0 and <= PortableBreakpointEntry.MaximumEntries
            ? TryEditBreakpointAsync<IReadOnlyList<ImportedBreakpoint>?>(() =>
            {
                var prepared = PrepareBreakpointSet(workspace, entries, cancellationToken);
                if (prepared.Any(row => row.Definition is null || row.Source is { } source &&
                    !DiskSiblingSource.IsCurrent(row.Definition.SourcePath!, source.Snapshot.Version, cancellationToken)))
                    return null;

                cancellationToken.ThrowIfCancellationRequested();
                var imported = new List<ImportedBreakpoint>(prepared.Length);
                try
                {
                    foreach (var row in prepared)
                    {
                        var definition = row.Definition!;
                        var point = definition.Kind == BreakpointKind.Line
                            ? RestoreWorkspaceLineBreakpoint(definition, definition.Column == 0 ? definition.Line : null)
                            : RestoreWorkspaceNamedBreakpoint(definition, null);
                        imported.Add(new(point, row.Source?.Snapshot.Text));
                    }
                    return imported;
                }
                catch (Exception error)
                {
                    var failed = imported.Where(row => !RemoveBreakpoint(row.Point.Id)).Select(row => row.Point.Id).ToArray();
                    if (failed.Length > 0)
                        throw new InvalidOperationException($"Could not roll back imported breakpoint IDs: {string.Join(", ", failed)}.", error);
                    throw;
                }
            }, context, cancellationToken)
            : Task.FromResult<IReadOnlyList<ImportedBreakpoint>?>(null);

    private BreakpointSetExport? ExportBreakpointSet(string? workspace, IReadOnlyList<BreakpointSetExportTarget> targets,
        CancellationToken token)
    {
        var root = workspace is null ? null : DiskSiblingSource.NormalizeLocalPath(workspace);
        var files = new Dictionary<string, BreakpointSetSource?>(BreakpointSetPaths);
        var entries = new List<PortableBreakpointEntry>();
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            var point = target.Expected;
            if (_runspace.Debugger.GetBreakpoint(point.Id) is not { } native ||
                ToBreakpointInfo(native) != (point with { HitCount = native.HitCount })) return null;
            if (!point.IsWorkspaceOwned || point.HasCustomAction ||
                point.IsBindingSuppressed && !(point.Column > 0 && target.IsExactStatement && target.SavedText is not null)) continue;

            string? relative = null;
            string? hash = null;
            if (point.Path is { Length: > 0 } path)
            {
                if (root is null || !WorkspaceModuleExports.IsInside(root, path) ||
                    !PortableBreakpointEntry.IsPortablePath(relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')) ||
                    ReadBreakpointSetSource(root, relative, files, token) is not { } source) continue;
                hash = source.Hash;
                if (point.Kind == BreakpointKind.Line && (target.SavedText is { } text
                    ? text != source.Snapshot.Text : !string.Equals(target.SavedHash, hash, StringComparison.OrdinalIgnoreCase))) continue;
            }
            if (point.Kind == BreakpointKind.Line && relative is null) continue;

            entries.Add(new(point.Kind, relative, hash, point.Line, point.Column, point.Target, point.Access,
                point.Condition, point.Tracepoint, point.HitFilter));
        }
        return new(entries, targets.Count - entries.Count);
    }

    private PreparedBreakpointSetRow[] PrepareBreakpointSet(string? workspace, IReadOnlyList<PortableBreakpointEntry> entries,
        CancellationToken token)
    {
        var native = GetBreakpointSnapshot();
        var preceding = new List<SavedWorkspaceBreakpoint>();
        var root = workspace is null ? null : DiskSiblingSource.NormalizeLocalPath(workspace);
        var files = new Dictionary<string, BreakpointSetSource?>(BreakpointSetPaths);
        return entries.Select(Prepare).ToArray();

        PreparedBreakpointSetRow Prepare(PortableBreakpointEntry entry)
        {
            token.ThrowIfCancellationRequested();
            BreakpointSetSource? source = null;
            if (entry.RelativePath is { } relative)
            {
                if (root is null) return Skip("Open the matching workspace folder.");
                if (ReadBreakpointSetSource(root, relative, files, token) is not { } saved)
                    return Skip("Saved file is missing, linked, unreadable, or too large.");
                if (!string.Equals(saved.Hash, entry.SourceHash, StringComparison.OrdinalIgnoreCase))
                    return Skip("Saved source differs from the exported file.");
                if (entry.Kind == BreakpointKind.Line && !saved.HasSourceLine(entry.Line, entry.Column))
                    return Skip("The saved line does not contain source.");
                source = saved;
            }
            else if (entry.Kind == BreakpointKind.Line)
                return Skip("A line breakpoint needs verified saved source.");

            var definition = entry.ToWorkspaceDefinition(Name, source?.Path);
            if (native.Any(point => SameTarget(definition, point.Kind, point.Path, point.Line, point.Column, point.Target, point.Access, point.Tracepoint is not null)) ||
                preceding.Any(point => SameTarget(definition, point.Kind, point.SourcePath, point.Line, point.Column, point.Target, point.Access, point.Tracepoint is not null)))
                return Skip("A breakpoint already targets this location.");
            try
            {
                if (entry.Condition is { } condition && (condition.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
                    !CommandSignatureContext.CanParseWithoutDiscovery(condition))) return Skip("The condition requires discovery and cannot be imported.");
                if (entry.Condition is not null || entry.HitFilter is not null)
                    _ = CreateBreakpointPolicyAction(new(entry.Condition?.Trim(), entry.HitFilter));
                if (entry.Tracepoint is { } trace) _ = PrepareTracepoint(trace);
                if (entry.Kind == BreakpointKind.Command) _ = ValidateCommandBreakpointTarget(entry.Target ?? string.Empty);
                if (entry.Kind == BreakpointKind.Variable) _ = ValidatePersistedVariable(entry.Target);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or RuntimeException)
            {
                return Skip("The breakpoint target or rule is invalid.");
            }
            preceding.Add(definition);
            return new(entry, definition, source, null);

            PreparedBreakpointSetRow Skip(string reason) => new(entry, null, null, reason);
        }
    }

    private static bool SameTarget(SavedWorkspaceBreakpoint definition, BreakpointKind kind, string? path,
        int line, int column, string? target, VariableBreakpointAccess? access, bool isTracepoint) => definition.Kind == kind &&
        BreakpointSetPaths.Equals(definition.SourcePath ?? string.Empty, path ?? string.Empty) &&
        definition.Line == line && definition.Column == column && string.Equals(definition.Target, target, StringComparison.OrdinalIgnoreCase) &&
        (definition.Tracepoint is not null) == isTracepoint &&
        (definition.Access ?? VariableBreakpointAccess.Write) == (access ?? VariableBreakpointAccess.Write);

    private static readonly StringComparer BreakpointSetPaths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static BreakpointSetSource? ReadBreakpointSetSource(string root, string relative,
        Dictionary<string, BreakpointSetSource?> files, CancellationToken token)
    {
        if (!PortableBreakpointEntry.IsPortablePath(relative) ||
            DiskSiblingSource.NormalizeLocalPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))) is not { } path ||
            !WorkspaceModuleExports.IsInside(root, path)) return null;
        if (!files.TryGetValue(path, out var source))
        {
            source = DiskSiblingSource.Read(path, token) is { } snapshot ? new(path, snapshot) : null;
            files[path] = source;
        }
        return source;
    }

    private sealed record PreparedBreakpointSetRow(PortableBreakpointEntry Entry, SavedWorkspaceBreakpoint? Definition,
        BreakpointSetSource? Source, string? Reason);

    private sealed class BreakpointSetSource(string path, DiskSiblingSource.Snapshot snapshot)
    {
        private string[]? _lines;
        public string Path => path;
        public DiskSiblingSource.Snapshot Snapshot => snapshot;
        public string Hash { get; } = PortableBreakpointEntry.Fingerprint(snapshot.Text);
        public bool HasSourceLine(int line, int column)
        {
            _lines ??= snapshot.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            return line > 0 && line <= _lines.Length && !string.IsNullOrWhiteSpace(_lines[line - 1]) &&
                (column == 0 || column > 0 && column <= _lines[line - 1].Length && !char.IsWhiteSpace(_lines[line - 1][column - 1]));
        }
    }
}
