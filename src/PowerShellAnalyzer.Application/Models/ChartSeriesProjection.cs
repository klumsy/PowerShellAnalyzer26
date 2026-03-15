namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartSeriesProjection(
    string Name,
    IReadOnlyList<ChartPointProjection> Points);
