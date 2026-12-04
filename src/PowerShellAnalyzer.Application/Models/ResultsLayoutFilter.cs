using System.Globalization;
using System.Text.Json.Serialization;

namespace PowerShellAnalyzer.Application.Models;

public sealed record ResultsLayoutFilter(string Query, IReadOnlyList<ResultsLayoutFilterRule> Rules, bool KeepAcrossRuns)
{
    public const int QueryLimit = 256;
    public const int ChoiceLimit = 512;
    public const int TextValueLimit = 4096;
}

public sealed record ResultsLayoutFilterRule(string Column)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ResultsLayoutFilterValue>? Keep { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ResultsLayoutFilterValue>? Exclude { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResultsLayoutFilterRange? Range { get; init; }
}

public sealed record ResultsLayoutFilterRange(ResultRangeKind Kind, string Lower, string Upper)
{
    public ResultColumnRange? Decode() => Enum.IsDefined(Kind) && Lower is { Length: <= 128 } && Upper is { Length: <= 128 }
        ? ResultColumnRange.Parse(Kind, Lower, Upper).Range : null;
}

public enum ResultsFilterValueKind { Missing, Blank, Number, Date, Text, Deferred, Unavailable }
public enum ResultsFilterCaptionKind { Boolean, Character, Guid, TimeSpan }

// Data only: no serialized CLR type names, type resolution, object values, or row identities.
public sealed record ResultsLayoutFilterValue(ResultsFilterValueKind Kind)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ResultsFilterCaptionKind? CaptionKind { get; init; }

    public static ResultsLayoutFilterValue? Capture(bool isMissing, ResultGroupingKey key)
    {
        if (isMissing) return new(ResultsFilterValueKind.Missing);
        return key.Kind switch
        {
            ResultGroupingKind.Blank => new(ResultsFilterValueKind.Blank),
            ResultGroupingKind.Deferred => new(ResultsFilterValueKind.Deferred),
            ResultGroupingKind.ReadError => new(ResultsFilterValueKind.Unavailable),
            ResultGroupingKind.Number when key.Number.ToFilterIdentity() is { } number =>
                new(ResultsFilterValueKind.Number) { Data = number },
            ResultGroupingKind.Date => new(ResultsFilterValueKind.Date) { Data = key.Ticks.ToString(CultureInfo.InvariantCulture) },
            ResultGroupingKind.Display when key.DisplayType is null => new(ResultsFilterValueKind.Text) { Data = key.Text },
            ResultGroupingKind.Display when CaptionKindFor(key.DisplayType) is { } kind =>
                new(ResultsFilterValueKind.Text) { Data = key.Text, CaptionKind = kind },
            _ => null
        };
    }

    public (bool Missing, ResultGroupingKey Key)? Decode()
    {
        if (Kind != ResultsFilterValueKind.Text && CaptionKind is not null) return null;
        if (Data is null)
        {
            return Kind switch
            {
                ResultsFilterValueKind.Missing => (true, default),
                ResultsFilterValueKind.Blank => (false, default),
                ResultsFilterValueKind.Deferred => (false, new(ResultGroupingKind.Deferred)),
                ResultsFilterValueKind.Unavailable => (false, new(ResultGroupingKind.ReadError)),
                _ => null
            };
        }

        return Kind switch
        {
            ResultsFilterValueKind.Number when Data.Length <= 770 && ResultNumberSortKey.FromFilterIdentity(Data) is { } number =>
                (false, new(ResultGroupingKind.Number, number: number)),
            ResultsFilterValueKind.Date when Data.Length <= 19 && long.TryParse(Data, NumberStyles.None,
                CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTime.MaxValue.Ticks =>
                (false, new(ResultGroupingKind.Date, ticks: ticks)),
            ResultsFilterValueKind.Text when Data.Length <= ResultsLayoutFilter.TextValueLimit &&
                (CaptionKind is null ? !string.IsNullOrWhiteSpace(Data) : TypeFor(CaptionKind) is not null) =>
                (false, new(ResultGroupingKind.Display, text: Data, displayType: TypeFor(CaptionKind))),
            _ => null
        };
    }

    private static ResultsFilterCaptionKind? CaptionKindFor(Type? type) =>
        type == typeof(bool) ? ResultsFilterCaptionKind.Boolean : type == typeof(char) ? ResultsFilterCaptionKind.Character :
        type == typeof(Guid) ? ResultsFilterCaptionKind.Guid : type == typeof(TimeSpan) ? ResultsFilterCaptionKind.TimeSpan : null;

    private static Type? TypeFor(ResultsFilterCaptionKind? kind) => kind switch
    {
        ResultsFilterCaptionKind.Boolean => typeof(bool),
        ResultsFilterCaptionKind.Character => typeof(char),
        ResultsFilterCaptionKind.Guid => typeof(Guid),
        ResultsFilterCaptionKind.TimeSpan => typeof(TimeSpan),
        _ => null
    };
}
