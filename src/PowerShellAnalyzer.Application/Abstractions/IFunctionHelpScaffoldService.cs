using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IFunctionHelpScaffoldService
{
    Task<FunctionHelpScaffold?> CreateAsync(string source, int caret, CancellationToken cancellationToken);
}
