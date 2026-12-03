using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public enum ResultGroupOrderKind
{
    RowCount,
    Sum,
    Average
}

public sealed record ResultGroupOrder(ResultGroupOrderKind Kind, bool Descending, string? Column)
{
    [JsonIgnore]
    public bool UsesMeasure => Kind is ResultGroupOrderKind.Sum or ResultGroupOrderKind.Average;

    [JsonIgnore]
    public string Label => Kind switch
    {
        ResultGroupOrderKind.RowCount => "Row count",
        ResultGroupOrderKind.Sum => $"Sum of {ResultTableColumn.Label(Column ?? "")}",
        _ => $"Average of {ResultTableColumn.Label(Column ?? "")}"
    };

    [JsonIgnore]
    public string Description => $"{Label} ({(Descending ? "highest first" : "lowest first")})";
}
