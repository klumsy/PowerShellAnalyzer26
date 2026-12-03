namespace PowerShellAnalyzer.Application.Models;

public sealed record ChartPointProjection(
    string Label,
    double X,
    double Y,
    string DisplayValue,
    int? OutputIndex = null,
    double? Size = null);
