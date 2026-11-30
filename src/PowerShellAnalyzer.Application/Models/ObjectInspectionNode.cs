namespace PowerShellAnalyzer.Application.Models;

public sealed record ObjectInspectionNode(
    string Name,
    string TypeName,
    string DisplayValue,
    IReadOnlyList<ObjectInspectionNode> Children,
    string? CapturedPath);
