namespace PowerShellAnalyzer.Application.Models;

public sealed record WorkspaceDiagnosticReport(WorkspaceSource Source, ScriptParseResult Parse);

public sealed record WorkspaceDiagnosticScan(IReadOnlyList<WorkspaceDiagnosticReport> Reports, int ParsedSources,
    int SkippedByParser, int UnreadableSources, bool LimitReached)
{
    public int SyntaxOnlySources { get; init; }
    public string? AnalyzerStatus { get; init; }
}
