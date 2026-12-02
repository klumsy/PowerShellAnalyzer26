namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartProjection(
    string Title,
    IReadOnlyList<ChartSeriesProjection> Series,
    IReadOnlyList<ChartKind> SupportedKinds,
    double Total,
    double Average,
    double Minimum,
    double Maximum,
    bool UsesScatterCoordinates,
    IReadOnlyList<string> CategoryLabels)
{
    public bool HasData => Series.Count > 0;
}
