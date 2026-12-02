using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface ISnippetExchange
{
    Task<IReadOnlyList<SnippetExchangeEntry>> ReadAsync(string path, CancellationToken token);
    Task WriteNewAsync(string path, IReadOnlyList<SnippetDefinition> snippets, CancellationToken token);
}
