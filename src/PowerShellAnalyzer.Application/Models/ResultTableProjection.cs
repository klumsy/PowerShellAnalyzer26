namespace PowerShellAnalyzer.Application.Models;

public sealed record ResultTableProjection(
    IReadOnlyList<string> Columns,
    IReadOnlyList<ResultTableRow> Rows);
