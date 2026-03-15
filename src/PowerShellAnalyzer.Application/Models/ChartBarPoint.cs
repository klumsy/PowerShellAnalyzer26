namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartBarPoint(
    string Label,
    double Value,
    string DisplayValue,
    double SharePercent);
