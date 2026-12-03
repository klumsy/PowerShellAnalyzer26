using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IChartProjectionService
{
    const int SampleLimit = 32;

    ChartProjection Project(IEnumerable<object?> values);
    ChartProjection ProjectCaptured(string title, IReadOnlyList<ResultTableRow> rows,
        string? labelColumn, IReadOnlyList<string> measureColumns, ChartBubbleColumns? bubble = null);
}
