using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IResultTableProjectionService
{
    ResultTableProjection Project(IEnumerable<object?> values);

    ResultTableProjection Append(ResultTableProjection? previous, IEnumerable<object?> values);
}
