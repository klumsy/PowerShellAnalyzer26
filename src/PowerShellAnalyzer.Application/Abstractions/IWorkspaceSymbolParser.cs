using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IWorkspaceSymbolParser
{
    // Null means source could not be parsed without potential load-time discovery.
    IReadOnlyList<SourceSymbol>? Parse(string source, CancellationToken cancellationToken);
}
