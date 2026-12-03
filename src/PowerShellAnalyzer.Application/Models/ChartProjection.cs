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
    IReadOnlyList<string> CategoryLabels,
    ChartBubbleColumns? BubbleColumns = null,
    int OmittedBubbleRows = 0)
{
    public bool HasData => Series.Count > 0;
}

public sealed record ChartBubbleColumns(string X, string Y, string Size);
