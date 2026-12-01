using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IDebuggerWatchSetStore
{
    Task<IReadOnlyList<DebuggerWatchSetEntry>> ReadAsync(string path, CancellationToken cancellationToken);
    Task WriteNewAsync(string path, IReadOnlyList<DebuggerWatchSetEntry> entries, CancellationToken cancellationToken);
}
