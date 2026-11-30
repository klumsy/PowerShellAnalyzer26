using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IChartProjectionService
{
    const int SampleLimit = 32;

    ChartProjection Project(IEnumerable<object?> values);
}
