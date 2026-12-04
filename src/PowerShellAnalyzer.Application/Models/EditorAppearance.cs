using System.Collections.Immutable;

namespace PowerShellAnalyzer.Application.Models;

public enum EditorSyntaxElement
{
    Command, Keyword, String, Variable, Number, Comment, Region, Type, Operator, Attribute, Boolean, Code
}

public sealed record EditorAppearance(int FontSize, bool WordWrap, bool ShowLineNumbers,
    ImmutableDictionary<EditorSyntaxElement, string> SyntaxColors)
{
    public bool ShowStickyScopes { get; init; } = true;

    public const int MinFontSize = 10;
    public const int MaxFontSize = 28;
    public static EditorAppearance Default { get; } = new(13, false, true,
        ImmutableDictionary<EditorSyntaxElement, string>.Empty);

    public bool IsValid => FontSize is >= MinFontSize and <= MaxFontSize && SyntaxColors is not null &&
        SyntaxColors.All(pair => Enum.IsDefined(pair.Key) && IsColor(pair.Value));

    public static bool IsColor(string? color) => color is { Length: 7 } && color[0] == '#' &&
        color.Skip(1).All(Uri.IsHexDigit);
}
