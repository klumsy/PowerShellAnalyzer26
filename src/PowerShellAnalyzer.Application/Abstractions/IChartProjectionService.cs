using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IChartProjectionService
{
    ChartProjection Project(IEnumerable<object?> values);
}
