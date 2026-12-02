using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IResultsLayoutStore
{
    Task<ResultsLayout> ReadAsync(string path, CancellationToken cancellationToken);
    Task WriteNewAsync(string path, ResultsLayout layout, CancellationToken cancellationToken);
}
