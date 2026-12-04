using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record ResultsLayout(IReadOnlyList<ResultsLayoutColumn> Columns,
    IReadOnlyList<string> GroupBy, IReadOnlyList<ResultSortCriterion> SortBy)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResultGroupOrder? GroupOrder { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResultsLayoutFilter? Filter { get; init; }

    public const int ColumnLimit = 24;
    public const int GroupLimit = 4;
    public const int NameLimit = 256;
    public const double WidthLimit = 4096;
}

public sealed record ResultsLayoutColumn(string Key, bool Shown, double? Width);
