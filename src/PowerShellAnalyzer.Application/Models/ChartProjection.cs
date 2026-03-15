namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartProjection(
    string Title,
    IReadOnlyList<ChartBarPoint> Bars,
    double Total,
    double Average,
    double Minimum,
    double Maximum)
{
    public bool HasData => Bars.Count > 0;
}
