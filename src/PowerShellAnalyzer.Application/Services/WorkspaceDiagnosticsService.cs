using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class WorkspaceDiagnosticsService(WorkspaceSymbolIndex catalog, IScriptParseService parser,
    IWorkspaceRuleAnalyzer analyzer)
{
    private const int MaxIssues = 2_000;

    public async Task<WorkspaceDiagnosticScan> AnalyzeAsync(string? root, IReadOnlyList<WorkspaceSymbolBuffer> drafts,
        CancellationToken token)
    {
        var sources = await catalog.ReadSourcesAsync(root, drafts, token, includeManifests: true).ConfigureAwait(false);
        return await analyzer.AnalyzeAsync(sources, token).ConfigureAwait(false);
    }

    public async Task<WorkspaceDiagnosticScan> ScanAsync(string root, IReadOnlyList<WorkspaceSymbolBuffer> drafts,
        CancellationToken token, WorkspaceDiagnosticTarget? target = null)
    {
        var sources = await catalog.ReadSourcesAsync(root, drafts, token, includeManifests: true, target).ConfigureAwait(false);
        var reports = new List<WorkspaceDiagnosticReport>();
        var parsed = 0;
        var syntaxOnly = 0;
        var skipped = 0;
        var found = 0;
        var limited = sources.LimitReached;
        foreach (var source in sources.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (found >= MaxIssues)
            {
                limited = true;
                break;
            }
            var result = await parser.ParseWorkspaceSourceAsync(source.Text, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result is null)
            {
                skipped++;
                continue;
            }
            parsed++;
            if (result.IsSyntaxOnly) syntaxOnly++;
            if (result.Issues.Count == 0)
                continue;

            var available = MaxIssues - found;
            limited |= result.Issues.Count > available;
            var visible = result.Issues.OrderBy(issue => issue.Line).ThenBy(issue => issue.Column).Take(available).ToArray();
            reports.Add(new(source, result with { Issues = visible }));
            found += visible.Length;
        }
        return new(reports.ToArray(), parsed, skipped, sources.SkippedSources, limited) { SyntaxOnlySources = syntaxOnly };
    }
}
