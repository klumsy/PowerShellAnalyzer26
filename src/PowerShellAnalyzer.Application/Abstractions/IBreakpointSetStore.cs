using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IBreakpointSetStore
{
    Task<IReadOnlyList<PortableBreakpointEntry>> ReadAsync(string path, CancellationToken cancellationToken);
    Task WriteNewAsync(string path, IReadOnlyList<PortableBreakpointEntry> entries, CancellationToken cancellationToken);
}
