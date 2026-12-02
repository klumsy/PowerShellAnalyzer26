using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IUserSnippetStore
{
    Task<UserSnippetSnapshot> ReadAsync(string profileRoot, CancellationToken cancellationToken = default);
    Task<UserSnippetSnapshot> WriteAsync(string profileRoot, Guid expectedRevision, IReadOnlyList<UserSnippet> entries,
        CancellationToken cancellationToken = default);
}
