namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartDataRow(string Series, string Label, double X, double Value, int? OutputIndex = null, double? Size = null)
{
    public int? OutputNumber => OutputIndex + 1;
}
