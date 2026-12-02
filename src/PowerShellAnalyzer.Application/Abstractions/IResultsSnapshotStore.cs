using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IResultsSnapshotStore
{
    Task<ResultSnapshot> ReadAsync(string path, CancellationToken cancellationToken);
    Task WriteNewAsync(string path, ResultSnapshot snapshot, CancellationToken cancellationToken);
}
