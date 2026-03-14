namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartProjection(
    string Title,
    IReadOnlyList<ChartBarPoint> Bars)
{
    public bool HasData => Bars.Count > 0;
}
