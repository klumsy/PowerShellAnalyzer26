namespace PowerShellAnalyzer.Application.Models;

public enum ResultGroupingKind
{
    Blank, Number, Date, Display, Deferred, ReadError
}

// Structural identity from the captured cell, independent of its formatted caption.
public readonly record struct ResultGroupingKey
{
    internal ResultGroupingKey(ResultGroupingKind kind, ResultNumberSortKey number = default, long ticks = 0,
        string? text = null, Type? displayType = null)
    {
        Kind = kind;
        Number = number;
        Ticks = ticks;
        Text = text;
        DisplayType = displayType;
    }

    public ResultGroupingKind Kind { get; }
    internal ResultNumberSortKey Number { get; }
    internal long Ticks { get; }
    internal string? Text { get; }
    internal Type? DisplayType { get; }

    public string KindLabel => Kind switch
    {
        ResultGroupingKind.Number => "number",
        ResultGroupingKind.Date => "date",
        _ => DisplayType?.Name ?? "text"
    };
}
