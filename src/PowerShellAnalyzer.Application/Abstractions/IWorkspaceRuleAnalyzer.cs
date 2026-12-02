using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceRuleAnalyzer
{
    Task<WorkspaceDiagnosticScan> AnalyzeAsync(WorkspaceSources sources, CancellationToken token);
}
