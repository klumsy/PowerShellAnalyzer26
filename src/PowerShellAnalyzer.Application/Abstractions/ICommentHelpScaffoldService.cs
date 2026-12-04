using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ICommentHelpScaffoldService
{
    Task<CommentHelpScaffold?> CreateAsync(string source, int caret, CancellationToken cancellationToken);
    Task<CommentHelpScaffold?> CreateScriptAsync(string source, CancellationToken cancellationToken);
}
